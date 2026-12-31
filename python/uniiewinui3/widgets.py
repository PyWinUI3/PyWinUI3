"""控件基类与基础控件。

设计要点：

1. **控件只持有描述，不持有 UI 对象**。真正的实现活在 C# 宿主里，
   Python 侧保存的是「我长什么样」的属性字典，随时可以序列化成节点声明。

2. **属性赋值即渲染**。``w.text = "hi"`` 会立刻生成一条 patch 发给宿主，
   不需要显式调用 update()。这符合 tkinter 的心智，也是「实时渲染」的含义。

3. **命名风格转换集中在一处**。对外是 Python 的 snake_case，对内是协议的
   camelCase，只在 ``_to_props`` 里转一次，不在各处散落字符串拼接。
"""

from __future__ import annotations

import re
from typing import Any, Callable, ClassVar

from . import protocol

_SNAKE_CASE = re.compile(r"_([a-z])")

#: 宽度动画的默认步数与间隔。20 × 16ms ≈ 320ms，快起慢收。
ANIM_STEPS = 20
ANIM_INTERVAL = 16



def camelize(name: str) -> str:
    """``font_size`` -> ``fontSize``。已经是驼峰的串原样返回。"""
    return _SNAKE_CASE.sub(lambda m: m.group(1).upper(), name)


def normalize_value(value: Any) -> Any:
    """把 Python 值转成协议可接受的形态。

    只做协议层关心的规范化，不做类型校验——校验交给宿主，
    这样新增属性不需要在 Python 侧同步维护白名单。
    """
    if isinstance(value, tuple):
        return list(value)
    if isinstance(value, list):
        return [normalize_value(v) for v in value]
    if isinstance(value, dict):
        return {k: normalize_value(v) for k, v in value.items()}
    if isinstance(value, bool):
        return value
    # 节点引用型属性（如 RelativePanel 的 above / below）可直接传 Widget 对象，
    # 协议里统一用节点 id 表达。
    if isinstance(value, Widget):
        return value._id
    return value


def build_props(kwargs: dict[str, Any]) -> dict[str, Any]:
    return {camelize(k): normalize_value(v) for k, v in kwargs.items()}


class Widget:
    """所有控件的基类。"""

    #: 协议里的控件类型名，子类必须覆盖。
    _type: ClassVar[str] = "Unknown"

    #: 变量绑定时「写入控件」用的属性名；None 表示该控件不支持变量。
    _var_prop: ClassVar[str | None] = None

    #: 宿主回传 change 事件时「读取值」用的字段名。
    _var_field: ClassVar[str | None] = None

    def __init__(self, master: Any, **kwargs: Any):
        self._app = master._app
        # 控件属于 master 所在的会话（Window 及其后代都带 _session）。
        # 少了这行，_register_node 会把所有普通控件登记成 main：子窗口里
        # 的控件补丁打到主窗口，关窗时节点也不会跟着会话一起清理。
        self._session: str = getattr(master, "_session", "main")
        self._id: str = self._app._alloc_node_id()
        self._parent: Any = master
        self._children: list[Widget] = []
        self._props: dict[str, Any] = {}
        self._events: dict[str, Callable[..., Any]] = {}
        self._handler_ids: dict[str, str] = {}
        self._destroyed = False
        self._variable: Any = None
        # 宽度动画的代次。新动画一开就作废旧链，否则快速反复悬停会有
        # 多条 step 链同时读写 width，表现为抖动。
        self._anim_gen = 0

        # command 是 tkinter 的惯用写法，映射到 click 事件
        command = kwargs.pop("command", None)
        variable = kwargs.pop("textvariable", None)
        if variable is None:
            variable = kwargs.pop("variable", None)

        # 控件只保留显式属性。QSS 样式表由宿主 C# 端解析并作为默认值叠加，
        # 这样 Python 端不持有任何样式语法知识，显式 kwargs 依然天然优先。
        if kwargs:
            self._props.update(build_props(kwargs))

        self._app._register_node(self)
        master._adopt(self)

        if variable is not None:
            self._bind_variable(variable)
        if command is not None:
            # command 保持无参语义，与 tkinter 一致
            self.bind("click", lambda _event=None: command())

    # ---- 树结构 ----

    def _adopt(self, child: Widget) -> None:
        """把子控件收进自己名下。容器类会覆盖以改变布局行为。"""
        self._children.append(child)
        self._app._on_node_added(self, child)

    def _collect_specs(self, out: list[dict[str, Any]]) -> None:
        """递归收集自身与所有子孙的节点声明。"""
        spec = protocol.node(
            self._id,
            self._type,
            self._props or None,
            [c._id for c in self._children] or None,
            self._handler_ids or None,
        )
        out.append(spec)
        for child in self._children:
            child._collect_specs(out)

    def _collect_insert_ops(self, parent_id: str, index: int, out: list[dict[str, Any]]) -> None:
        """生成 insert 操作序列。

        顺序很关键：必须先插父再插子，否则子节点找不到容器。
        所以这里用前序遍历，每个节点插到它真实的父容器里。
        """
        spec = protocol.node(
            self._id,
            self._type,
            self._props or None,
            None,
            self._handler_ids or None,
        )
        out.append(protocol.op_insert(parent_id, index, spec))
        for child_index, child in enumerate(self._children):
            child._collect_insert_ops(self._id, child_index, out)

    # ---- 变量绑定 ----

    def _bind_variable(self, variable: Any) -> None:
        if self._var_prop is None:
            raise TypeError(
                f"{type(self).__name__} 不支持变量绑定"
                f"（只有 Entry / Checkbox / Switch / Slider 支持）"
            )
        self._variable = variable
        variable._attach(self)

    def _apply_variable(self, variable: Any, value: Any) -> None:
        """变量被 set 时，把值写进控件属性。"""
        # 已销毁的控件即使还被变量引用（例如别处漏了 detach），
        # 也绝不能再发针对不存在节点的 patch
        if self._destroyed:
            return
        prop = self._var_prop
        if prop is None:
            return
        key = camelize(prop)
        normalized = normalize_value(value)
        self._props[key] = normalized
        self._app._send_patch([protocol.op_set(self._id, {key: normalized})])

    def _sync_from_event(self, event: Any) -> None:
        """宿主回报变化时，把值同步回控件属性与变量。

        **即使没绑变量也要更新 ``_props``**：``bold.value`` / ``entry.get()``
        这类读法都依赖它。只更新变量的话，没绑变量的控件在用户操作后
        读到的还是旧值——按钮看着是按下状态，程序里却以为没按。
        """
        if self._var_field is None or self._var_field not in event.data:
            return

        value = event.data[self._var_field]

        if self._var_prop is not None:
            self._props[camelize(self._var_prop)] = value

        if self._variable is not None:
            # echo 事件只同步值，不触发 trace，否则会和程序侧的 set 形成回环
            self._variable._on_user_input(value, fire_trace=not event.echo)

    def _on_event(self, event: Any) -> None:
        """内部事件钩子。

        子类覆盖它做「与用户回调无关的副作用」，例如侧栏选中后把自己钉住。
        和 ``bind`` 分开是因为 bind 一个事件只有一个 handler，
        内部逻辑占了位置，用户就没法再绑同一个事件了。
        """

    # ---- 属性 ----

    @classmethod
    def _proxy(
        cls, app: Any, node_id: str, type_name: str, session: str
    ) -> "Widget":
        """创建一个指向宿主已存在节点的代理 Widget。

        用于模板实例化：节点由 C# 端拆解建好，Python 这边只需要一个能
        configure/bind/query 的句柄。绕过 __init__ 是为了不触发节点分配、
        _on_node_added（发 patch）和 master._adopt（重复挂树）。
        """
        proxy = cls.__new__(cls)
        proxy._app = app
        proxy._session = session
        proxy._id = node_id
        proxy._parent = None
        proxy._children = []
        proxy._props = {}
        proxy._events = {}
        proxy._handler_ids = {}
        proxy._destroyed = False
        proxy._variable = None
        proxy._anim_gen = 0
        proxy._type = type_name
        app._register_node(proxy)
        return proxy

    def configure(self, **kwargs: Any) -> None:
        """批量设置属性，合并成一条 patch 发出。

        模板实例若是在宿主启动前声明的，代理上的属性先攒到实例化请求的
        ``overrides`` 里，等 render 之后随 templateInstance 一起下发；
        否则 render 前的 patch 会被 _send_patch 直接丢弃。
        """
        if not kwargs:
            return
        props = build_props(kwargs)
        self._props.update(props)
        deferred = self.__dict__.get("_template_deferred")
        if deferred is not None:
            local_id = self.__dict__.get("_template_local_id")
            deferred["overrides"].setdefault(local_id, {}).update(props)
            return
        self._app._send_patch([protocol.op_set(self._id, props)])

    config = configure

    def __setattr__(self, name: str, value: Any) -> None:
        # 下划线开头的内部属性走默认路径
        if name.startswith("_"):
            object.__setattr__(self, name, value)
            return
        # property 这类 data descriptor 必须优先，否则 Entry.value = x 会被
        # 误当成「设置协议属性 value」而不是走 value 的 setter
        descriptor = getattr(type(self), name, None)
        if hasattr(descriptor, "__set__"):
            descriptor.__set__(self, value)
            return
        self.configure(**{name: value})

    def __getattr__(self, name: str) -> Any:
        # 只在正常查找失败后触发，避免遮蔽真实的方法
        if name.startswith("_"):
            raise AttributeError(name)
        props = self.__dict__.get("_props", {})
        key = camelize(name)
        if key in props:
            return props[key]
        raise AttributeError(f"{type(self).__name__} 没有属性 {name}")

    # ---- 事件 ----

    def bind(self, event: str, handler: Callable[..., Any]) -> str:
        """绑定事件，返回 handler id。

        重复绑定同一事件会覆盖旧回调，与 tkinter 的 bind 行为一致。
        """
        handler_id = self._app._register_handler(handler)
        previous = self._handler_ids.get(event)
        if previous:
            self._app._unregister_handler(previous)
        self._handler_ids[event] = handler_id
        self._events[event] = handler

        self._app._send_patch([protocol.op_set(self._id, events=dict(self._handler_ids))])
        return handler_id

    # ---- 常用事件的语义化快捷绑定 ----

    def on_key_down(self, handler: Callable[..., Any]) -> str:
        """按键按下；``e.data`` 含 ``key`` / ``keyCode`` / ``ctrl`` / ``shift`` / ``alt``。"""
        return self.bind("keyDown", handler)

    def on_key_up(self, handler: Callable[..., Any]) -> str:
        return self.bind("keyUp", handler)

    def on_loaded(self, handler: Callable[..., Any]) -> str:
        """控件进入可视树、完成首次布局；``e.data`` 含真实宽高。"""
        return self.bind("loaded", handler)

    def on_unloaded(self, handler: Callable[..., Any]) -> str:
        return self.bind("unloaded", handler)

    def on_size_changed(self, handler: Callable[..., Any]) -> str:
        """控件自身尺寸变化；``e.data`` 含 ``width`` / ``height``。"""
        return self.bind("sizeChanged", handler)

    def on_got_focus(self, handler: Callable[..., Any]) -> str:
        return self.bind("gotFocus", handler)

    def on_lost_focus(self, handler: Callable[..., Any]) -> str:
        return self.bind("lostFocus", handler)

    def on_drop(self, handler: Callable[..., Any]) -> str:
        """拖放落下；配合 ``enable_drop()`` 使用。"""
        return self.bind("drop", handler)

    def enable_drop(self, enabled: bool = True) -> None:
        self.configure(allow_drop=bool(enabled))

    def set_name(self, name: str) -> None:
        """给 WinUI 元素设 ``Name``（UI 自动化 / 调试用，不影响协议 id）。"""
        self.configure(name=name)

    def unbind(self, event: str) -> None:
        handler_id = self._handler_ids.pop(event, None)
        self._events.pop(event, None)
        if handler_id:
            self._app._unregister_handler(handler_id)
            self._app._send_patch([protocol.op_set(self._id, events=dict(self._handler_ids))])

    # ---- 布局糖（tkinter 兼容面） ----

    def pack(self, padx: int = 0, pady: int = 0, fill: str | None = None, **_: Any) -> "Widget":
        """tkinter 风格的 pack。

        只做语义子集：父容器已经是垂直/水平堆叠，所以 ``side`` 不需要参与计算，
        这里只把间距与填充意图翻译成 margin 和对齐。**返回自身**，支持链式调用。
        """
        patch: dict[str, Any] = {}
        if padx or pady:
            patch["margin"] = [padx, pady, padx, pady]
        if fill == "x":
            patch["h_align"] = "stretch"
        elif fill == "y":
            patch["v_align"] = "stretch"
        elif fill == "both":
            patch["h_align"] = "stretch"
            patch["v_align"] = "stretch"
        if patch:
            self.configure(**patch)
        return self

    def grid(
        self,
        row: int = 0,
        column: int = 0,
        rowspan: int = 1,
        colspan: int = 1,
        sticky: str = "",
        padx: int = 0,
        pady: int = 0,
        **_: Any,
    ) -> "Widget":
        """把自身放进父 Grid 的指定格。父容器必须是 Grid。"""
        from .layout import Grid

        parent = self._parent
        # Window 在 layout="grid" 时根节点本身就是 Grid，但它不是 Grid 的实例
        is_grid = isinstance(parent, Grid) or getattr(parent, "_type", None) == "Grid"

        if not is_grid:
            raise TypeError(
                f"{type(self).__name__}.grid() 需要父容器是 Grid，"
                f"当前父容器是 {type(parent).__name__}。"
                f"请改用 Column/Row，或先创建一个 Grid"
                f"（也可以用 Window(layout=\"grid\") 让窗口根节点就是 Grid）。"
            )
        patch: dict[str, Any] = {"row": row, "column": column}
        if rowspan != 1:
            patch["row_span"] = rowspan
        if colspan != 1:
            patch["column_span"] = colspan
        patch.update(_sticky_to_align(sticky))
        if padx or pady:
            patch["margin"] = [padx, pady, padx, pady]
        self.configure(**patch)
        return self

    def place(
        self,
        x: float = 0,
        y: float = 0,
        *,
        relx: float = 0,
        rely: float = 0,
        width: float | None = None,
        height: float | None = None,
        relwidth: float | None = None,
        relheight: float | None = None,
        anchor: str = "nw",
        **_: Any,
    ) -> "Widget":
        """tkinter 风格的绝对定位；父容器必须是 :class:`VMPlace`。

        只把参数翻译成宿主属性下发，**不做任何坐标计算**——位置与尺寸由
        C# 端 ``VmPlacePanel.ArrangeOverride`` 按容器实际尺寸算出，容器
        缩放时由 WinUI 自动重新布局。

        - ``x`` / ``y``：绝对像素偏移；``relx`` / ``rely``：相对容器宽高的
          比例（0..1），与 x/y 相加。
        - ``width`` / ``height``：显式尺寸；``relwidth`` / ``relheight``：
          相对容器宽高的比例，优先于显式尺寸。
        - ``anchor``：``x``/``y`` 指向控件的哪个点，``nw``/``n``/``ne``/
          ``w``/``center``/``e``/``sw``/``s``/``se``，默认 ``nw``。

        返回自身，支持链式调用。最外层的 ``VMPlace`` 父为窗口根，不能用
        place 定位自身——用 ``pack()`` 或窗口布局决定它的位置。
        """
        from .extended import VMPlace

        parent = self._parent
        if not isinstance(parent, VMPlace):
            raise TypeError(
                f"{type(self).__name__}.place() 需要父容器是 VMPlace，"
                f"当前父容器是 {type(parent).__name__}。"
                f"请先创建 vm_place 容器，再把控件放进去。"
            )

        patch: dict[str, Any] = {
            "x": x,
            "y": y,
            "rel_x": relx,
            "rel_y": rely,
            "anchor": anchor,
        }
        if width is not None:
            patch["width"] = width
        if height is not None:
            patch["height"] = height
        if relwidth is not None:
            patch["rel_width"] = relwidth
        if relheight is not None:
            patch["rel_height"] = relheight
        self.configure(**patch)
        return self

    # ---- 杂项 ----

    def focus(self) -> None:
        self._app._send_invoke(self._id, "focus")

    # ---- 运行时读取（协议 query/result） ----

    def query(self, key: str, *, timeout: float = 2.0, args: dict[str, Any] | None = None) -> Any:
        """向宿主读一个运行时值，见 ``App.query``。

        常用键：``actualWidth`` / ``actualHeight`` / ``bounds`` / ``isLoaded`` /
        ``isVisible`` / ``isEnabled`` / ``isFocused`` / ``text`` / ``value`` /
        ``selectedIndex`` / ``selectedItems`` / ``controlType`` / ``dpiScale``。
        窗口级键（``windowState`` / ``isActive`` / ``windowBounds``）也可以从
        任意控件发起，宿主按 key 识别，和节点无关。
        """
        return self._app.query(self._id, key, timeout=timeout, args=args)

    @property
    def actual_width(self) -> float:
        """布局完成后的真实宽度（逻辑像素），不是 ``width`` 的设定值。"""
        return float(self.query("actualWidth") or 0)

    @property
    def actual_height(self) -> float:
        """布局完成后的真实高度（逻辑像素）。"""
        return float(self.query("actualHeight") or 0)

    @property
    def actual_size(self) -> tuple[float, float]:
        """``(actual_width, actual_height)``。"""
        return self.actual_width, self.actual_height

    @property
    def is_loaded(self) -> bool:
        return bool(self.query("isLoaded"))

    @property
    def is_visible(self) -> bool:
        return bool(self.query("isVisible"))

    @property
    def is_enabled(self) -> bool:
        return bool(self.query("isEnabled"))

    @property
    def is_focused(self) -> bool:
        return bool(self.query("isFocused"))

    @property
    def control_type(self) -> str:
        """宿主实际创建的 WinUI 类名，排查「我写的类型到底变成了啥」时有用。"""
        return str(self.query("controlType") or "")

    @property
    def dpi_scale(self) -> float:
        return float(self.query("dpiScale") or 1.0)

    def scroll_to(self, index: int = 0) -> None:
        self._app._send_invoke(self._id, "scroll_to", {"index": index})

    def set_tooltip(self, text: str | None) -> None:
        """设置鼠标悬停提示，``None`` 清除。"""
        self.configure(tooltip=text)

    def micro(
        self,
        program: list[dict[str, Any]],
        *,
        notify: bool = False,
    ) -> str:
        """把一小段受限指令交给宿主在 UI 线程内执行，返回请求 id。

        指令集见 :func:`uniiewinui3.protocol.micro`。典型用途是把「每帧发一条
        patch」的动画改成宿主内一次性跑完，全程零往返。
        """
        return self._app.micro(self._id, program, notify=notify)

    def animate_width(
        self,
        target: float,
        *,
        steps: int = ANIM_STEPS,
        interval: int = ANIM_INTERVAL,
    ) -> str:
        """把宽度按 ``steps`` 步指数缓出动画到 ``target``。

        旧实现每一步都发一条 patch（20 步 = 20 次跨进程往返 + 20 条 ack），
        现在整段补间作为一条 ``micro`` 指令交给宿主在 UI 线程跑完：
        **1 条消息、0 条回执**，曲线与旧版一致（``w += (end-w)/3``），
        最后一步 snap 到目标值。宿主按节点管理代次，新的动画会自动
        顶掉同一控件上还没跑完的旧动画。

        ::

            side.animate_width(56)     # 收起
            side.animate_width(200)    # 展开
        """
        # 本地状态直接记终值：动画过程由宿主负责，Python 侧不再逐帧写。
        # 不发 patch —— 否则又把 20 步往返请回来了。
        self._props["width"] = float(target)
        return self._app.micro(
            self._id,
            [
                {
                    "i": "animate",
                    "prop": "width",
                    "to": float(target),
                    "ms": max(1, steps * interval),
                    "steps": max(1, steps),
                    "divisor": 3,
                }
            ],
        )

    def set_menu(self, items: list[Any] | None) -> None:
        """设置右键菜单。

        每个菜单项是一个 dict：``label`` 必填，``glyph`` / ``value`` /
        ``enabled`` 可选；分隔线用字符串 ``"-"``。

        ::

            btn.set_menu([
                {"label": "复制", "glyph": "\\uE8C8", "value": "copy"},
                "-",
                {"label": "删除", "value": "delete"},
            ])
            btn.on_menu(lambda e: print(e.data["value"]))

        菜单项点击后统一回传 ``menu`` 事件，靠 ``value`` 区分点的是哪一条。
        传 ``None`` 或空列表移除菜单。
        """
        self.configure(contextMenu=list(items) if items else None)

    def on_menu(self, handler: Callable[..., Any]) -> str:
        """右键菜单项被点击。``e.data["value"]`` 是该项的 value。"""
        return self.bind("menu", handler)

    @property
    def id(self) -> str:
        return self._id

    @property
    def children(self) -> tuple["Widget", ...]:
        """子控件快照。

        返回元组而不是内部列表：调用方经常在遍历时增删控件，
        给出去可变列表会让迭代中途失效。
        """
        return tuple(self._children)

    def __repr__(self) -> str:
        return f"<{type(self).__name__} id={self._id}>"

    def destroy(self) -> None:
        if self._destroyed:
            return
        self._destroyed = True

        # 先递归销毁子节点：每个子节点会自己注销 handler / 解绑变量
        for child in list(self._children):
            child.destroy()

        # 事件回调常捕获外部大对象（窗口、图片、整个模型），不注销就会
        # 一直挂在 App._handlers 上。动态列表反复增删时这是主要泄漏源。
        for handler_id in self._handler_ids.values():
            self._app._unregister_handler(handler_id)
        self._handler_ids.clear()
        self._events.clear()

        # 变量持有 widget 强引用；不解绑的话 var.set() 仍会遍历到这个
        # 已移除的节点，发出针对不存在节点的 patch（unknown-node 警告）。
        if self._variable is not None:
            self._variable._detach(self)
            self._variable = None

        self._app._send_patch([protocol.op_remove(self._id)])
        self._app._unregister_node(self._id)
        if self._parent is not None:
            try:
                self._parent._children.remove(self)
            except ValueError:
                pass


_STICKY_MAP = {"w": "left", "e": "right", "n": "top", "s": "bottom"}


def _sticky_to_align(sticky: str) -> dict[str, str]:
    """把 tkinter 的 sticky 字符翻译成对齐方式。返回 snake_case 键。"""
    if not sticky:
        return {}
    horizontal = "".join(c for c in sticky if c in "we")
    vertical = "".join(c for c in sticky if c in "ns")
    result: dict[str, str] = {}
    if horizontal == "we":
        result["h_align"] = "stretch"
    elif horizontal in ("w", "e"):
        result["h_align"] = _STICKY_MAP[horizontal]
    if vertical == "ns":
        result["v_align"] = "stretch"
    elif vertical in ("n", "s"):
        result["v_align"] = _STICKY_MAP[vertical]
    return result


# --------------------------------------------------------------------------
# 基础控件
# --------------------------------------------------------------------------


class Label(Widget):
    _type = "Label"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        super().__init__(master, text=text, **kwargs)

    def set_text(self, text: str) -> None:
        self.configure(text=text)


class Button(Widget):
    _type = "Button"

    def __init__(
        self,
        master: Any,
        text: str = "",
        icon: str | None = None,
        **kwargs: Any,
    ):
        if icon is not None:
            kwargs["icon"] = icon
        super().__init__(master, text=text, **kwargs)

    def set_icon(self, glyph: str | None) -> None:
        """换图标。``glyph`` 是 Segoe Fluent Icons 的码点，传 ``None`` 去掉图标。"""
        self.configure(icon=glyph)


class HyperlinkButton(Widget):
    """超链接按钮。

    ``url`` 交给系统浏览器打开，点击事件照样会回传，
    所以「既跳转又想记一笔」不需要额外处理。
    """

    _type = "HyperlinkButton"

    def __init__(
        self,
        master: Any,
        text: str = "",
        url: str | None = None,
        icon: str | None = None,
        **kwargs: Any,
    ):
        if url is not None:
            kwargs["navigate_uri"] = url
        if icon is not None:
            kwargs["icon"] = icon
        super().__init__(master, text=text, **kwargs)

    @property
    def url(self) -> str | None:
        return self._props.get("navigateUri")

    @url.setter
    def url(self, value: str | None) -> None:
        self.configure(navigateUri=value)


class ToggleButton(Widget):
    """双态按钮：按下去保持按下，再按一次弹回。

    和 ``Checkbox`` 都是开/关，区别在语义与长相：``Checkbox`` 是表单里的一个选项，
    ``ToggleButton`` 是一个模式开关——工具栏的加粗、视图切换、筛选器都用它。

    ::

        bold = ui.ToggleButton(col, "加粗", icon="\\uE8DD")
        bold.value = True                     # 程序里改状态
        bold.bind("change", lambda e: print(e.data["checked"]))

    支持 ``variable=BooleanVar()`` 双向绑定。
    """

    _type = "ToggleButton"
    _var_prop = "checked"
    _var_field = "checked"

    def __init__(
        self,
        master: Any,
        text: str = "",
        checked: bool = False,
        icon: str | None = None,
        **kwargs: Any,
    ):
        if icon is not None:
            kwargs["icon"] = icon
        super().__init__(master, text=text, checked=checked, **kwargs)

    @property
    def value(self) -> bool:
        return bool(self._props.get("checked", False))

    @value.setter
    def value(self, checked: bool) -> None:
        self.configure(checked=bool(checked))

    def toggle(self) -> None:
        self.value = not self.value


class SplitButton(Widget):
    """两段式按钮：左边执行默认动作，右边箭头弹出相关动作。

    ``items`` 的写法和 ``contextMenu`` 完全一样（``label`` / ``glyph`` /
    ``value`` / ``enabled``，分隔线用 ``"-"``）。

    ::

        save = ui.SplitButton(col, "保存", icon="\\uE74E", items=[
            {"label": "另存为…", "value": "save-as"},
            {"label": "导出为 PDF", "value": "export"},
        ])
        save.bind("click", lambda e: do_save())          # 左半边
        save.on_menu(lambda e: print(e.data["value"]))   # 右半边菜单

    继承来的 ``set_menu`` 仍然设右键菜单，下拉菜单用 ``set_items``，别混。
    """

    _type = "SplitButton"

    def __init__(
        self,
        master: Any,
        text: str = "",
        items: list[Any] | None = None,
        icon: str | None = None,
        **kwargs: Any,
    ):
        if icon is not None:
            kwargs["icon"] = icon
        super().__init__(master, text=text, **kwargs)
        if items:
            self.set_items(items)

    def set_items(self, items: list[Any] | None) -> None:
        """设置右拉菜单。传 ``None`` 或空列表则去掉箭头。"""
        self.configure(menu=list(items) if items else None)


class RepeatButton(Widget):
    """按住会连续触发的按钮，常见于数值增减。

    别和普通 ``Button`` 混用：它的 ``click`` 在按住期间会不断回传，
    回调里做重活会拖慢整个界面。

    ::

        ui.RepeatButton(col, "+", icon="\\uE710", repeat_interval=80)
    """

    _type = "RepeatButton"

    def __init__(
        self,
        master: Any,
        text: str = "",
        icon: str | None = None,
        repeat_delay: int | None = None,
        repeat_interval: int | None = None,
        **kwargs: Any,
    ):
        if icon is not None:
            kwargs["icon"] = icon
        if repeat_delay is not None:
            kwargs["repeat_delay"] = repeat_delay
        if repeat_interval is not None:
            kwargs["repeat_interval"] = repeat_interval
        super().__init__(master, text=text, **kwargs)


class Entry(Widget):
    _type = "Entry"
    _var_prop = "text"
    _var_field = "text"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        super().__init__(master, text=text, **kwargs)

    @property
    def value(self) -> str:
        return self._props.get("text", "")

    @value.setter
    def value(self, text: str) -> None:
        self.configure(text=text)

    def get(self) -> str:
        return self.value

    def set(self, text: str) -> None:
        self.value = text

    def select_all(self) -> None:
        self._app._send_invoke(self._id, "select_all")

    def select_range(self, start: int, length: int = 0) -> None:
        """选中 ``[start, start+length)`` 区间的字符。"""
        self._app._send_invoke(self._id, "select_range", {"start": start, "length": length})

    def clear(self) -> None:
        self._app._send_invoke(self._id, "clear")

    def copy(self) -> None:
        """把选区复制到剪贴板。"""
        self._app._send_invoke(self._id, "copy")

    def cut(self) -> None:
        self._app._send_invoke(self._id, "cut")

    def paste(self) -> None:
        self._app._send_invoke(self._id, "paste")

    @property
    def selection(self) -> tuple[int, int]:
        """``(起始位置, 选中长度)``，向宿主实时读取。"""
        start = int(self.query("selectionStart") or 0)
        length = int(self.query("selectionLength") or 0)
        return start, length

    @property
    def selected_text(self) -> str:
        return str(self.query("selectedText") or "")

    def set_spellcheck(self, enabled: bool = True) -> None:
        """开关拼写检查红线；同时可用 ``accepts_return`` 控制多行回车。"""
        self.configure(is_spell_check_enabled=bool(enabled))


class Checkbox(Widget):
    _type = "Checkbox"
    _var_prop = "checked"
    _var_field = "checked"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        super().__init__(master, text=text, **kwargs)

    @property
    def value(self) -> bool:
        return bool(self._props.get("checked", False))

    @value.setter
    def value(self, checked: bool) -> None:
        self.configure(checked=checked)

    def get(self) -> bool:
        return self.value

    def toggle(self) -> None:
        self.value = not self.value


class Radio(Widget):
    """单选框。

    同一个 ``group`` 内的选项自动互斥——这是 WinUI ``RadioButton.GroupName``
    的行为，不需要 Python 侧手动取消其它项。

    ::

        ui.Radio(col, "选项一", group="g1", checked=True)
        ui.Radio(col, "选项二", group="g1")
    """

    _type = "Radio"
    _var_prop = "checked"
    _var_field = "checked"

    def __init__(
        self,
        master: Any,
        text: str = "",
        group: str | None = None,
        checked: bool = False,
        **kwargs: Any,
    ):
        if group is not None:
            kwargs["group_name"] = group
        super().__init__(master, text=text, checked=checked, **kwargs)

    @property
    def value(self) -> bool:
        return bool(self._props.get("checked", False))

    @value.setter
    def value(self, checked: bool) -> None:
        self.configure(checked=checked)


class Switch(Widget):
    _type = "Switch"
    _var_prop = "on"
    # 宿主回传的 change 事件统一用 checked 字段，和 Checkbox 一致
    _var_field = "checked"

    def __init__(self, master: Any, header: str = "", **kwargs: Any):
        super().__init__(master, header=header, **kwargs)

    @property
    def value(self) -> bool:
        return bool(self._props.get("on", False))

    @value.setter
    def value(self, on: bool) -> None:
        self.configure(on=on)


class Slider(Widget):
    _type = "Slider"
    _var_prop = "value"
    _var_field = "value"

    def __init__(
        self,
        master: Any,
        minimum: float = 0,
        maximum: float = 100,
        value: float = 0,
        **kwargs: Any,
    ):
        super().__init__(master, min=minimum, max=maximum, value=value, **kwargs)

    @property
    def value(self) -> float:
        return float(self._props.get("value", 0))

    @value.setter
    def value(self, v: float) -> None:
        self.configure(value=v)


class ScrollBar(Widget):
    """独立滚动条。

    不是 ``Scroll`` 容器里的装饰滚动条，而是可单独放在任意布局中的控件。
    通过 ``value`` / ``minimum`` / ``maximum`` 读写位置，滚动时发 ``change`` 事件，
    因此也能直接绑定 ``IntVar`` / ``DoubleVar``。
    """

    _type = "ScrollBar"
    _var_prop = "value"
    _var_field = "value"

    def __init__(
        self,
        master: Any,
        minimum: float = 0,
        maximum: float = 100,
        value: float = 0,
        orientation: str = "vertical",
        small_change: float = 1,
        large_change: float = 10,
        viewport_size: float = 10,
        **kwargs: Any,
    ):
        super().__init__(
            master,
            min=minimum,
            max=maximum,
            value=value,
            orientation=orientation,
            smallChange=small_change,
            largeChange=large_change,
            viewportSize=viewport_size,
            **kwargs,
        )

    @property
    def value(self) -> float:
        return float(self._props.get("value", 0))

    @value.setter
    def value(self, v: float) -> None:
        self.configure(value=v)

    @property
    def minimum(self) -> float:
        return float(self._props.get("min", 0))

    @minimum.setter
    def minimum(self, v: float) -> None:
        self.configure(min=v)

    @property
    def maximum(self) -> float:
        return float(self._props.get("max", 100))

    @maximum.setter
    def maximum(self, v: float) -> None:
        self.configure(max=v)


class ProgressBar(Widget):
    _type = "ProgressBar"

    def __init__(
        self,
        master: Any,
        value: float = 0,
        indeterminate: bool = False,
        **kwargs: Any,
    ):
        super().__init__(master, value=value, indeterminate=indeterminate, **kwargs)

    @property
    def value(self) -> float:
        return float(self._props.get("value", 0))

    @value.setter
    def value(self, v: float) -> None:
        self.configure(value=v)

    @property
    def indeterminate(self) -> bool:
        """不确定态：不显示具体进度，光条来回跑。用于无法预估耗时的任务。"""
        return bool(self._props.get("indeterminate", False))

    @indeterminate.setter
    def indeterminate(self, value: bool) -> None:
        self.configure(indeterminate=value)


class ProgressRing(Widget):
    """不确定态加载圈。

    和 ``ProgressBar(indeterminate=True)`` 表达同一件事，区别只在形状：
    圈适合塞在窄小的地方（按钮旁、面板角落），条适合横向铺开。
    """

    _type = "ProgressRing"

    def __init__(self, master: Any, size: int = 40, active: bool = True, **kwargs: Any):
        super().__init__(master, size=size, active=active, **kwargs)

    @property
    def active(self) -> bool:
        """True 时旋转，False 时停下并隐藏。"""
        return bool(self._props.get("active", True))

    @active.setter
    def active(self, value: bool) -> None:
        self.configure(active=value)


class ComboBox(Widget):
    _type = "ComboBox"

    def __init__(self, master: Any, items: list[str] | None = None, **kwargs: Any):
        super().__init__(master, items=items or [], **kwargs)

    @property
    def selected_index(self) -> int:
        return int(self._props.get("selectedIndex", -1))

    @selected_index.setter
    def selected_index(self, index: int) -> None:
        self.configure(selectedIndex=index)

    @property
    def value(self) -> str | None:
        items = self._props.get("items") or []
        index = self.selected_index
        return items[index] if 0 <= index < len(items) else None


def _item_text(item: Any) -> str:
    return item if isinstance(item, str) else item.get("text", "")


def _item_glyph(item: Any) -> str | None:
    if isinstance(item, str):
        return None
    return item.get("glyph")


class ListBox(Widget):
    """列表。既当普通列表用，也可以当会自动收缩的侧边导航。

    打开 ``auto_collapse=True`` 后行为是：

    - 鼠标移到它上面 → 展开
    - 点中某一项 → 钉住，鼠标移开也保持展开
    - 点内容区 → 调 ``release()`` 取消钉住并收起

    折叠逻辑**全部在宿主侧**（``AutoCollapse.cs``）：100 步指数宽度动画
    （``w += (end_w - w) / 3``）、收起只切文字 ``Visibility`` 不动 ``ItemsSource``、
    指针事件用 ``AddHandler(handledEventsToo: true)`` 绕过 ListViewItem 吞事件。
    Python 侧只负责下发参数和转发 ``set_open`` / ``release``。

    构造时必须给一个大于 ``collapsed_width`` 的 ``width``，否则没有「展开态」。

    ::

        nav = ui.ListBox(win, [
            {"text": "概览", "glyph": "\\uE80F"},
            {"text": "设置", "glyph": "\\uE713"},
        ], width=200, auto_collapse=True, collapsed_width=44)

        body.bind("pointerPressed", lambda e: nav.release())

    ``items`` 支持三种写法，可混排：纯字符串、``{"text", "glyph"}`` 富项、
    ``{"children": [...]}`` 子控件条目（后者能把任意叶控件放进列表项）。
    """

    _type = "ListBox"

    def __init__(
        self,
        master: Any,
        items: list[str | dict[str, Any]] | None = None,
        *,
        auto_collapse: bool = False,
        collapsed_width: int = 44,
        hover_expand: bool = True,
        pin_on_select: bool = True,
        expanded: bool | None = None,
        **kwargs: Any,
    ):
        start_open = (not auto_collapse) if expanded is None else expanded
        expanded_width = int(kwargs.get("width") or 0)

        # 自动收缩并且一开始就收起时，初始宽度得直接给窄值。
        # 只把文字藏起来不改宽度的话，它会以 200 宽的样子躺在那儿。
        if auto_collapse and not start_open and expanded_width:
            kwargs["width"] = collapsed_width

        props: dict[str, Any] = {
            "items": list(items or []),
            "auto_collapse": auto_collapse,
            "collapsed_width": collapsed_width,
            "hover_expand": hover_expand,
            "pin_on_select": pin_on_select,
            "open": start_open,
        }
        # 0 表示「没给展开宽度」，此时宿主回落到元素自身的 Width。
        # 直接下发 0 会让宿主判定 expanded <= collapsed 而拒绝挂载。
        if expanded_width > 0:
            props["expanded_width"] = expanded_width

        super().__init__(master, **props, **kwargs)

        self._auto_collapse = auto_collapse
        self._collapsed_width = collapsed_width
        self._expanded_width = expanded_width
        self._hover_expand = hover_expand
        self._pin_on_select = pin_on_select
        self._opened = start_open
        self._pinned = False

        if auto_collapse:
            # 常驻订阅：宿主每次展开/收起都会回一条，用来同步 is_open。
            # 空回调只占事件名，真正的同步写在 _sync_from_event（echo 也执行）。
            self.bind("openChanged", lambda _event: None)

    def _sync_from_event(self, event: Any) -> None:
        if event.name == "openChanged":
            if "open" in event.data:
                self._opened = bool(event.data["open"])
            if "pinned" in event.data:
                self._pinned = bool(event.data["pinned"])
        super()._sync_from_event(event)

    @property
    def selected_index(self) -> int:
        return int(self._props.get("selectedIndex", -1))

    @selected_index.setter
    def selected_index(self, index: int) -> None:
        self.configure(selectedIndex=index)

    # ---- 折叠 ----

    @property
    def is_open(self) -> bool:
        """最近一次宿主回报的展开状态（本地缓存）。"""
        return self._opened

    @property
    def is_pinned(self) -> bool:
        """是否因为选中某一项而保持展开。"""
        return self._pinned

    def set_open(self, opened: bool) -> None:
        if not self._auto_collapse or bool(opened) == self._opened:
            return

        if self._expanded_width <= self._collapsed_width:
            raise ValueError(
                "auto_collapse 需要构造时给一个大于 collapsed_width 的 width，"
                f"当前 width={self._expanded_width}，collapsed_width={self._collapsed_width}"
            )

        self._opened = bool(opened)
        self._app._send_invoke(self._id, "set_open", {"open": bool(opened)})

    def release(self) -> None:
        """取消钉住并收起。点内容区时调它。"""
        if not self._auto_collapse:
            return
        self._pinned = False
        self._opened = False
        self._app._send_invoke(self._id, "release")

    def toggle(self) -> None:
        self.set_open(not self._opened)


class Image(Widget):
    """图片。

    ``src`` 接受三种写法：本地路径、http(s) URL、``data:image/png;base64,...``。
    最后一种适合程序里生成的图（截图、图表），不必先落盘。
    """

    _type = "Image"

    def __init__(self, master: Any, src: str = "", **kwargs: Any):
        super().__init__(master, src=src, **kwargs)

    def on_error(self, handler: Callable[..., Any]) -> str:
        """加载失败回调，错误信息在 ``e.data["error"]``。"""
        return self.bind("imageFailed", handler)

    def set_decode_size(self, width: int | None = None, height: int | None = None) -> None:
        """按目标像素解码大图，避免把 4000px 的原图整个塞进内存。

        要在 ``src`` 之前（或同一批 ``configure``）设置；宿主会先收集这两个
        值再创建 ``BitmapImage``，和 kwargs 的书写顺序无关。
        """
        self.configure(decode_pixel_width=width, decode_pixel_height=height)


class Media(Widget):
    """媒体播放器（视频 / 音频）。

    自带播放、暂停、进度条那套传输控件；把 ``show_controls=False`` 关掉，
    就可以用 ``play()`` / ``pause()`` 配自己的按钮来控制。

    ::

        player = ui.Media(col, src=r"C:\\videos\\demo.mp4", height=360)
        player.bind("mediaEnded", lambda e: print("放完了"))
    """

    _type = "Media"

    def __init__(
        self,
        master: Any,
        src: str = "",
        auto_play: bool = False,
        show_controls: bool = True,
        **kwargs: Any,
    ):
        super().__init__(
            master,
            src=src,
            auto_play=auto_play,
            show_controls=show_controls,
            **kwargs,
        )

    @property
    def volume(self) -> float:
        return float(self._props.get("volume", 1.0))

    @volume.setter
    def volume(self, value: float) -> None:
        self.configure(volume=max(0.0, min(1.0, float(value))))

    @property
    def position(self) -> float:
        """当前播放位置（秒）。赋值即跳转。"""
        return float(self._props.get("position", 0.0))

    @position.setter
    def position(self, seconds: float) -> None:
        self.configure(position=max(0.0, float(seconds)))

    def seek(self, seconds: float) -> None:
        """跳转到指定秒数。

        和 ``position = seconds`` 等价，留着是因为「跳转」这个动作在代码里
        写成动词比写成赋值更好读。
        """
        self._app._send_invoke(self._id, "seek", {"seconds": max(0.0, float(seconds))})

    # 下面这些是播放器运行时的真实状态，必须问宿主；
    # ``position`` / ``volume`` / ``loop`` 是「设定值」，两者不要混用。
    @property
    def current_position(self) -> float:
        return float(self.query("position") or 0)

    @property
    def duration(self) -> float:
        """媒体总时长（秒），未打开时返回 0。"""
        return float(self.query("duration") or 0)

    @property
    def is_playing(self) -> bool:
        return bool(self.query("isPlaying"))

    @property
    def is_muted_now(self) -> bool:
        return bool(self.query("isMuted"))

    @property
    def is_full_window(self) -> bool:
        return bool(self.query("isFullWindow"))

    @is_full_window.setter
    def is_full_window(self, value: bool) -> None:
        self.configure(is_full_window=bool(value))

    @property
    def loop(self) -> bool:
        return bool(self._props.get("loop", False))

    @loop.setter
    def loop(self, value: bool) -> None:
        self.configure(loop=bool(value))

    @property
    def muted(self) -> bool:
        return bool(self._props.get("muted", False))

    @muted.setter
    def muted(self, value: bool) -> None:
        self.configure(muted=bool(value))

    @property
    def playback_rate(self) -> float:
        return float(self._props.get("playbackRate", 1.0))

    @playback_rate.setter
    def playback_rate(self, rate: float) -> None:
        self.configure(playbackRate=max(0.25, min(4.0, float(rate))))

    def play(self) -> None:
        self._app._send_invoke(self._id, "play")

    def pause(self) -> None:
        self._app._send_invoke(self._id, "pause")

    def stop(self) -> None:
        """停止并回到开头。宿主侧是「暂停 + 位置归零」。"""
        self._app._send_invoke(self._id, "stop")


class Separator(Widget):
    _type = "Separator"

    def __init__(self, master: Any, **kwargs: Any):
        super().__init__(master, **kwargs)


#: WebView2 设置的 snake_case → 协议 camelCase 映射（不是简单下划线转换）
_WEBVIEW2_SETTINGS = {
    "muted": "isMuted",
    "user_agent": "userAgent",
    "script_enabled": "isScriptEnabled",
    "context_menus_enabled": "areDefaultContextMenusEnabled",
    "web_message_enabled": "isWebMessageEnabled",
    "zoom_control_enabled": "isZoomControlEnabled",
}


class WebView2(Widget):
    """WebView2 网页渲染控件。

    依赖系统安装的 **WebView2 Runtime**。宿主在渲染表单时会先探测运行时：
    没装的话不会白屏、也不会让窗口崩，而是把这个控件换成一块灰色矩形，
    居中显示「加载失败」，下方写明原因——本控件的方法调用此时是安全的空操作。

    ::

        web = ui.WebView2(root, source="https://www.example.com", height=360)
        web.navigate("https://www.bing.com")
        web.on_navigate(lambda e: print("已到", e.data["url"]))
        print(web.current_url)          # 浏览器里的真实地址
        web.reload()
        web.go_back()

    ``source`` 必须是绝对 URL，``https://`` / ``file:///`` / ``http://localhost``
    都可以；``navigate_to_string(html)`` 则直接渲染一段 HTML 字符串。

    ``source`` 是**你最后一次写进去的目标**，``current_url`` 是**浏览器回报的
    实际地址**——页面里点链接、服务端重定向、JS 改 ``location.hash`` 之后两者会不同。
    缺运行时走降级页时不会有地址事件回报，``current_url`` 保持最后一次设置的值。

    想强制走降级占位做演示，启动 Python 前设环境变量
    ``UNIIEWINUI3_WEBVIEW2_FALLBACK=1``。
    """

    _type = "WebView2"
    _URL_EVENTS = frozenset(
        {
            "navigationStarting",
            "navigationCompleted",
            "sourceChanged",
            "contentLoading",
            "domContentLoaded",
        }
    )

    def __init__(self, master: Any, source: str = "", **kwargs: Any):
        # 设置项的协议名不是下划线直译（muted -> isMuted），先归一化
        for snake, camel in _WEBVIEW2_SETTINGS.items():
            if snake in kwargs:
                kwargs[camel] = kwargs.pop(snake)
        super().__init__(master, source=source, **kwargs)
        self._current_url = str(source)
        self._script_seq = 0

        # 常驻订阅 sourceChanged：宿主看到这个事件名才会去挂 CoreWebView2 的地址监听。
        # 用空回调占住事件名，真正的同步写在 _sync_from_event 里，所以用户之后
        # bind("sourceChanged", ...) 覆盖掉空回调也不会影响 current_url。
        self.bind("sourceChanged", lambda _event: None)

    def _sync_from_event(self, event: Any) -> None:
        # 导航事件在 echo 抑制期间也可能到达，所以同步放在这里而不是 _on_event。
        if event.name in self._URL_EVENTS:
            url = event.data.get("url")
            if isinstance(url, str):
                self._current_url = url
        super()._sync_from_event(event)

    @property
    def source(self) -> str:
        return str(self._props.get("source", ""))

    @source.setter
    def source(self, url: str) -> None:
        self._current_url = str(url)
        self.configure(source=str(url))

    @property
    def current_url(self) -> str:
        """浏览器当前的真实地址（含页面内跳转与重定向），由宿主导航事件回报。"""
        return self._current_url

    def on_navigate(self, handler: Callable[..., Any]) -> str:
        """导航完成时回调；``Event.data`` 含 ``url`` / ``isSuccess`` / ``httpStatusCode``。"""
        return self.bind("navigationCompleted", handler)

    def navigate(self, url: str) -> None:
        """导航到绝对 URL，等价于 ``web.source = url``。"""
        self.source = str(url)

    def navigate_to_string(self, html: str) -> None:
        """直接渲染一段 HTML 字符串，不需要文件或本地服务器。

        地址栏概念在这类页面上不成立，宿主回报的地址通常是空串。
        """
        self._app._send_invoke(self._id, "navigate_to_string", {"html": str(html)})

    def reload(self) -> None:
        """重新加载当前页。"""
        self._app._send_invoke(self._id, "reload")

    def go_back(self) -> None:
        """后退。没有历史记录时宿主侧静默跳过。"""
        self._app._send_invoke(self._id, "go_back")

    def go_forward(self) -> None:
        """前进。没有可前进的历史时宿主侧静默跳过。"""
        self._app._send_invoke(self._id, "go_forward")

    # ---- 直接向宿主读状态（事件驱动之外的一条路） ----

    @property
    def browser_url(self) -> str:
        """立刻向宿主读一次浏览器地址，不等导航事件。冷启动 Core 未就绪时可能是空串。"""
        return str(self.query("currentUrl") or "")

    @property
    def can_go_back(self) -> bool:
        return bool(self.query("canGoBack"))

    @property
    def can_go_forward(self) -> bool:
        return bool(self.query("canGoForward"))

    @property
    def web_title(self) -> str:
        return str(self.query("webTitle") or "")

    def execute_script(self, script: str, request_id: str | None = None) -> str:
        """在页面里执行一段 JavaScript，返回请求 id。

        invoke 没有返回值，结果以 ``scriptResult`` 事件回推，
        用 ``on_script_result()`` 接收；``e.data["requestId"]`` 与这里返回的 id
        一致，并发执行多段脚本时不会混淆。``e.data["result"]`` 是 JSON 字符串，
        出错时给 ``e.data["error"]``。
        """
        self._script_seq += 1
        rid = request_id or f"s{self._script_seq}"
        self._app._send_invoke(
            self._id, "execute_script", {"script": str(script), "requestId": rid}
        )
        return rid

    def on_script_result(self, handler: Callable[..., Any]) -> str:
        return self.bind("scriptResult", handler)

    # ---- 页面 ↔ 宿主消息 ----

    def post_message(self, message: Any) -> None:
        """宿主 → 页面：字符串走 PostWebMessageAsString，其它值按 JSON 发。"""
        self._app._send_invoke(self._id, "post_web_message", {"message": message})

    def on_message(self, handler: Callable[..., Any]) -> str:
        """页面 → 宿主：页面里调用 ``window.chrome.webview.postMessage(...)``。

        ``e.data["data"]`` 是解析后的 JSON 值，``e.data["raw"]`` 是原始 JSON 字符串。
        """
        return self.bind("webMessage", handler)

    def on_content_loading(self, handler: Callable[..., Any]) -> str:
        return self.bind("contentLoading", handler)

    def on_dom_content_loaded(self, handler: Callable[..., Any]) -> str:
        return self.bind("domContentLoaded", handler)

    def on_process_failed(self, handler: Callable[..., Any]) -> str:
        """渲染进程崩溃；``e.data`` 含 kind / reason / exitCode。"""
        return self.bind("processFailed", handler)

    # ---- 新窗口：由 Python 回执决定 ----

    def on_new_window_request(self, handler: Callable[..., Any]) -> str:
        """页面调用 ``window.open`` 时触发；用 :meth:`respond_new_window` 回执。

        ``e.data["requestId"]`` 是回执 id；8 秒不回执按「拒绝」处理。
        **不挂这个回调时**，宿主按浏览器默认行为在当前视图打开目标地址。
        """
        return self.bind("newWindowRequested", handler)

    def respond_new_window(
        self, request_id: str, allow: bool, url: str | None = None
    ) -> None:
        """允许 = 在**当前视图**导航过去（可另给 url）；拒绝 = 丢弃这次开窗。

        当前模型是单 WebView2，不会真的创建第二个浏览器窗口。
        """
        args: dict[str, Any] = {"requestId": str(request_id), "allow": bool(allow)}
        if url is not None:
            args["url"] = str(url)
        self._app._send_invoke(self._id, "respond_new_window", args)

    # ---- 权限：可选回执 ----

    def on_permission_request(self, handler: Callable[..., Any]) -> str:
        """页面请求摄像头/麦克风/定位等权限时触发。

        ``e.data`` 含 ``requestId`` / ``kind`` / ``uri`` / ``isUserInitiated``。
        用 :meth:`respond_permission` 回执；不挂回调时交给 WebView2 默认行为，
        8 秒不回执同样保持默认。
        """
        return self.bind("permissionRequested", handler)

    def respond_permission(self, request_id: str, allow: bool) -> None:
        """允许或拒绝一项权限请求。"""
        self._app._send_invoke(
            self._id,
            "respond_permission",
            {"requestId": str(request_id), "allow": bool(allow)},
        )

    # ---- 证书错误：默认拒绝，可选逐次放行 ----

    def on_certificate_error(self, handler: Callable[..., Any]) -> str:
        """TLS 证书无效时触发（自签名、过期、域名不符等）。

        宿主**默认拒绝**并显示 WebView2 的错误页，同时会把原因作为一条
        warning 发给 Python（默认打到 stderr，或用 ``App(on_warning=...)``
        收集）。挂了这个回调后，``e.data`` 含 ``requestId`` / ``url`` /
        ``errorStatus``，用 :meth:`respond_certificate_error` 逐次决定是否放行::

            def trust(e):
                if e.data["url"].startswith("https://intranet/"):
                    web.respond_certificate_error(e.data["requestId"], True)

            web.on_certificate_error(trust)

        8 秒不回执按拒绝处理。放行只对该主机 + 证书生效，不是全局关闭校验。
        """
        return self.bind("certificateError", handler)

    def respond_certificate_error(self, request_id: str, allow: bool) -> None:
        """放行或拒绝一次证书错误；``allow=True`` 仅影响该请求的主机与证书。"""
        self._app._send_invoke(
            self._id,
            "respond_certificate_error",
            {"requestId": str(request_id), "allow": bool(allow)},
        )

    # ---- 资源拦截：可选回执 ----

    def on_web_resource_request(self, handler: Callable[..., Any]) -> str:
        """拦截页面的网络请求（广告过滤、改响应等）。

        ``e.data`` 含 ``requestId`` / ``url`` / ``method`` / ``headers`` /
        ``resourceContext``。用 :meth:`respond_resource` 回执；不挂回调不拦截。
        """
        return self.bind("webResourceRequested", handler)

    def respond_resource(
        self,
        request_id: str,
        action: str = "continue",
        status: int | None = None,
        content_type: str | None = None,
        body: str | None = None,
    ) -> None:
        """回执一个被拦截的请求。

        ``action`` 为 ``continue``（放行）、``cancel``（403）或 ``respond``
        （用 status/content_type/body 直接构造响应）。
        """
        if action not in ("continue", "cancel", "respond"):
            raise ValueError("action 只能是 continue / cancel / respond")
        args: dict[str, Any] = {"requestId": str(request_id), "action": action}
        if status is not None:
            args["status"] = int(status)
        if content_type is not None:
            args["contentType"] = str(content_type)
        if body is not None:
            args["body"] = str(body)
        self._app._send_invoke(self._id, "respond_resource", args)

    # ---- 下载：DownloadOperation 生命周期 ----

    def on_download_starting(self, handler: Callable[..., Any]) -> str:
        """下载开始前触发；用 :meth:`respond_download` 决定是否下载 / 改保存路径。"""
        return self.bind("downloadStarting", handler)

    def respond_download(
        self, download_id: str, allow: bool = True, file_path: str | None = None
    ) -> None:
        """回执：allow=False 取消；file_path 覆盖默认保存路径；8 秒超时按默认允许。"""
        args: dict[str, Any] = {"downloadId": str(download_id), "allow": bool(allow)}
        if file_path is not None:
            args["filePath"] = str(file_path)
        self._app._send_invoke(self._id, "respond_download", args)

    def download_action(self, download_id: str, action: str) -> None:
        """控制下载：``cancel`` / ``pause`` / ``resume``。"""
        if action not in ("cancel", "pause", "resume"):
            raise ValueError("action 只能是 cancel / pause / resume")
        self._app._send_invoke(
            self._id,
            "download_action",
            {"downloadId": str(download_id), "action": action},
        )

    def cancel_download(self, download_id: str) -> None:
        self.download_action(download_id, "cancel")

    def pause_download(self, download_id: str) -> None:
        self.download_action(download_id, "pause")

    def resume_download(self, download_id: str) -> None:
        self.download_action(download_id, "resume")

    def on_download_progress(self, handler: Callable[..., Any]) -> str:
        """``e.data`` 含 bytesReceived / totalBytes / state；宿主侧 100ms 节流。"""
        return self.bind("downloadProgress", handler)

    def on_download_state_changed(self, handler: Callable[..., Any]) -> str:
        """``e.data`` 含 state / interruptReason / filePath。"""
        return self.bind("downloadStateChanged", handler)

    # ---- DevTools / 设置 ----

    def open_devtools(self) -> None:
        self._app._send_invoke(self._id, "open_devtools")

    def _web_setting(self, key: str) -> Any:
        return self.query(key)

    def _set_web_setting(self, key: str, value: Any) -> None:
        self.configure(**{key: value})

    @property
    def muted(self) -> bool:
        return bool(self._web_setting("isMuted"))

    @muted.setter
    def muted(self, value: bool) -> None:
        self._set_web_setting("isMuted", bool(value))

    @property
    def user_agent(self) -> str:
        return str(self._web_setting("userAgent") or "")

    @user_agent.setter
    def user_agent(self, value: str) -> None:
        self._set_web_setting("userAgent", str(value))

    @property
    def script_enabled(self) -> bool:
        return bool(self._web_setting("isScriptEnabled"))

    @script_enabled.setter
    def script_enabled(self, value: bool) -> None:
        self._set_web_setting("isScriptEnabled", bool(value))

    @property
    def context_menus_enabled(self) -> bool:
        return bool(self._web_setting("areDefaultContextMenusEnabled"))

    @context_menus_enabled.setter
    def context_menus_enabled(self, value: bool) -> None:
        self._set_web_setting("areDefaultContextMenusEnabled", bool(value))

    @property
    def web_message_enabled(self) -> bool:
        return bool(self._web_setting("isWebMessageEnabled"))

    @web_message_enabled.setter
    def web_message_enabled(self, value: bool) -> None:
        self._set_web_setting("isWebMessageEnabled", bool(value))

    @property
    def zoom_control_enabled(self) -> bool:
        """是否允许用户 Ctrl+滚轮缩放（WinUI 3 不暴露程序化 zoomFactor）。"""
        return bool(self._web_setting("isZoomControlEnabled"))

    @zoom_control_enabled.setter
    def zoom_control_enabled(self, value: bool) -> None:
        self._set_web_setting("isZoomControlEnabled", bool(value))
