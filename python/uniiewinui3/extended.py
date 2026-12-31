"""扩展控件：补齐 WinUI 3 常用控件在 Python 侧的封装。

这些类和 :mod:`uniiewinui3.widgets` 里的基础控件遵循完全相同的规则：
只保存属性描述，赋值即发 patch，事件用 ``bind()`` 挂，运行时值用 ``query()`` 读。

命名与 C# 宿主 ``ExtendedControls`` 的 case 一一对应。少数控件因为
WinUI 自身的限制做了简化，见 README「已知限制」。
"""

from __future__ import annotations

from typing import Any, ClassVar, Iterable

from . import protocol
from .widgets import Widget


class _ValueWidget(Widget):
    """带一个主值的控件共用的 ``value`` / ``get()`` / ``set()``。"""

    _value_key: ClassVar[str] = "value"
    _default: ClassVar[Any] = 0
    _var_prop: ClassVar[str | None] = "value"
    _var_field: ClassVar[str | None] = "value"

    @property
    def value(self) -> Any:
        return self._props.get(self._value_key, self._default)

    @value.setter
    def value(self, value: Any) -> None:
        self.configure(**{self._value_key: value})

    def get(self) -> Any:
        return self.value

    def set(self, value: Any) -> None:
        self.value = value


class _TextWidget(_ValueWidget):
    _value_key: ClassVar[str] = "text"
    _default: ClassVar[Any] = ""
    _var_prop: ClassVar[str | None] = "text"
    _var_field: ClassVar[str | None] = "text"


class _ItemsWidget(Widget):
    """带 ``items`` 列表的控件共用选中项读取。"""

    _var_prop: ClassVar[str | None] = "selectedIndex"
    _var_field: ClassVar[str | None] = "index"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        if items is not None:
            kwargs.setdefault("items", list(items))
        super().__init__(master, **kwargs)

    @property
    def selected_index(self) -> int:
        """本地记住的选中下标；用户操作后由 change 事件同步。"""
        return int(self._props.get("selectedIndex", -1))

    @selected_index.setter
    def selected_index(self, index: int) -> None:
        self.configure(selected_index=index)

    @property
    def selected_item(self) -> Any:
        """向宿主读当前选中项（真实状态，不依赖本地缓存）。"""
        return self.query("selectedItem")

    @property
    def selected_items(self) -> list[Any]:
        """多选模式下所有选中项。"""
        return list(self.query("selectedItems") or [])

    @property
    def item_count(self) -> int:
        return int(self.query("itemCount") or 0)

    def scroll_to(self, index: int = 0) -> None:
        self._app._send_invoke(self._id, "scroll_to", {"index": index})


# --------------------------------------------------------------------------
# 表单输入
# --------------------------------------------------------------------------


class NumberBox(_ValueWidget):
    """带上下微调按钮的数字输入框。

    ``value`` / ``min`` / ``max`` / ``step_frequency`` 都是数值；
    ``spin`` 可取 ``compact``（默认）/ ``inline`` / ``hidden``。
    """

    _type = "NumberBox"

    def __init__(
        self,
        master: Any,
        value: float = 0,
        *,
        min: float = -float("inf"),
        max: float = float("inf"),
        step_frequency: float = 1,
        **kwargs: Any,
    ):
        # ±inf 不能进 JSON，只在用户真的给了有限值时才下发
        props: dict[str, Any] = {"value": value, "step_frequency": step_frequency}
        if min != -float("inf"):
            props["min"] = min
        if max != float("inf"):
            props["max"] = max
        props.update(kwargs)
        super().__init__(master, **props)


class PasswordBox(_TextWidget):
    """密码输入框（比 ``Entry(password=True)`` 更直白的类型名）。"""

    _type = "PasswordBox"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        super().__init__(master, text=text, **kwargs)


class Icon(Widget):
    """图标节点（Segoe Fluent Icons 码点）。

    ::

        ui.Icon(col, glyph="\\uE8A5", font_size=20, foreground="#0F6CBD")

    主要用途是放进 ``items.children`` 给列表项配图标。
    """

    _type = "Icon"

    def __init__(self, master: Any, glyph: str = "", **kwargs: Any):
        super().__init__(master, glyph=glyph, **kwargs)


class RichTextBlock(_TextWidget):
    """只读富文本块。

    两种写法：

    - ``text="纯文本"``：整段无格式
    - ``rich_text=[...]``：逐段混排，每段是 dict，字段：

      - ``text``：文字；``bold`` / ``italic`` / ``underline`` / ``size`` / ``color``：字形
      - ``url``：把这段文字变成超链接（点击由系统打开浏览器）
      - ``image``：内联图片路径 / data URI / http URL，可配 ``width`` / ``height``
      - ``break``：True 时另起一段；文字里的 ``\\n`` 也当段落分隔

    裸字符串可直接混进列表：``rich_text=["普通 ", {"text": "粗", "bold": True}]``。
    """

    _type = "RichTextBlock"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        # 默认换行，但允许调用方覆盖（之前硬编码会导致 wrap= 重复传参报错）
        kwargs.setdefault("wrap", True)
        super().__init__(master, text=text, **kwargs)


class RichEditBox(_TextWidget):
    """多行可编辑富文本框。

    除 ``text=`` 纯文本外，也接受 ``rich_text=[...]``（字段同
    :class:`RichTextBlock`）：文字格式、多段落、超链接样式与内联图片都支持。
    可编辑区里的超链接显示为蓝色下划线文字，不触发浏览器导航。
    """

    _type = "RichEditBox"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        kwargs.setdefault("height", 120)
        super().__init__(master, text=text, **kwargs)


class AutoSuggestBox(_TextWidget):
    """带建议列表的搜索框。

    ``items`` 是候选列表；``query_submitted`` / ``suggestion_chosen`` 事件
    分别对应回车提交和选中建议，``submit`` 也可以用。
    """

    _type = "AutoSuggestBox"

    def __init__(
        self,
        master: Any,
        text: str = "",
        *,
        items: Iterable[str] | None = None,
        **kwargs: Any,
    ):
        if items is not None:
            kwargs.setdefault("items", list(items))
        super().__init__(master, text=text, **kwargs)


class DatePicker(_ValueWidget):
    """日期选择。``date`` 用 ``YYYY-MM-DD`` 字符串。"""

    _type = "DatePicker"
    _value_key = "date"
    _default = ""
    _var_prop = "date"
    _var_field = "date"

    def __init__(self, master: Any, date: str = "", **kwargs: Any):
        super().__init__(master, date=date, **kwargs)


class TimePicker(_ValueWidget):
    """时间选择。``time`` 用 ``HH:MM`` 字符串。"""

    _type = "TimePicker"
    _value_key = "time"
    _default = ""
    _var_prop = "time"
    _var_field = "time"

    def __init__(self, master: Any, time: str = "12:00", **kwargs: Any):
        super().__init__(master, time=time, **kwargs)


class CalendarDatePicker(DatePicker):
    """下拉日历式的日期选择。"""

    _type = "CalendarDatePicker"


class CalendarView(DatePicker):
    """整月日历。``selection_mode`` 可取 ``single`` / ``multiple`` / ``none``。

    单选用 ``value`` / ``date``（``YYYY-MM-DD``）；多选读 ``dates``（字符串列表，
    按选中顺序）。``on_change`` 事件的 ``e.data["dates"]`` 同样是完整列表。
    """

    _type = "CalendarView"

    def __init__(self, master: Any, date: str = "", **kwargs: Any):
        kwargs.setdefault("height", 320)
        super().__init__(master, date=date, **kwargs)

    @property
    def dates(self) -> list[str]:
        """当前选中的全部日期（多选），``YYYY-MM-DD`` 字符串列表。"""
        return list(self._props.get("dates") or ([self.value] if self.value else []))


class RatingControl(_ValueWidget):
    """星级评分，``value`` 默认 0，``max_rating`` 默认 5。"""

    _type = "RatingControl"

    def __init__(self, master: Any, value: float = 0, **kwargs: Any):
        super().__init__(master, value=value, **kwargs)


class ColorPicker(_ValueWidget):
    """颜色选择器。``color`` 用 ``#AARRGGBB`` 或 ``#RRGGBB``。"""

    _type = "ColorPicker"
    _value_key = "color"
    _default = "#FFFFFFFF"
    _var_prop = "color"
    _var_field = "color"

    def __init__(self, master: Any, color: str = "#FFFFFFFF", **kwargs: Any):
        super().__init__(master, color=color, **kwargs)


class DropDownButton(Widget):
    """点击弹出菜单的按钮；菜单项用 ``set_menu()`` 设置，点击回 ``menu`` 事件。"""

    _type = "DropDownButton"

    def __init__(self, master: Any, text: str = "选择", **kwargs: Any):
        super().__init__(master, text=text, **kwargs)


class ToggleSplitButton(Widget):
    """带开关状态的分段按钮。"""

    _type = "ToggleSplitButton"
    _var_prop = "checked"
    _var_field = "checked"

    def __init__(self, master: Any, text: str = "选项", checked: bool = False, **kwargs: Any):
        super().__init__(master, text=text, checked=checked, **kwargs)

    @property
    def value(self) -> bool:
        return bool(self._props.get("checked", False))

    @value.setter
    def value(self, checked: bool) -> None:
        self.configure(checked=checked)


class PersonPicture(Widget):
    """头像。``display_name`` 显示姓名，``initials`` 直接指定首字母。"""

    _type = "PersonPicture"

    def __init__(self, master: Any, display_name: str = "", **kwargs: Any):
        super().__init__(master, display_name=display_name, **kwargs)


# --------------------------------------------------------------------------
# 数据 / 导航
# --------------------------------------------------------------------------


class DataGrid(Widget):
    """表格（宿主自绘）。

    ``columns`` 是表头列表：字符串（表头与键同名）或
    ``{"header": "姓名", "key": "name", "width": 120}``；
    ``rows`` 是行列表，每行 ``{"name": "张三", "age": "20"}`` 这样的字典。
    值会转成字符串显示，键名要和列的 ``key`` 对应。::

        ui.DataGrid(win,
            columns=["姓名", {"header": "年龄", "key": "age", "width": 80}],
            rows=[{"姓名": "张三", "age": "20"}],
            height=240)
    """

    _type = "DataGrid"

    def __init__(
        self,
        master: Any,
        columns: Iterable[Any] | None = None,
        rows: Iterable[Any] | None = None,
        **kwargs: Any,
    ):
        self._columns: list[Any] = list(columns) if columns is not None else []
        if columns is not None:
            kwargs["columns"] = self._columns
        if rows is not None:
            kwargs["rows"] = list(rows)
        self._rows: list[Any] = list(rows) if rows is not None else []
        kwargs.setdefault("height", 240)
        super().__init__(master, **kwargs)

    def set_rows(self, rows: Iterable[Any]) -> None:
        """运行期替换全部行。"""
        self._rows = list(rows)
        self.configure(rows=self._rows)

    @property
    def selected_cells(self) -> list[tuple[int, int]]:
        """当前选中的单元格，``[(行号, 列号), ...]``（向宿主读实时状态）。"""
        raw = self.query("selectedCells") or []
        return [(int(pair[0]), int(pair[1])) for pair in raw if len(pair) >= 2]

    @property
    def selected_items(self) -> list[Any]:
        """选中单元格所在行的数据（去重，按行号排序）。"""
        rows = sorted({r for r, _ in self.selected_cells})
        return [self._rows[r] for r in rows if 0 <= r < len(self._rows)]

    def set_selected_cells(self, cells: Iterable[tuple[int, int]]) -> None:
        """设置选中单元格，``cells`` 为 ``[(行号, 列号), ...]``。"""
        self.configure(selectedCells=[list(pair) for pair in cells])

    def on_cell_edit(self, handler: Callable[..., Any]) -> str:
        """单元格编辑提交回调（需 ``editable=True``）。

        双击单元格进入透明编辑框，Enter 或失焦提交、Esc 取消。回调前会先同步
        更新内部行缓存；``e.data`` 含 ``row``（源行号）/ ``col`` / ``key`` /
        ``value``（新值）/ ``oldValue``。
        """
        def wrapped(e: Any) -> Any:
            data = getattr(e, "data", None) or {}
            try:
                r = int(data["row"])
                k = str(data["key"])
                if 0 <= r < len(self._rows) and isinstance(self._rows[r], dict):
                    self._rows[r][k] = str(data["value"])
            except Exception:
                pass
            return handler(e)

        return self.bind("cellEdit", wrapped)

    @property
    def editable(self) -> bool:
        """是否处于可编辑模式（双击单元格编辑）。"""
        return bool(self._props.get("editable", False))

    @editable.setter
    def editable(self, value: bool) -> None:
        self.configure(editable=bool(value))

    def select_all(self) -> None:
        """选中全部单元格。"""
        if not self._rows:
            return
        self.set_selected_cells(
            [(r, c) for r in range(len(self._rows)) for c in range(len(self._columns))])

    def clear_selection(self) -> None:
        """清空选中。"""
        self.set_selected_cells([])


class GridView(_ItemsWidget):
    """网格列表。``selection_mode`` 支持 ``single`` / ``multiple`` / ``extended``。"""

    _type = "GridView"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 200)
        super().__init__(master, items, **kwargs)


class FlipView(_ItemsWidget):
    """一次显示一项、可左右翻页的列表。"""

    _type = "FlipView"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 200)
        super().__init__(master, items, **kwargs)


class Pivot(_ItemsWidget):
    """顶部标签切换。"""

    _type = "Pivot"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 200)
        super().__init__(master, items, **kwargs)


class TabView(_ItemsWidget):
    """标签页容器。

    两类子元素都是真正的标签页（宿主里都是 ``TabViewItem``），区别只在行为：

    - :class:`PinnedTab` —— 固定选项卡，**不可关闭、不可拖动重排**，永远排在
      标签条最前面；同样能放子控件、同样支持 ``icon``。
    - :class:`TabPage` —— 普通标签页，**可拖动重排、可关闭**，也能放子控件。

    ``items=[...]`` 仍是快捷写法，生成一组可关闭的普通标签页（不能放子控件）。
    用 ``PinnedTab`` / ``TabPage`` 子节点时不要再传 ``items``，两者会同时出现在
    标签条上。

    关闭按钮点击后宿主回 ``tabCloseRequested``，容器默认销毁对应 ``TabPage``
    （走 :meth:`Widget.destroy`）；用户仍可 ``bind("tabCloseRequested", fn)``
    收到通知，两种逻辑互不抢占。
    """

    _type = "TabView"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 200)
        kwargs.setdefault("can_reorder_tabs", True)
        super().__init__(master, items, **kwargs)

    def _on_event(self, event: Any) -> None:
        # 内部钩子先于用户回调执行，且不会被 bind() 覆盖（见 App._dispatch_event）。
        # 用户点关闭时把对应节点从 Python 侧控件树里摘掉，否则宿主移除了标签、
        # Python 还留着一个孤儿节点，后续 set/query 都会报 unknown-node。
        if event.name != "tabCloseRequested":
            return
        node_id = event.data.get("nodeId")
        if not isinstance(node_id, str):
            value = event.data.get("value")
            for child in list(self._children):
                if getattr(child, "text", None) == value:
                    node_id = child._id
                    break
        if isinstance(node_id, str):
            target = self._app._nodes.get(node_id)
            if target is not None:
                target.destroy()

    def add_page(self, text: str, **kwargs: Any) -> "TabPage":
        """追加一个可移动、可关闭的标签页，返回可放子控件的容器。"""
        return TabPage(self, text, **kwargs)

    def add_pinned(self, text: str, **kwargs: Any) -> "PinnedTab":
        """追加一个不可移动、不可关闭的固定选项卡（同样是标签页）。"""
        return PinnedTab(self, text, **kwargs)


class PinnedTab(Widget):
    """固定选项卡：真正的标签页，只是不能关闭、不能拖动重排。

    宿主里它和 :class:`TabPage` 一样是 ``TabViewItem``，区别只有两点：
    ``IsClosable=false``，以及拖动会被取消；用户把普通标签拖到它前面时，
    拖动结束后固定标签会整块归位到最前面。

    因此它同样能放子控件、同样支持 ``icon``（Segoe 字形或本地图片路径），
    选中时同样回 ``tabSelected`` 事件，``data`` 带 ``value`` / ``nodeId``。

    ``min_width`` / ``max_width`` 直接约束标签宽度；标题超宽时自动用 ``…``
    省略，读回 ``text`` 仍是完整原文。
    """

    _type = "PinnedTab"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        kwargs.setdefault("text", text)
        super().__init__(master, **kwargs)

    def select(self) -> None:
        """把这个固定选项卡切到前台（和点它一下等价）。"""
        self._app._send_invoke(self._id, "select_tab")


class TabPage(Widget):
    """普通标签页：可拖动重排、可关闭，并且能放子控件。

    ``closable=False`` 可关掉关闭按钮；``icon`` 支持 Segoe 字形（如
    ``"\\uE80F"``）或本地图片路径（``.png`` / ``.jpg`` / ``.ico`` / ``.bmp`` /
    ``.svg``）。SVG 由宿主用 ``SvgImageSource`` 栅格化，高 DPI 下也清晰。

    ``min_width`` / ``max_width`` 直接约束标签宽度；标题超宽时自动用 ``…``
    省略，读回 ``text`` 仍是完整原文。

    子控件直接写在下面即可，宿主会在 ``TabViewItem.Content`` 里预置一层
    ``StackPanel``，挂载规则和 :class:`Column` 完全一致。
    """

    _type = "TabPage"

    def __init__(self, master: Any, text: str = "", **kwargs: Any):
        kwargs.setdefault("text", text)
        kwargs.setdefault("closable", True)
        super().__init__(master, **kwargs)

    def close(self) -> None:
        """程序化关闭：等价于用户点关闭按钮。"""
        self.destroy()

    def select(self) -> None:
        """把这个标签页切到前台。"""
        self._app._send_invoke(self._id, "select_tab")


class TreeView(_ItemsWidget):
    """树。``items`` 里可以放 ``{"label": "父", "children": [...]}`` 表示层级。"""

    _type = "TreeView"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 220)
        super().__init__(master, items, **kwargs)


class NavigationView(_ItemsWidget):
    """WinUI 原生导航侧栏（和用 ListBox 模拟的自动收缩侧栏不是一回事）。

    ``pane_display_mode`` 可取 ``left`` / ``top`` / ``compact`` / ``minimal``。
    子控件会放进右侧内容区。
    """

    _type = "NavigationView"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 320)
        super().__init__(master, items, **kwargs)


class MenuBar(_ItemsWidget):
    """顶部菜单栏，点击项回 ``click`` 事件，``e.data["index"]`` 是下标。"""

    _type = "MenuBar"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        super().__init__(master, items, **kwargs)


class CommandBar(_ItemsWidget):
    """命令栏，点击回 ``click`` 事件。"""

    _type = "CommandBar"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        super().__init__(master, items, **kwargs)


class ToolBar(Widget):
    """内置工具栏。

    每一项可以是字符串，也可以是字典::

        {"label": "保存", "icon": "\\uE105", "key": "save"}
        {"label": "粗体", "icon": "\\uE8DD", "toggle": True, "checked": False}
        {"separator": True}

    点击发 ``click``，切换项发 ``change``；事件数据含 ``index`` / ``key`` /
    ``label`` / ``checked``。::
    """

    _type = "ToolBar"

    def __init__(
        self,
        master: Any,
        items: Iterable[Any] | None = None,
        **kwargs: Any,
    ):
        if items is not None:
            kwargs.setdefault("items", list(items))
        super().__init__(master, **kwargs)

    @property
    def items(self) -> list[Any]:
        return list(self._props.get("items", []))

    def set_items(self, items: Iterable[Any]) -> None:
        self.configure(items=list(items))

    def add_item(self, item: Any) -> None:
        values = self.items
        values.append(item)
        self.configure(items=values)

    def clear(self) -> None:
        self.configure(items=[])


class BreadcrumbBar(_ItemsWidget):
    """面包屑导航，点击回 ``itemClick`` 事件。"""

    _type = "BreadcrumbBar"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        super().__init__(master, items, **kwargs)


class ItemsView(_ItemsWidget):
    """WinUI 1.8 的现代化集合视图（列表/网格统一控件）。"""

    _type = "ItemsView"

    def __init__(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
        kwargs.setdefault("height", 200)
        super().__init__(master, items, **kwargs)


class RadioButtons(_ItemsWidget):
    """成组单选按钮。"""

    _type = "RadioButtons"


class SelectorBar(_ItemsWidget):
    """WinUI 1.8 的选择条。"""

    _type = "SelectorBar"


# --------------------------------------------------------------------------
# 信息 / 容器
# --------------------------------------------------------------------------


class InfoBar(Widget):
    """应用内提示条。``severity`` 可取 ``info`` / ``success`` / ``warning`` / ``error``。"""

    _type = "InfoBar"

    def __init__(
        self,
        master: Any,
        title: str = "",
        message: str = "",
        *,
        severity: str = "info",
        **kwargs: Any,
    ):
        super().__init__(master, title=title, message=message, severity=severity, **kwargs)

    def show(self) -> None:
        self._app._send_invoke(self._id, "show")

    def hide(self) -> None:
        self._app._send_invoke(self._id, "hide")


class Expander(Widget):
    """可折叠容器，子控件放在 Content 里。"""

    _type = "Expander"
    _var_prop = "isExpanded"
    _var_field = "expanded"

    def __init__(self, master: Any, header: str = "", is_expanded: bool = False, **kwargs: Any):
        super().__init__(master, header=header, is_expanded=is_expanded, **kwargs)

    @property
    def value(self) -> bool:
        return bool(self._props.get("isExpanded", False))

    @value.setter
    def value(self, expanded: bool) -> None:
        self.configure(is_expanded=expanded)

    def show(self) -> None:
        self._app._send_invoke(self._id, "show")

    def hide(self) -> None:
        self._app._send_invoke(self._id, "hide")


class BorderBox(Widget):
    """带背景/边框的通用容器，可以放子控件。"""

    _type = "BorderBox"


class Viewbox(Widget):
    """把子内容等比缩放填满可用空间。"""

    _type = "Viewbox"


class RelativePanel(Widget):
    """相对布局面板，按子控件之间的关系定位。

    附加属性直接写在**子控件**上，引用兄弟节点时传 Widget 对象或节点 id：

    - 与面板对齐（bool）：``align_left_with_panel``、``align_right_with_panel``、
      ``align_top_with_panel``、``align_bottom_with_panel``、
      ``align_horizontal_center_with_panel``、``align_vertical_center_with_panel``
    - 相对兄弟节点（Widget 或 id）：``above``、``below``、``left_of``、``right_of``、
      ``align_left_with``、``align_right_with``、``align_top_with``、
      ``align_bottom_with``、``align_horizontal_center_with``、
      ``align_vertical_center_with``

    ::

        panel = ui.RelativePanel(win, height=160)
        a = ui.Label(panel, "左上角", align_left_with_panel=True, align_top_with_panel=True)
        ui.Label(panel, "A 下方", below=a, align_left_with=a)
    """

    _type = "RelativePanel"

    def __init__(self, master: Any, **kwargs: Any):
        kwargs.setdefault("height", 160)
        super().__init__(master, **kwargs)


class TwoPaneView(Widget):
    """双栏容器，子控件进 Pane1；``pane_priority`` 可切到 Pane2。"""

    _type = "TwoPaneView"

    def __init__(self, master: Any, **kwargs: Any):
        kwargs.setdefault("height", 220)
        super().__init__(master, **kwargs)


class RefreshContainer(Widget):
    """下拉刷新容器，触发 ``refreshRequested`` 事件。"""

    _type = "RefreshContainer"

    def __init__(self, master: Any, **kwargs: Any):
        kwargs.setdefault("height", 200)
        super().__init__(master, **kwargs)


class Canvas(Widget):
    """画布，同名双逻辑——按有没有 ``shapes`` 自动选渲染路径：

    - **传 shapes**（快）：整块图元数组一次下发、GPU 重绘，适合几千图元；
      图元不是 UIElement，命中测试要自己在 Python 侧算::

          canvas = ui.Canvas(win, width=800, height=600, shapes=[
              {"type": "line", "x1": 0, "y1": 0, "x2": 200, "y2": 120},
          ])
          canvas.update_shapes([{"id": "p1", "cx": 40}])

    - **不传 shapes**（可交互）：每个图元是独立 XAML 元素，用 ``left`` / ``top``
      定位、能单独绑事件::

          canvas = ui.Canvas(win, width=800, height=600)
          ui.Rect(canvas, left=20, top=30, width=100, height=60, fill="#0F6CBD")

    ``view`` 控制整体缩放平移，两条路径都支持，开销与图元数量无关。
    :class:`Canvas2D` 是强制走第一条路径的同名别名。
    """

    _type = "Canvas"

    def __init__(
        self,
        master: Any,
        *,
        view: dict[str, Any] | None = None,
        shapes: list[dict[str, Any]] | None = None,
        **kwargs: Any,
    ):
        if view is not None:
            kwargs["view"] = view
        if shapes is not None:
            kwargs["shapes"] = shapes
        super().__init__(master, **kwargs)

    def update_shapes(self, updates: list[dict[str, Any]]) -> None:
        """按 ``id`` 增量更新 shapes 模式的图元，只发变化的字段。

        仅在构造时给了 ``shapes`` 的画布上有效。走 invoke 通道即时生效。
        """
        if not updates:
            return
        self._app._send_invoke(self._id, "update_shapes", {"updates": updates})


class VMPlace(Widget):
    """虚拟绝对定位容器，对应 tkinter 的 ``place()`` 布局。

    子控件用 ``widget.place(x=, y=, relx=, rely=, ...)`` 定位。所有坐标计算
    都在宿主 C# 端 ``VmPlacePanel`` 完成——本容器只需给出确定尺寸，窗口
    缩放时子控件位置自动重算，Python 端不参与。

    可嵌套：``VMPlace`` 本身也是控件，放进另一个 ``VMPlace`` 时同样用
    ``place()`` 定位。最外层（直接放在窗口根下）用 ``pack()`` 或容器尺寸
    属性决定自身位置——窗口根不是 ``VMPlace``，对它调 ``place()`` 会报错。

    给一个确定尺寸才能用相对定位::

        stage = ui.VMPlace(win, width=800, height=600)
        ui.Button(stage, "确定", width=100, height=36).place(relx=0.5, rely=0.5,
                                                              anchor="center")
        # 嵌套：内层用 place 定位到外层的右下角
        inner = ui.VMPlace(stage, width=200, height=150)
        inner.place(relx=1, rely=1, anchor="se")
        ui.Label(inner, "角落", width=60, height=24).place(x=10, y=10)
    """

    _type = "VMPlace"

    def __init__(self, master: Any, **kwargs: Any):
        super().__init__(master, **kwargs)


class Svg(Widget):
    """完整 SVG 控件。

    走宿主 Win2D 的 Direct2D SVG 文档模型，不是 ``Image(.svg)`` 那种静态图片。
    支持 ``viewBox``、路径/形状/分组、线性/径向渐变、clipPath、mask、filter、
    文本与 textPath。源可以是 SVG 文件路径、``data:image/svg+xml,...`` 或原始 XML。

    ::

        ui.Svg(win, text='<svg viewBox="0 0 100 100">'
                         '<circle cx="50" cy="50" r="40" fill="red"/></svg>',
               width=200, height=200)
    """

    _type = "Svg"

    def __init__(
        self,
        master: Any,
        *,
        source: str | None = None,
        text: str | None = None,
        preserve_aspect_ratio: bool = True,
        **kwargs: Any,
    ):
        if source is not None:
            kwargs["source"] = source
        if text is not None:
            kwargs["svgText"] = text
        kwargs.setdefault("preserveAspectRatio", preserve_aspect_ratio)
        super().__init__(master, **kwargs)

    def set_text(self, xml: str) -> None:
        """运行期替换 SVG XML 文本。"""
        self.configure(svgText=xml)

    def set_source(self, source: str) -> None:
        """运行期替换文件路径 / data URI / XML 文本。"""
        self.configure(source=source)


class _Shape(Widget):
    """图元基类：统一 ``fill`` / ``stroke`` / ``stroke_width`` 入口。

    三个参数都只在非 None 时下发，避免把宿主默认值覆盖成空。
    """

    def __init__(
        self,
        master: Any,
        *,
        fill: str | None = None,
        stroke: str | None = None,
        stroke_width: float | None = None,
        **kwargs: Any,
    ):
        if fill is not None:
            kwargs["fill"] = fill
        if stroke is not None:
            kwargs["stroke"] = stroke
        if stroke_width is not None:
            kwargs["stroke_width"] = stroke_width
        super().__init__(master, **kwargs)


class Rect(_Shape):
    """矩形。``left`` / ``top`` 定位，``radius_x`` / ``radius_y`` 圆角。"""

    _type = "Rect"


class Ellipse(_Shape):
    """椭圆，尺寸由 ``width`` / ``height`` 决定。"""

    _type = "Ellipse"


class Line(_Shape):
    """直线：``x1, y1`` → ``x2, y2``。"""

    _type = "Line"

    def __init__(self, master: Any, x1: float = 0, y1: float = 0, x2: float = 0, y2: float = 0, **kwargs: Any):
        kwargs.update({"x1": x1, "y1": y1, "x2": x2, "y2": y2})
        super().__init__(master, **kwargs)


class Path(_Shape):
    """路径，``d`` 用 SVG 路径语法（M / L / C / Q / A / Z …）。

    XAML 的路径标记与 SVG 基本互通，可以直接把 SVG 里的 d 传进来。
    """

    _type = "Path"

    def __init__(self, master: Any, d: str = "", **kwargs: Any):
        if d:
            kwargs["d"] = d
        super().__init__(master, **kwargs)


class Polygon(_Shape):
    """闭合多边形，``points`` 用 ``[[x, y], ...]``。"""

    _type = "Polygon"

    def __init__(self, master: Any, points: list[list[float]] | None = None, **kwargs: Any):
        if points is not None:
            kwargs["points"] = points
        super().__init__(master, **kwargs)


class Polyline(Polygon):
    """折线（不闭合），与 Polygon 同构。"""

    _type = "Polyline"


class Canvas2D(Canvas):
    """Win2D 批量画布，:class:`Canvas` 的强制 shapes 别名。

    两者是同一个节点类型、同名双逻辑：这个别名在构造时强制带上 ``shapes``，
    因此总是走 Win2D 路径（整块数组一条 patch、GPU 重绘），适合几千图元、
    要满帧的渲染。图元不是 UIElement，命中测试要自己在 Python 侧算。
    旧代码 ``ui.Canvas2D(...)`` 不用改就能跑；新代码也可以直接写
    ``ui.Canvas(shapes=...)``。

    图元格式（``type`` 决定其余字段）::

        {"type": "line",    "x1", "y1", "x2", "y2", "stroke", "strokeWidth"}
        {"type": "rect",    "x", "y", "w", "h", "radius", "fill", "stroke", "strokeWidth"}
        {"type": "ellipse", "cx", "cy", "rx", "ry", "fill", "stroke", "strokeWidth"}
        {"type": "path",    "d", "fill", "stroke", "strokeWidth"}
        {"type": "polygon", "points", "fill", "stroke", "strokeWidth"}
        {"type": "text",    "x", "y", "text", "size", "color"}

    ``d`` 与 :class:`Path` 用同一套 SVG 路径语法。
    改 ``shapes`` 会触发整块重绘；``shapes`` 也可以直接赋值。
    """

    # 同名双逻辑：与 Canvas 发同一个节点类型，构造时强制带 shapes 走 Win2D 路径。
    def __init__(self, master: Any, shapes: list[dict[str, Any]] | None = None, **kwargs: Any):
        super().__init__(master, shapes=shapes if shapes is not None else [], **kwargs)


def checker_texture(
    width: int = 128,
    height: int = 128,
    cell: int = 16,
    color_a: str = "#FFFFFF",
    color_b: str = "#C8D8E8",
) -> dict[str, Any]:
    """生成棋盘格纹理，返回可直接放进 ``material["texture"]`` 的字典。

    纯 Python 计算，不依赖 PIL。像素自顶行开始按 ``B, G, R, A`` 排列，
    上传时由宿主翻转成 D3D11 需要的底行优先顺序。

    :param cell: 单格边长（像素），必须为正
    :param color_a / color_b: 两个交替的 ``#RRGGBB`` 颜色
    """
    if width <= 0 or height <= 0 or cell <= 0 or width > 4096 or height > 4096:
        raise ValueError("纹理尺寸须在 1..4096 之间，cell 须为正")

    def rgb(hex_color: str) -> tuple[int, int, int]:
        text = hex_color.lstrip("#")
        if len(text) != 6:
            raise ValueError(f"颜色须为 #RRGGBB：{hex_color}")
        return int(text[0:2], 16), int(text[2:4], 16), int(text[4:6], 16)

    a, b = rgb(color_a), rgb(color_b)
    data: list[int] = []
    for y in range(height):
        row = y // cell
        for x in range(width):
            r, g, bl = a if (x // cell + row) % 2 == 0 else b
            data.extend((bl, g, r, 255))
    return {"width": width, "height": height, "data": data}


def solid_texture(color: str, width: int = 4, height: int = 4) -> dict[str, Any]:
    """生成单色纹理，常用于给无贴图网格加一层统一底色。"""
    text = color.lstrip("#")
    if len(text) != 6:
        raise ValueError(f"颜色须为 #RRGGBB：{color}")
    r, g, b = int(text[0:2], 16), int(text[2:4], 16), int(text[4:6], 16)
    if width <= 0 or height <= 0 or width > 4096 or height > 4096:
        raise ValueError("纹理尺寸须在 1..4096 之间")
    return {
        "width": width,
        "height": height,
        "data": [b, g, r, 255] * (width * height),
    }


def png_texture(path: str | Path) -> dict[str, Any]:
    """读取 PNG 文件为纹理字典（仅标准库，支持 8 位 RGB/RGBA、非隔行）。

    逐行反滤波后转成 ``B, G, R, A`` 字节流；不支持的颜色类型会抛 ``ValueError``。
    需要更复杂格式（JPEG、16 位、隔行）时，请自行解码后按同样结构传入。
    """
    import pathlib
    import struct
    import zlib

    raw = pathlib.Path(path).read_bytes()
    if raw[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("不是 PNG 文件")

    pos = 8
    width = height = bit_depth = color_type = 0
    idat = bytearray()
    while pos + 8 <= len(raw):
        length = struct.unpack(">I", raw[pos : pos + 4])[0]
        kind = raw[pos + 4 : pos + 8]
        chunk = raw[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if kind == b"IHDR":
            width, height, bit_depth, color_type, compression, filtering, interlace = struct.unpack(
                ">IIBBBBB", chunk[:13]
            )
            if compression or filtering or interlace:
                raise ValueError("仅支持非隔行、标准压缩/滤波的 PNG")
        elif kind == b"IDAT":
            idat.extend(chunk)
        elif kind == b"IEND":
            break

    if bit_depth != 8 or color_type not in (2, 6):
        raise ValueError(f"仅支持 8 位 RGB/RGBA 的 PNG（收到 depth={bit_depth}, type={color_type}）")

    channels = 3 if color_type == 2 else 4
    stride = width * channels
    decoded = zlib.decompress(bytes(idat))
    if len(decoded) < (stride + 1) * height:
        raise ValueError("PNG 数据不完整")

    out: list[int] = []
    prev = bytearray(stride)
    offset = 0
    for _ in range(height):
        filter_type = decoded[offset]
        line = bytearray(decoded[offset + 1 : offset + 1 + stride])
        offset += 1 + stride
        for i in range(stride):
            left = line[i - channels] if i >= channels else 0
            up = prev[i]
            up_left = prev[i - channels] if i >= channels else 0
            if filter_type == 1:
                line[i] = (line[i] + left) & 0xFF
            elif filter_type == 2:
                line[i] = (line[i] + up) & 0xFF
            elif filter_type == 3:
                line[i] = (line[i] + (left + up) // 2) & 0xFF
            elif filter_type == 4:
                p = left + up - up_left
                pa, pb, pc = abs(p - left), abs(p - up), abs(p - up_left)
                predictor = left if pa <= pb and pa <= pc else (up if pb <= pc else up_left)
                line[i] = (line[i] + predictor) & 0xFF
            elif filter_type != 0:
                raise ValueError(f"未知 PNG 滤波类型 {filter_type}")
        for x in range(width):
            r, g, b = line[x * channels], line[x * channels + 1], line[x * channels + 2]
            a = line[x * channels + 3] if channels == 4 else 255
            out.extend((b, g, r, a))
        prev = line

    return {"width": width, "height": height, "data": out}


class Viewport3D(Widget):
    """D3D11 三维视口：真 GPU 管线，可切换着色模型、材质与纹理。

    与 :class:`Canvas2D` 的区别是「谁来算」：

    - ``Canvas2D`` 每帧由 Python 投影、排序、下发多边形，面数上限几百
    - ``Viewport3D`` 只把网格、材质和相机交出去，渲染循环完全在宿主里跑，
      面数上限几十万，且不产生跨进程流量

    ``mesh`` 支持：

    ::

        {
            "vertices": [[x, y, z], ...],
            "indices": [0, 1, 2, ...],
            "uv": [[u, v], ...],        # 可选，纹理坐标
            "normals": [[x, y, z], ...], # 可选，省略则按面法线累加
            "color": "#4FC3F7",          # 基础色（兼容旧写法）
        }

    ``material`` 支持：

    - ``color`` / ``opacity``：基础色与不透明度
    - ``shading``：``"lambert"``（默认）/ ``"phong"`` / ``"unlit"`` / ``"normals"``
    - ``ambient``（0..1 灰度）或 ``ambientColor``（``#RRGGBB``）
    - ``specularColor`` / ``specular``（高光强度）/ ``shininess``（1..512）
    - ``light``：``{"direction": [x,y,z], "intensity": 0.68, "color": "#FFFFFF",
      "point": {"x":0,"y":2,"z":0,"radius":5,"intensity":1,"color":"#FFFFFF"}}``
    - ``texture``：:func:`checker_texture` / :func:`solid_texture` / :func:`png_texture`
      返回的字典；传 ``"none"`` 移除贴图
    - ``textureScaleU`` / ``textureScaleV``：纹理重复次数
    - ``flat``：平面着色（默认 true，锐利棱角不被抹圆）；false 用平滑法线
    - ``skyColor`` / ``skyIntensity`` / ``groundColor``：半球环境光，给背光面层次
    - ``rim``：边缘光强度，勾出背光面轮廓
    - ``wireframe``：线框模式；``cull``：``"back"`` / ``"front"`` / ``"none"``
    - ``background``：清屏色

    ``camera`` 是轨道相机（绕原点）：

    ::

        {"yaw": 30, "pitch": 20, "distance": 4, "autoRotate": 0, "fov": 45}

    ``autoRotate`` 为每秒自转角度，0 表示不自转。
    """

    _type = "Viewport3D"

    def __init__(
        self,
        master: Any,
        mesh: dict[str, Any] | None = None,
        camera: dict[str, Any] | None = None,
        material: dict[str, Any] | None = None,
        **kwargs: Any,
    ):
        if mesh is not None:
            kwargs["mesh"] = mesh
        if camera is not None:
            kwargs["camera"] = camera
        if material is not None:
            kwargs["material"] = material
        super().__init__(master, **kwargs)


class TrayIcon:
    """系统托盘图标。

    ::

        tray = ui.TrayIcon("main", icon="C:/path/to/app.ico", tooltip="我的应用")
        tray.on_click(lambda e: print("clicked"))
        tray.on_right_click(lambda e: print("right clicked"))
        tray.destroy()

    ``icon`` 是 .ico 文件的路径。不传时显示空白图标（仍可点）。
    点击回调收到的事件 ``data`` 是空字典。
    """

    def __init__(
        self,
        icon_id: str = "main",
        *,
        icon: str | None = None,
        tooltip: str | None = None,
        app: Any | None = None,
    ):
        self._app = app if app is not None else _default_app()
        self._id = icon_id
        self._spec: dict[str, Any] = {}
        if icon is not None:
            self._spec["icon"] = icon
        if tooltip is not None:
            self._spec["tooltip"] = tooltip
        self._handlers: dict[str, Any] = {}
        self._app._register_tray(self)
        self._app._host_send(protocol.tray("create", self._id, self._spec))

    def update(self, *, icon: str | None = None, tooltip: str | None = None) -> None:
        spec: dict[str, Any] = {}
        if icon is not None:
            spec["icon"] = icon
        if tooltip is not None:
            spec["tooltip"] = tooltip
        self._spec.update(spec)
        self._app._host_send(protocol.tray("update", self._id, spec))

    def destroy(self) -> None:
        self._app._unregister_tray(self._id)
        self._app._host_send(protocol.tray("destroy", self._id))

    def on_click(self, handler: Any) -> None:
        self._bind("click", handler)

    def on_double_click(self, handler: Any) -> None:
        self._bind("doubleClick", handler)

    def on_right_click(self, handler: Any) -> None:
        self._bind("rightClick", handler)

    def on_middle_click(self, handler: Any) -> None:
        self._bind("middleClick", handler)

    def _bind(self, what: str, handler: Any) -> None:
        handler_id = self._app._register_handler(handler)
        self._handlers[what] = handler_id

    def _dispatch(self, what: str) -> None:
        handler_id = self._handlers.get(what)
        if not handler_id:
            return
        handler = self._app._handlers.get(handler_id)
        if handler:
            handler(None)


def _default_app() -> Any:
    from .app import App
    return App.default()


__all__ = [
    "NumberBox",
    "PasswordBox",
    "Icon",
    "RichTextBlock",
    "RichEditBox",
    "AutoSuggestBox",
    "DatePicker",
    "TimePicker",
    "CalendarDatePicker",
    "CalendarView",
    "RatingControl",
    "ColorPicker",
    "DropDownButton",
    "ToggleSplitButton",
    "PersonPicture",
    "GridView",
    "FlipView",
    "Pivot",
    "TabView",
    "PinnedTab",
    "TabPage",
    "TreeView",
    "NavigationView",
    "MenuBar",
    "CommandBar",
    "BreadcrumbBar",
    "ItemsView",
    "RadioButtons",
    "SelectorBar",
    "InfoBar",
    "Expander",
    "BorderBox",
    "Viewbox",
    "RelativePanel",
    "TwoPaneView",
    "RefreshContainer",
    "Canvas",
    "Rect",
    "Ellipse",
    "Line",
    "Path",
    "Polygon",
    "Polyline",
    "Canvas2D",
    "Viewport3D",
    "TrayIcon",
]
