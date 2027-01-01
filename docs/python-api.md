# Python API 签名参考

> 本文档由源码 AST 自动提取，覆盖 `uniiewinui3` 的全部公开导出项。
> 签名与当前源码一致；语义说明摘自各类型的 docstring。
> 权威协议定义见 [protocol.md](protocol.md)。

## 目录

- [应用与窗口](#应用与窗口)
- [QSS 样式表](#qss-样式表)
- [布局容器](#布局容器)
- [基础控件](#基础控件)
- [表单与输入扩展](#表单与输入扩展)
- [数据与导航扩展](#数据与导航扩展)
- [信息与容器扩展](#信息与容器扩展)
- [变量与事件](#变量与事件)
- [模块级函数](#模块级函数)
- [异常](#异常)
- [模块级辅助函数（非 `__all__` 导出）](#模块级辅助函数非-__all__-导出)

---

## 应用与窗口

### `App`

宿主进程与应用生命周期。

定义位置：`python/uniiewinui3/app.py`

**构造**

```python
def App(self, host: str | Path | None = None, *, popup: bool = False, timeout: float = DEFAULT_TIMEOUT, on_error: Callable[[UiError], None] | None = None, on_warning: Callable[[str, str | None], None] | None = None):
```

**方法**

```python
def default(cls) -> App:
def start(self) -> None:
def mainloop(self) -> None:
def after(self, ms: int, callback: Callable[[], None]) -> str:
def after_cancel(self, token: str) -> None:
def micro(self, node_id: str, program: list[dict[str, Any]], *, notify: bool = False) -> str:
def quit(self) -> None:
def dialog(self, title: str, body: str, kind: str = 'info', session: str = 'main') -> None:
def messagebox(self, title: str, text: str, buttons: str = 'ok', icon: str = 'info', *, timeout: float | None = 300.0, session: str = 'main') -> str:
def font_dialog(self, *, family: str | None = None, size: float | None = None, bold: bool | None = None, italic: bool | None = None, timeout: float | None = 300.0, session: str = 'main') -> dict[str, Any] | None:
def input_dialog(self, title: str, text: str = '', *, buttons: str = 'okcancel', timeout: float | None = 300.0, session: str = 'main') -> str | None:
def clip_set(self, text: str, *, timeout: float | None = 5.0, session: str = 'main') -> None:
def clip_get(self, *, timeout: float | None = 5.0, session: str = 'main') -> str:
def query(self, node_id: str, key: str, *, timeout: float = 2.0, args: dict[str, Any] | None = None) -> Any:
def file_dialog(self, mode: str, *, title: str | None = None, initial_dir: str | None = None, filter: str | None = None, default_name: str | None = None, timeout: float | None = 300.0, session: str = 'main') -> list[str]:
```

方法说明：

- `default`：返回当前默认 App，没有就创建一个。供 ``Window()`` 无参调用时使用。
- `mainloop`：启动宿主、渲染窗口、进入事件循环。阻塞直到窗口关闭。
- `after`：在 ms 毫秒后执行一次，返回可用于 :meth:`after_cancel` 的 token。
- `after_cancel`：取消一个还没触发的 ``after``。已触发或不存在时静默忽略。
- `micro`：把一段受限指令交给宿主在 UI 线程内执行，返回请求 id。
- `quit`：请求关闭窗口并退出事件循环。
- `dialog`：弹出模态对话框。
- `messagebox`：自绘消息框，返回按下的按钮值。
- `font_dialog`：系统字体对话框，返回 `{"family","size","bold","italic"}`，取消返回 `None`。
- `input_dialog`：自绘输入对话框（消息框骨架 + 输入框），返回输入文本，取消返回 `None`。
- `clip_set` / `clip_get`：写 / 读系统剪贴板文本。
- `query`：同步读取宿主机上的一个运行时值。
- `file_dialog`：弹出文件选择对话框，同步返回选中的路径列表。

### `Window`

顶层窗口。

定义位置：`python/uniiewinui3/window.py`

**构造**

```python
def Window(self, app: App | None = None, *, title: str = 'UniieWinUI3', width: int = 800, height: int = 600, scroll: bool = True, layout: str = 'column', session: str | None = None, parent: 'Window | None' = None, layer: str = 'highest', **kwargs: Any):
```

**方法**

```python
def configure(self, **kwargs: Any) -> None:
def mainloop(self) -> None:
def hide(self) -> None:
def show(self) -> None:
def focus(self) -> None:
def close(self) -> None:
def render(self) -> None:
def quit(self) -> None:
def destroy(self) -> None:
def after(self, ms: int, callback: Callable[[], None]) -> None:
def on_close(self, callback: Callable[..., None]) -> None:
def on_close_request(self, callback: Callable[..., None] | None) -> None:
def on_maximize_request(self, callback: Callable[..., None] | None) -> None:
def on_return_request(self, callback: Callable[..., None] | None) -> None:
def on_more_request(self, callback: Callable[..., None] | None) -> None:
def set_more_menu(self, items: list[Any] | None) -> None:
def on_more_menu_click(self, callback: Callable[..., None]) -> None:
def on_text_input(self, callback: Callable[..., None] | None) -> None:
def on_text_changed(self, callback: Callable[..., None] | None) -> None:
def on_resize(self, callback: Callable[..., None]) -> None:
def on_activate(self, callback: Callable[..., None]) -> None:
def on_state_changed(self, callback: Callable[..., None]) -> None:
def minimize(self) -> None:
def maximize(self) -> None:
def restore(self) -> None:
def activate(self) -> None:
def start_move(self) -> None:
def protocol(self, _name: str, callback: Callable[..., None]) -> None:
```

方法说明：

- `mainloop`：起宿主、渲染、进入事件循环。
- `hide`：隐藏窗口但保持会话，之后可用 :meth:`show` 恢复。
- `show`：显示并激活一扇之前隐藏的窗口。
- `focus`：把窗口激活到前台。
- `close`：关闭这扇窗口；若是 main 窗口则退出整个应用。
- `render`：把这扇窗口的控件树发给宿主。多窗口时每扇窗都要调一次。
- `on_close`：窗口即将关闭时回调。首版不支持取消关闭。
- `on_close_request`：接管标题栏上的关闭按钮。
- `on_maximize_request`：接管标题栏上的最大化 / 还原按钮。
- `on_return_request`：接管标题栏应用图标左边的返回按钮。
- `on_more_request`：接管标题栏输入框右边、操作按钮左边的「...」按钮。
- `set_more_menu`：设置「...」悬浮菜单，条目支持嵌套 `children`。
- `on_more_menu_click`：菜单项点击回调，``e.data`` 含 `path` / `key` / `label` / `value`。
- `on_text_input`：标题栏输入框里按下回车时回调，``e.data["text"]`` 是当前文本。
- `on_text_changed`：标题栏输入框的内容每次变化都回调，``e.data["text"]`` 是新文本。
- `on_resize`：窗口尺寸变化时回调，``e.data`` 里是 ``width`` / ``height``（逻辑像素）。
- `on_activate`：窗口获得/失去焦点时回调，``e.data["active"]`` 是布尔值。
- `on_state_changed`：最大化 / 最小化 / 还原时回调，``e.data["state"]`` 是窗口状态。
- `activate`：把窗口提到前台并激活。
- `start_move`：让窗口跟随鼠标移动，直到松开左键。
- `protocol`：tkinter 兼容：``protocol("WM_DELETE_WINDOW", fn)``。

**属性**

- `state`：``normal`` / ``maximized`` / ``minimized``。
- `is_maximized`：见源码
- `is_minimized`：见源码
- `is_active`：见源码
- `window_bounds`：``{"x", "y", "width", "height"}``，窗口在屏幕上的真实位置与尺寸。

### `TrayIcon`

系统托盘图标。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def TrayIcon(self, icon_id: str = 'main', *, icon: str | None = None, tooltip: str | None = None, app: Any | None = None):
```

**方法**

```python
def update(self, *, icon: str | None = None, tooltip: str | None = None) -> None:
def destroy(self) -> None:
def on_click(self, handler: Any) -> None:
def on_double_click(self, handler: Any) -> None:
def on_right_click(self, handler: Any) -> None:
def on_middle_click(self, handler: Any) -> None:
```

## QSS 样式表

`ui.set_stylesheet(text)` 只把**原始 QSS 文本**通过 `setStylesheet` 报文交给宿主。
Python 端不再解析样式，也不再把样式属性混进控件 kwargs；选择器、层叠、伪状态、
颜色/尺寸/渐变解析全部在 C# 端 `Rendering/StyleSheet.cs` 完成。

```python
import uniiewinui3 as ui

ui.set_stylesheet('''
    Button {
        background: #2D7D9A;
        color: white;
        border: 1px solid #1F5F78;
        border-radius: 6px;
        padding: 6px 12px;
        font: 14px "Segoe UI";
    }
    Button:hover { background: linear-gradient(180deg, #3AA0C4, #1F5F78); }
    #cancelBtn { background: #8B1E1E; }
    Grid > Label.hint:first-child { color: rgba(128, 128, 128, 160); }
''')
```

支持的选择器：类型、`#id`、`.class`、`[attr=...]`、后代 `A B`、直接子级 `A > B`、
`:not(...)`、`:enabled` / `:disabled` / `:hover` / `:pressed` / `:focus` /
`:checked` / `:unchecked` / `:indeterminate` / `:selected` / `:read-only` /
`:first-child` / `:last-child` / `:only-child` / `:nth-child(...)` /
`:nth-last-child(...)`，以及 `Qt` 风格类型别名（如 `QPushButton` → `Button`）。

支持的层叠语义：ID / class / 属性 / 伪类 / 类型分别计权，`!important` 优先，
同优先级后写覆盖前写；随后按 QSS 习惯继承 `color`、`font-*` 与 `text-align`；
最后 Python 显式传入的控件属性覆盖所有样式值。

支持的值：十六进制/命名/`rgb()`/`rgba()`/`hsl()`/`hsla()` 颜色，`px` 长度，
1/2/3/4 值 `padding` / `margin`，`border` 简写，`font` 简写，线性/径向渐变与
`qlineargradient`。`qproperty-*` / `py-*` 会映射到同名 camelCase 协议属性。

样式表热更新会清掉旧规则留下的属性：`StyleEngine` 保存上次生效的样式键，
宿主通过依赖属性 `ClearValue` 回退到控件默认值，不猜默认色。
Qt 专有且 UniieWinUI3 没有渲染语义的内部属性会给出告警，不会假装已实现。

---

## 布局容器

### `Column`

垂直堆叠容器。

定义位置：`python/uniiewinui3/layout.py`

**构造**

```python
def Column(self, master: Any, spacing: int = 0, **kwargs: Any):
```

### `Row`

水平堆叠容器。

定义位置：`python/uniiewinui3/layout.py`

**构造**

```python
def Row(self, master: Any, spacing: int = 0, **kwargs: Any):
```

### `Grid`

二维网格容器。

定义位置：`python/uniiewinui3/layout.py`

**构造**

```python
def Grid(self, master: Any, rows: list[Any] | None = None, columns: list[Any] | None = None, **kwargs: Any):
```

### `Frame`

tkinter 兼容别名。默认垂直堆叠，想要横向请用 ``Row``。

定义位置：`python/uniiewinui3/layout.py`

### `Scroll`

可滚动容器（纵向）。

定义位置：`python/uniiewinui3/layout.py`

**构造**

```python
def Scroll(self, master: Any, spacing: int = 0, **kwargs: Any):
```

**方法**

```python
def set_scroll_bars(self, vertical: str = 'auto', horizontal: str = 'disabled') -> None:
```

方法说明：

- `set_scroll_bars`：控制滚动条显隐：``auto`` / ``visible`` / ``hidden`` / ``disabled``。

**属性**

- `vertical_offset`：当前滚动位置（逻辑像素）。
- `viewport_height`：见源码
- `extent_height`：见源码

### `VMPlace`

虚拟绝对定位容器，对应 tkinter 的 `place()` 布局。子控件用 `.place()` 定位，
坐标与尺寸全部由宿主 C# 端 `VmPlacePanel` 按容器实际尺寸计算，窗口缩放时自动
重新布局——Python 端只下发属性，不参与坐标计算。

可嵌套：`VMPlace` 本身也是控件，放进另一个 `VMPlace` 时同样用 `.place()` 定位。
最外层（父为窗口根）不能对自己用 `place()`，用 `pack()` 或尺寸属性决定位置。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def VMPlace(self, master: Any, **kwargs: Any):
```

**子控件的 place()**

```python
def place(self, x: float = 0, y: float = 0, *,
          relx: float = 0, rely: float = 0,
          width: float | None = None, height: float | None = None,
          relwidth: float | None = None, relheight: float | None = None,
          anchor: str = 'nw') -> Widget:
```

- `x` / `y`：绝对像素偏移；`relx` / `rely`：相对容器宽高的比例（0..1），与 x/y 相加。
- `width` / `height`：显式尺寸；`relwidth` / `relheight`：相对容器宽高的比例，优先于显式尺寸。
- `anchor`：`x`/`y` 指向控件的哪个点，取 `nw`/`n`/`ne`/`w`/`center`/`e`/`sw`/`s`/`se`，默认 `nw`。
- 父容器必须是 `VMPlace`，否则抛 `TypeError`。返回自身，支持链式调用。

## 控件模板

模板由 Python 声明、宿主 C# 拆解展开。Python 只负责登记模板结构并为每次实例化
分配真实节点 id；建节点、套属性、组装父子、挂事件全在宿主走 render/insert 同一套
管线。定义位置：`python/uniiewinui3/templates.py`。

### `TNode`

模板里的一个节点声明。`widget` 可传控件类（取 `_type`）或类型名字符串；
`id` 是模板内局部 id，实例化时映射到真实节点 id。

```python
TNode(id: str, widget: Any, *props: dict, children: list[str] | None = None, **kwargs)
```

### `Template`

```python
def Template(name: str, *nodes: TNode, root: str | None = None, session: str = 'main')
def instantiate(self, master: Any, *, props: dict[str, dict] | None = None, timeout: float = 5.0) -> TemplateInstance
```

- `name`：模板名，同名重复定义以最后一次为准。
- `root`：根节点局部 id；不传时自动推断（唯一「不作为别人 child」的节点），不唯一则必须显式指定。
- `instantiate` 把模板挂到 `master` 下；`props` 按局部 id 覆盖/补充属性。
- `instantiate` 可在 `mainloop` 之前调用（和其他控件一样声明式写法）：请求会先排队，render 完成后按声明顺序展开。同一父容器下多个实例自动依次排布。
- 模板定义在 `mainloop` 启动前统一下发；宿主已渲染后新建的模板会立即下发。

### `TemplateInstance`

```python
@property
def root(self) -> Widget
def node(self, local_id: str) -> Widget
def configure(self, local_id: str, **kwargs) -> None
```

- `root`：实例根节点的代理 Widget。
- `node(local_id)`：按局部 id 取子控件代理，可照常 `configure()` / `bind()` / `query()`。
- `configure(local_id, **kwargs)`：便捷写法，等价于 `node(local_id).configure(**kwargs)`。

示例见 `examples/23_template.py`。协议见 `docs/protocol.md` 的 `templateDefine` / `templateInstance`。

## 基础控件

### `Widget`

所有控件的基类。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Widget(self, master: Any, **kwargs: Any):
```

**方法**

```python
def configure(self, **kwargs: Any) -> None:
def bind(self, event: str, handler: Callable[..., Any]) -> str:
def on_key_down(self, handler: Callable[..., Any]) -> str:
def on_key_up(self, handler: Callable[..., Any]) -> str:
def on_loaded(self, handler: Callable[..., Any]) -> str:
def on_unloaded(self, handler: Callable[..., Any]) -> str:
def on_size_changed(self, handler: Callable[..., Any]) -> str:
def on_got_focus(self, handler: Callable[..., Any]) -> str:
def on_lost_focus(self, handler: Callable[..., Any]) -> str:
def on_drop(self, handler: Callable[..., Any]) -> str:
def enable_drop(self, enabled: bool = True) -> None:
def set_name(self, name: str) -> None:
def unbind(self, event: str) -> None:
def pack(self, padx: int = 0, pady: int = 0, fill: str | None = None, **_: Any) -> 'Widget':
def grid(self, row: int = 0, column: int = 0, rowspan: int = 1, colspan: int = 1, sticky: str = '', padx: int = 0, pady: int = 0, **_: Any) -> 'Widget':
def place(self, **_: Any) -> 'Widget':
def focus(self) -> None:
def query(self, key: str, *, timeout: float = 2.0, args: dict[str, Any] | None = None) -> Any:
def scroll_to(self, index: int = 0) -> None:
def set_tooltip(self, text: str | None) -> None:
def micro(self, program: list[dict[str, Any]], *, notify: bool = False) -> str:
def animate_width(self, target: float, *, steps: int = ANIM_STEPS, interval: int = ANIM_INTERVAL) -> str:
def set_menu(self, items: list[Any] | None) -> None:
def on_menu(self, handler: Callable[..., Any]) -> str:
def destroy(self) -> None:
```

方法说明：

- `configure`：批量设置属性，合并成一条 patch 发出。
- `bind`：绑定事件，返回 handler id。
- `on_key_down`：按键按下；``e.data`` 含 ``key`` / ``keyCode`` / ``ctrl`` / ``shift`` / ``alt``。
- `on_loaded`：控件进入可视树、完成首次布局；``e.data`` 含真实宽高。
- `on_size_changed`：控件自身尺寸变化；``e.data`` 含 ``width`` / ``height``。
- `on_drop`：拖放落下；配合 ``enable_drop()`` 使用。
- `set_name`：给 WinUI 元素设 ``Name``（UI 自动化 / 调试用，不影响协议 id）。
- `pack`：tkinter 风格的 pack。
- `grid`：把自身放进父 Grid 的指定格。父容器必须是 Grid。
- `query`：向宿主读一个运行时值，见 ``App.query``。
- `set_tooltip`：设置鼠标悬停提示，``None`` 清除。
- `micro`：把一小段受限指令交给宿主在 UI 线程内执行，返回请求 id。
- `animate_width`：把宽度按 ``steps`` 步指数缓出动画到 ``target``。
- `set_menu`：设置右键菜单。
- `on_menu`：右键菜单项被点击。``e.data["value"]`` 是该项的 value。

**属性**

- `actual_width`：布局完成后的真实宽度（逻辑像素），不是 ``width`` 的设定值。
- `actual_height`：布局完成后的真实高度（逻辑像素）。
- `actual_size`：``(actual_width, actual_height)``。
- `is_loaded`：见源码
- `is_visible`：见源码
- `is_enabled`：见源码
- `is_focused`：见源码
- `control_type`：宿主实际创建的 WinUI 类名，排查「我写的类型到底变成了啥」时有用。
- `dpi_scale`：见源码
- `id`：见源码
- `children`：子控件快照。

### `Label`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Label(self, master: Any, text: str = '', **kwargs: Any):
```

**方法**

```python
def set_text(self, text: str) -> None:
```

### `Button`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Button(self, master: Any, text: str = '', icon: str | None = None, **kwargs: Any):
```

**方法**

```python
def set_icon(self, glyph: str | None) -> None:
```

方法说明：

- `set_icon`：换图标。``glyph`` 是 Segoe Fluent Icons 的码点，传 ``None`` 去掉图标。

### `HyperlinkButton`

超链接按钮。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def HyperlinkButton(self, master: Any, text: str = '', url: str | None = None, icon: str | None = None, **kwargs: Any):
```

**方法**

```python
def url(self, value: str | None) -> None:
```

**属性**

- `url`：见源码

### `ToggleButton`

双态按钮：按下去保持按下，再按一次弹回。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def ToggleButton(self, master: Any, text: str = '', checked: bool = False, icon: str | None = None, **kwargs: Any):
```

**方法**

```python
def value(self, checked: bool) -> None:
def toggle(self) -> None:
```

**属性**

- `value`：见源码

### `SplitButton`

两段式按钮：左边执行默认动作，右边箭头弹出相关动作。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def SplitButton(self, master: Any, text: str = '', items: list[Any] | None = None, icon: str | None = None, **kwargs: Any):
```

**方法**

```python
def set_items(self, items: list[Any] | None) -> None:
```

方法说明：

- `set_items`：设置右拉菜单。传 ``None`` 或空列表则去掉箭头。

### `RepeatButton`

按住会连续触发的按钮，常见于数值增减。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def RepeatButton(self, master: Any, text: str = '', icon: str | None = None, repeat_delay: int | None = None, repeat_interval: int | None = None, **kwargs: Any):
```

### `Entry`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Entry(self, master: Any, text: str = '', **kwargs: Any):
```

**方法**

```python
def value(self, text: str) -> None:
def get(self) -> str:
def set(self, text: str) -> None:
def select_all(self) -> None:
def select_range(self, start: int, length: int = 0) -> None:
def clear(self) -> None:
def copy(self) -> None:
def cut(self) -> None:
def paste(self) -> None:
def set_spellcheck(self, enabled: bool = True) -> None:
```

方法说明：

- `select_range`：选中 ``[start, start+length)`` 区间的字符。
- `copy`：把选区复制到剪贴板。
- `set_spellcheck`：开关拼写检查红线；同时可用 ``accepts_return`` 控制多行回车。

**属性**

- `value`：见源码
- `selection`：``(起始位置, 选中长度)``，向宿主实时读取。
- `selected_text`：见源码

### `Checkbox`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Checkbox(self, master: Any, text: str = '', **kwargs: Any):
```

**方法**

```python
def value(self, checked: bool) -> None:
def get(self) -> bool:
def toggle(self) -> None:
```

**属性**

- `value`：见源码

### `Radio`

单选框。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Radio(self, master: Any, text: str = '', group: str | None = None, checked: bool = False, **kwargs: Any):
```

**方法**

```python
def value(self, checked: bool) -> None:
```

**属性**

- `value`：见源码

### `Switch`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Switch(self, master: Any, header: str = '', **kwargs: Any):
```

**方法**

```python
def value(self, on: bool) -> None:
```

**属性**

- `value`：见源码

### `Slider`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Slider(self, master: Any, minimum: float = 0, maximum: float = 100, value: float = 0, **kwargs: Any):
```

**方法**

```python
def value(self, v: float) -> None:
```

**属性**

- `value`：见源码

### `ScrollBar`

独立滚动条，可单独放进任意布局；`change` 事件负载包含 `value`，支持变量绑定。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def ScrollBar(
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
```

**属性**

- `value`：当前值，可读写
- `minimum` / `maximum`：范围，可读写
- `orientation`：`"vertical"` 或 `"horizontal"`
- `small_change` / `large_change`：箭头和翻页步长
- `viewport_size`：视口大小，决定滑块长度

### `ProgressBar`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def ProgressBar(self, master: Any, value: float = 0, indeterminate: bool = False, **kwargs: Any):
```

**方法**

```python
def value(self, v: float) -> None:
def indeterminate(self, value: bool) -> None:
```

**属性**

- `value`：见源码
- `indeterminate`：不确定态：不显示具体进度，光条来回跑。用于无法预估耗时的任务。

### `ProgressRing`

不确定态加载圈。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def ProgressRing(self, master: Any, size: int = 40, active: bool = True, **kwargs: Any):
```

**方法**

```python
def active(self, value: bool) -> None:
```

**属性**

- `active`：True 时旋转，False 时停下并隐藏。

### `ComboBox`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def ComboBox(self, master: Any, items: list[str] | None = None, **kwargs: Any):
```

**方法**

```python
def selected_index(self, index: int) -> None:
```

**属性**

- `selected_index`：见源码
- `value`：见源码

### `ListBox`

列表。既当普通列表用，也可以当会自动收缩的侧边导航。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def ListBox(self, master: Any, items: list[str | dict[str, Any]] | None = None, *, auto_collapse: bool = False, collapsed_width: int = 44, hover_expand: bool = True, pin_on_select: bool = True, expanded: bool | None = None, **kwargs: Any):
```

**方法**

```python
def selected_index(self, index: int) -> None:
def set_open(self, opened: bool) -> None:
def release(self) -> None:
def toggle(self) -> None:
```

方法说明：

- `release`：取消钉住并收起。点内容区时调它。

**属性**

- `selected_index`：见源码
- `is_open`：最近一次宿主回报的展开状态（本地缓存）。
- `is_pinned`：是否因为选中某一项而保持展开。

### `Image`

图片。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Image(self, master: Any, src: str = '', **kwargs: Any):
```

**方法**

```python
def on_error(self, handler: Callable[..., Any]) -> str:
def set_decode_size(self, width: int | None = None, height: int | None = None) -> None:
```

方法说明：

- `on_error`：加载失败回调，错误信息在 ``e.data["error"]``。
- `set_decode_size`：按目标像素解码大图，避免把 4000px 的原图整个塞进内存。

### `Media`

媒体播放器（视频 / 音频）。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Media(self, master: Any, src: str = '', auto_play: bool = False, show_controls: bool = True, **kwargs: Any):
```

**方法**

```python
def volume(self, value: float) -> None:
def position(self, seconds: float) -> None:
def seek(self, seconds: float) -> None:
def is_full_window(self, value: bool) -> None:
def loop(self, value: bool) -> None:
def muted(self, value: bool) -> None:
def playback_rate(self, rate: float) -> None:
def play(self) -> None:
def pause(self) -> None:
def stop(self) -> None:
```

方法说明：

- `seek`：跳转到指定秒数。
- `stop`：停止并回到开头。宿主侧是「暂停 + 位置归零」。

**属性**

- `volume`：见源码
- `position`：当前播放位置（秒）。赋值即跳转。
- `current_position`：见源码
- `duration`：媒体总时长（秒），未打开时返回 0。
- `is_playing`：见源码
- `is_muted_now`：见源码
- `is_full_window`：见源码
- `loop`：见源码
- `muted`：见源码
- `playback_rate`：见源码

### `WebView2`

WebView2 网页渲染控件。

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def WebView2(self, master: Any, source: str = '', **kwargs: Any):
```

**方法**

```python
def source(self, url: str) -> None:
def on_navigate(self, handler: Callable[..., Any]) -> str:
def navigate(self, url: str) -> None:
def navigate_to_string(self, html: str) -> None:
def reload(self) -> None:
def go_back(self) -> None:
def go_forward(self) -> None:
def execute_script(self, script: str, request_id: str | None = None) -> str:
def on_script_result(self, handler: Callable[..., Any]) -> str:
def post_message(self, message: Any) -> None:
def on_message(self, handler: Callable[..., Any]) -> str:
def on_content_loading(self, handler: Callable[..., Any]) -> str:
def on_dom_content_loaded(self, handler: Callable[..., Any]) -> str:
def on_process_failed(self, handler: Callable[..., Any]) -> str:
def on_new_window_request(self, handler: Callable[..., Any]) -> str:
def respond_new_window(self, request_id: str, allow: bool, url: str | None = None) -> None:
def on_permission_request(self, handler: Callable[..., Any]) -> str:
def respond_permission(self, request_id: str, allow: bool) -> None:
def on_certificate_error(self, handler: Callable[..., Any]) -> str:
def respond_certificate_error(self, request_id: str, allow: bool) -> None:
def on_web_resource_request(self, handler: Callable[..., Any]) -> str:
def respond_resource(self, request_id: str, action: str = 'continue', status: int | None = None, content_type: str | None = None, body: str | None = None) -> None:
def on_download_starting(self, handler: Callable[..., Any]) -> str:
def respond_download(self, download_id: str, allow: bool = True, file_path: str | None = None) -> None:
def download_action(self, download_id: str, action: str) -> None:
def cancel_download(self, download_id: str) -> None:
def pause_download(self, download_id: str) -> None:
def resume_download(self, download_id: str) -> None:
def on_download_progress(self, handler: Callable[..., Any]) -> str:
def on_download_state_changed(self, handler: Callable[..., Any]) -> str:
def open_devtools(self) -> None:
def muted(self, value: bool) -> None:
def user_agent(self, value: str) -> None:
def script_enabled(self, value: bool) -> None:
def context_menus_enabled(self, value: bool) -> None:
def web_message_enabled(self, value: bool) -> None:
def zoom_control_enabled(self, value: bool) -> None:
```

方法说明：

- `on_navigate`：导航完成时回调；``Event.data`` 含 ``url`` / ``isSuccess`` / ``httpStatusCode``。
- `navigate`：导航到绝对 URL，等价于 ``web.source = url``。
- `navigate_to_string`：直接渲染一段 HTML 字符串，不需要文件或本地服务器。
- `reload`：重新加载当前页。
- `go_back`：后退。没有历史记录时宿主侧静默跳过。
- `go_forward`：前进。没有可前进的历史时宿主侧静默跳过。
- `execute_script`：在页面里执行一段 JavaScript，返回请求 id。
- `post_message`：宿主 → 页面：字符串走 PostWebMessageAsString，其它值按 JSON 发。
- `on_message`：页面 → 宿主：页面里调用 ``window.chrome.webview.postMessage(...)``。
- `on_process_failed`：渲染进程崩溃；``e.data`` 含 kind / reason / exitCode。
- `on_new_window_request`：页面调用 ``window.open`` 时触发；用 :meth:`respond_new_window` 回执。
- `respond_new_window`：允许 = 在**当前视图**导航过去（可另给 url）；拒绝 = 丢弃这次开窗。
- `on_permission_request`：页面请求摄像头/麦克风/定位等权限时触发。
- `respond_permission`：允许或拒绝一项权限请求。
- `on_certificate_error`：TLS 证书无效时触发（自签名、过期、域名不符等）。
- `respond_certificate_error`：放行或拒绝一次证书错误；``allow=True`` 仅影响该请求的主机与证书。
- `on_web_resource_request`：拦截页面的网络请求（广告过滤、改响应等）。
- `respond_resource`：回执一个被拦截的请求。
- `on_download_starting`：下载开始前触发；用 :meth:`respond_download` 决定是否下载 / 改保存路径。
- `respond_download`：回执：allow=False 取消；file_path 覆盖默认保存路径；8 秒超时按默认允许。
- `download_action`：控制下载：``cancel`` / ``pause`` / ``resume``。
- `on_download_progress`：``e.data`` 含 bytesReceived / totalBytes / state；宿主侧 100ms 节流。
- `on_download_state_changed`：``e.data`` 含 state / interruptReason / filePath。

**属性**

- `source`：见源码
- `current_url`：浏览器当前的真实地址（含页面内跳转与重定向），由宿主导航事件回报。
- `browser_url`：立刻向宿主读一次浏览器地址，不等导航事件。冷启动 Core 未就绪时可能是空串。
- `can_go_back`：见源码
- `can_go_forward`：见源码
- `web_title`：见源码
- `muted`：见源码
- `user_agent`：见源码
- `script_enabled`：见源码
- `context_menus_enabled`：见源码
- `web_message_enabled`：见源码
- `zoom_control_enabled`：是否允许用户 Ctrl+滚轮缩放（WinUI 3 不暴露程序化 zoomFactor）。

### `Separator`

定义位置：`python/uniiewinui3/widgets.py`

**构造**

```python
def Separator(self, master: Any, **kwargs: Any):
```

## 表单与输入扩展

### `NumberBox`

带上下微调按钮的数字输入框。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def NumberBox(self, master: Any, value: float = 0, *, min: float = -float('inf'), max: float = float('inf'), step_frequency: float = 1, **kwargs: Any):
```

### `PasswordBox`

密码输入框（比 ``Entry(password=True)`` 更直白的类型名）。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def PasswordBox(self, master: Any, text: str = '', **kwargs: Any):
```

### `Icon`

图标节点（Segoe Fluent Icons 码点）。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Icon(self, master: Any, glyph: str = '', **kwargs: Any):
```

### `RichTextBlock`

只读富文本块。除 `text=` 纯文本外，接受 `rich_text=[...]` 分段混排：每段可带
`text` / `bold` / `italic` / `underline` / `size` / `color` / `url`（超链接）/ `image`（内联图片，
可配 `width` / `height`）/ `break`（另起一段）。文字里的 `\n` 也分段。详见
[协议 3.3 富文本](protocol.md#富文本richText)。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def RichTextBlock(self, master: Any, text: str = '', **kwargs: Any):
```

### `RichEditBox`

多行可编辑富文本框。同样接受 `rich_text=[...]`（字段同上）：文字格式、多段落、超链接样式
与内联图片都支持；可编辑区里的超链接显示为蓝色下划线文字，不导航。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def RichEditBox(self, master: Any, text: str = '', **kwargs: Any):
```

### `AutoSuggestBox`

带建议列表的搜索框。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def AutoSuggestBox(self, master: Any, text: str = '', *, items: Iterable[str] | None = None, **kwargs: Any):
```

### `DatePicker`

日期选择。``date`` 用 ``YYYY-MM-DD`` 字符串。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def DatePicker(self, master: Any, date: str = '', **kwargs: Any):
```

### `TimePicker`

时间选择。``time`` 用 ``HH:MM`` 字符串。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def TimePicker(self, master: Any, time: str = '12:00', **kwargs: Any):
```

### `CalendarDatePicker`

下拉日历式的日期选择。

定义位置：`python/uniiewinui3/extended.py`

### `CalendarView`

整月日历。``selection_mode`` 可取 ``single`` / ``multiple`` / ``none``。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def CalendarView(self, master: Any, date: str = '', **kwargs: Any):
```

### `RatingControl`

星级评分，``value`` 默认 0，``max_rating`` 默认 5。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def RatingControl(self, master: Any, value: float = 0, **kwargs: Any):
```

### `ColorPicker`

颜色选择器。``color`` 用 ``#AARRGGBB`` 或 ``#RRGGBB``。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def ColorPicker(self, master: Any, color: str = '#FFFFFFFF', **kwargs: Any):
```

### `DropDownButton`

点击弹出菜单的按钮；菜单项用 ``set_menu()`` 设置，点击回 ``menu`` 事件。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def DropDownButton(self, master: Any, text: str = '选择', **kwargs: Any):
```

### `ToggleSplitButton`

带开关状态的分段按钮。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def ToggleSplitButton(self, master: Any, text: str = '选项', checked: bool = False, **kwargs: Any):
```

**方法**

```python
def value(self, checked: bool) -> None:
```

**属性**

- `value`：见源码

### `PersonPicture`

头像。``display_name`` 显示姓名，``initials`` 直接指定首字母。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def PersonPicture(self, master: Any, display_name: str = '', **kwargs: Any):
```

## 数据与导航扩展

### `DataGrid`

自绘表格控件（不依赖第三方 NuGet）。每个单元格是一个网格单元，带横竖网格线、
圆角外框；列头可点击排序、拖拽调宽、漏斗过滤。

定义位置：`python/uniiewinui3/extended.py`
示例：`examples/20_datagrid.py`

**构造**

```python
def DataGrid(self, master: Any, columns: Iterable[Any] | None = None,
             rows: Iterable[Any] | None = None, **kwargs: Any):
```

- `columns`：列定义列表。字符串表示「表头与键同名」；字典可指定
  `{"header": "姓名", "key": "name", "width": 120}`。
- `rows`：行数据，每行为 `{键: 值}` 字典，键名对应列的 `key`，值显示为文本。
- 运行期可用 `set_rows` 替换全部行。

```python
grid = ui.DataGrid(
    win,
    columns=["姓名", {"header": "城市", "key": "city", "width": 140}],
    rows=[{"姓名": "张三", "city": "北京"}],
    height=240,
)
```

**选中单元格**

- 单击：只选中当前格，替换之前的选中。
- Shift+单击：追加或移除当前格（toggle）。
- 按住鼠标从 A 拖到 B：选中 A 到 B 的矩形区域（行 min~max、列 min~max）。
- 选中区共边隐藏、外角圆角；L 形等内凹处用圆弧补角，使连通选区看起来是一整块。

**可编辑模式**

构造或运行期传 `editable=True`（或 `grid.editable = True`）开启：

- 双击单元格：清空选中并在原格内放一个透明编辑框，文本为原值，自动全选。
- 按 Enter 或点别处（失焦）：提交，编辑框变回文本，行数据更新。
- 按 Esc：取消，恢复原文。
- 提交后触发 `cellEdit` 事件，`e.data` 含 `row`（源行号）、`col`、`key`、
  `value`（新值）、`oldValue`；绑定时会先同步 Python 侧 `_rows` 缓存。

```python
grid = ui.DataGrid(win, columns=["姓名", "城市"], rows=rows, editable=True)
grid.on_cell_edit(lambda e: print("改了", e.data["row"], e.data["key"], e.data["value"]))
```

**属性**

- `editable`：`bool`，可编辑模式开关（默认关闭）。
- `selected_cells`：`list[tuple[int, int]]`，当前选中单元格的 `(行号, 列号)`，
  向宿主读实时状态。
- `selected_items`：`list[Any]`，选中单元格所在行的数据（去重、按行号排序）。
- 其余通用控件属性见 `Widget`。

**方法**

```python
def set_rows(self, rows: Iterable[Any]) -> None:          # 替换全部行
def set_selected_cells(self, cells: Iterable[tuple[int, int]]) -> None:  # 设置选中格
def select_all(self) -> None:                              # 全选
def clear_selection(self) -> None:                         # 清空选中
```

```python
cells = grid.selected_cells       # [(0, 0), (0, 1)]
items = grid.selected_items       # 对应行的数据字典
grid.set_selected_cells([(0, 0), (1, 2)])
grid.select_all()
grid.clear_selection()
```

### `GridView`

网格列表。``selection_mode`` 支持 ``single`` / ``multiple`` / ``extended``。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def GridView(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `FlipView`

一次显示一项、可左右翻页的列表。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def FlipView(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `Pivot`

顶部标签切换。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Pivot(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `TabView`

标签页容器。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def TabView(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

**方法**

```python
def add_page(self, text: str, **kwargs: Any) -> 'TabPage':
def add_pinned(self, text: str, **kwargs: Any) -> 'PinnedTab':
```

方法说明：

- `add_page`：追加一个可移动、可关闭的标签页，返回可放子控件的容器。
- `add_pinned`：追加一个不可移动、不可关闭的固定选项卡（同样是标签页）。

### `PinnedTab`

固定选项卡：真正的标签页，只是不能关闭、不能拖动重排。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def PinnedTab(self, master: Any, text: str = '', **kwargs: Any):
```

**方法**

```python
def select(self) -> None:
```

方法说明：

- `select`：把这个固定选项卡切到前台（和点它一下等价）。

### `TabPage`

普通标签页：可拖动重排、可关闭，并且能放子控件。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def TabPage(self, master: Any, text: str = '', **kwargs: Any):
```

**方法**

```python
def close(self) -> None:
def select(self) -> None:
```

方法说明：

- `close`：程序化关闭：等价于用户点关闭按钮。
- `select`：把这个标签页切到前台。

### `TreeView`

树。``items`` 里可以放 ``{"label": "父", "children": [...]}`` 表示层级。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def TreeView(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `NavigationView`

WinUI 原生导航侧栏（和用 ListBox 模拟的自动收缩侧栏不是一回事）。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def NavigationView(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `MenuBar`

顶部菜单栏，点击项回 ``click`` 事件，``e.data["index"]`` 是下标。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def MenuBar(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `CommandBar`

命令栏，点击回 ``click`` 事件。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def CommandBar(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `ToolBar`

内置工具栏。条目可为字符串或 `{label, key, glyph/icon, toggle, checked, disabled, separator}`；
点击发 `click`，切换项发 `change`，事件数据含 `index` / `key` / `label` / `checked`。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def ToolBar(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

**方法**

- `set_items(items)` / `add_item(item)` / `clear()`
- `items` 属性：当前工具项列表

### `BreadcrumbBar`

面包屑导航，点击回 ``itemClick`` 事件。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def BreadcrumbBar(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `ItemsView`

WinUI 1.8 的现代化集合视图（列表/网格统一控件）。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def ItemsView(self, master: Any, items: Iterable[Any] | None = None, **kwargs: Any):
```

### `RadioButtons`

成组单选按钮。

定义位置：`python/uniiewinui3/extended.py`

### `SelectorBar`

WinUI 1.8 的选择条。

定义位置：`python/uniiewinui3/extended.py`

## 信息与容器扩展

### `InfoBar`

应用内提示条。``severity`` 可取 ``info`` / ``success`` / ``warning`` / ``error``。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def InfoBar(self, master: Any, title: str = '', message: str = '', *, severity: str = 'info', **kwargs: Any):
```

**方法**

```python
def show(self) -> None:
def hide(self) -> None:
```

### `Expander`

可折叠容器，子控件放在 Content 里。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Expander(self, master: Any, header: str = '', is_expanded: bool = False, **kwargs: Any):
```

**方法**

```python
def value(self, expanded: bool) -> None:
def show(self) -> None:
def hide(self) -> None:
```

**属性**

- `value`：见源码

### `BorderBox`

带背景/边框的通用容器，可以放子控件。

定义位置：`python/uniiewinui3/extended.py`

### `Viewbox`

把子内容等比缩放填满可用空间。

定义位置：`python/uniiewinui3/extended.py`

### `Viewport3D`

D3D11 三维视口：真 GPU 管线，可切换着色模型、材质与纹理。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Viewport3D(self, master: Any, mesh: dict[str, Any] | None = None, camera: dict[str, Any] | None = None, material: dict[str, Any] | None = None, **kwargs: Any):
```

### `RelativePanel`

相对布局面板，按子控件与面板 / 兄弟节点的关系定位。附加属性写在子控件上，
引用兄弟节点时直接传 Widget 对象（或节点 id）：

- 与面板对齐（bool）：`align_left_with_panel`、`align_right_with_panel`、
  `align_top_with_panel`、`align_bottom_with_panel`、
  `align_horizontal_center_with_panel`、`align_vertical_center_with_panel`
- 相对兄弟节点（Widget 或 id）：`above`、`below`、`left_of`、`right_of`、
  `align_left_with`、`align_right_with`、`align_top_with`、`align_bottom_with`、
  `align_horizontal_center_with`、`align_vertical_center_with`

```python
panel = ui.RelativePanel(win, height=160)
a = ui.Label(panel, "左上角", align_left_with_panel=True, align_top_with_panel=True)
ui.Label(panel, "A 下方", below=a, align_left_with=a)
```

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def RelativePanel(self, master: Any, **kwargs: Any):
```

### `TwoPaneView`

双栏容器，子控件进 Pane1；``pane_priority`` 可切到 Pane2。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def TwoPaneView(self, master: Any, **kwargs: Any):
```

### `RefreshContainer`

下拉刷新容器，触发 ``refreshRequested`` 事件。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def RefreshContainer(self, master: Any, **kwargs: Any):
```

### `Canvas`

绝对定位画布：子控件用 ``left`` / ``top`` 定位，超出边界不裁切。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Canvas(self, master: Any, *, view: dict[str, Any] | None = None, **kwargs: Any):
```

### `Canvas2D`

Win2D 立即模式画布：图元数组一次下发，宿主在 GPU 上重绘。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Canvas2D(self, master: Any, shapes: list[dict[str, Any]] | None = None, **kwargs: Any):
```

**方法**

```python
def update_shapes(self, updates: list[dict[str, Any]]) -> None:
```

方法说明：

- `update_shapes`：按 ``id`` 增量更新图元，只发变化的字段。

### `Svg`

完整 SVG 控件，走宿主 Win2D `CanvasSvgDocument`（Direct2D SVG 1.1 文档模型），不是静态 `Image(.svg)`。
支持 viewBox、路径/形状、线性/径向渐变、clipPath、mask、filter、文本与 textPath。
`source` 可以是文件路径、data URI 或原始 XML；`text` 直接传 XML 文本。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Svg(
    self,
    master: Any,
    *,
    source: str | None = None,
    text: str | None = None,
    preserve_aspect_ratio: bool = True,
    **kwargs: Any,
):
```

**方法**

- `set_text(xml)`：运行期替换 SVG XML
- `set_source(source)`：运行期替换文件路径 / data URI / XML

### `Ellipse`

椭圆，尺寸由 ``width`` / ``height`` 决定。

定义位置：`python/uniiewinui3/extended.py`

### `Line`

直线：``x1, y1`` → ``x2, y2``。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Line(self, master: Any, x1: float = 0, y1: float = 0, x2: float = 0, y2: float = 0, **kwargs: Any):
```

### `Path`

路径，``d`` 用 SVG 路径语法（M / L / C / Q / A / Z …）。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Path(self, master: Any, d: str = '', **kwargs: Any):
```

### `Polygon`

闭合多边形，``points`` 用 ``[[x, y], ...]``。

定义位置：`python/uniiewinui3/extended.py`

**构造**

```python
def Polygon(self, master: Any, points: list[list[float]] | None = None, **kwargs: Any):
```

### `Polyline`

折线（不闭合），与 Polygon 同构。

定义位置：`python/uniiewinui3/extended.py`

### `Rect`

矩形。``left`` / ``top`` 定位，``radius_x`` / ``radius_y`` 圆角。

定义位置：`python/uniiewinui3/extended.py`

## 变量与事件

### `StringVar`

定义位置：`python/uniiewinui3/variables.py`

**方法**

```python
def get(self) -> str:
```

### `IntVar`

定义位置：`python/uniiewinui3/variables.py`

**方法**

```python
def get(self) -> int:
```

### `DoubleVar`

定义位置：`python/uniiewinui3/variables.py`

**方法**

```python
def get(self) -> float:
```

### `BooleanVar`

定义位置：`python/uniiewinui3/variables.py`

**方法**

```python
def get(self) -> bool:
def toggle(self) -> None:
```

### `Event`

一次控件事件。

定义位置：`python/uniiewinui3/event.py`

**属性**

- `text`：见源码
- `value`：见源码
- `checked`：见源码
- `index`：见源码

## 模块级函数

### `dialog`

弹出模态对话框。会阻塞窗口交互，适合调试与演示。

定义位置：`python/uniiewinui3/protocol.py`

```python
def dialog(title: str, body: str, kind: str = 'info', session: str = 'main') -> dict[str, Any]:
```

### `font_dialog`

打开系统字体对话框（Win32 ChooseFont）。返回 `{"family","size","bold","italic"}`；取消返回 `None`。

定义位置：`python/uniiewinui3/__init__.py`

```python
def font_dialog(*, family: str | None = None, size: float | None = None, bold: bool | None = None, italic: bool | None = None, timeout: float | None = 300.0) -> dict[str, Any] | None:
```

### `input_dialog`

自绘输入对话框，外观与消息框一致，内容区换成输入框。返回输入字符串；取消返回 `None`。

定义位置：`python/uniiewinui3/__init__.py`

```python
def input_dialog(title: str, text: str = '', *, buttons: str = 'okcancel', timeout: float | None = 300.0) -> str | None:
```

### `set_clipboard` / `get_clipboard`

系统剪贴板文本读写。`set_clipboard` 失败抛异常，`get_clipboard` 在无文本时返回空串。

定义位置：`python/uniiewinui3/__init__.py`

```python
def set_clipboard(text: str, *, timeout: float | None = 5.0) -> None:
def get_clipboard(*, timeout: float | None = 5.0) -> str:
```

### `file_dialog`

打开文件选择对话框（系统 IFileDialog，支持自定义标题）。

``mode`` 取 ``open`` / ``openMultiple`` / ``save`` / ``folder``。
宿主回一条 ``t="fileDialogResult"`` 的消息，用 ``id`` 配对。

定义位置：`python/uniiewinui3/protocol.py`

```python
def file_dialog(request_id: str, mode: str, *, title: str | None = None, initial_dir: str | None = None, filter: str | None = None, default_name: str | None = None, session: str = 'main') -> dict[str, Any]:
```

## 异常

```python
class UniieWinUIError(Exception):
class ProtocolError(UniieWinUIError):
class ProtocolVersionError(ProtocolError):
class HostStartError(UniieWinUIError):
class HostExited(UniieWinUIError):
class HostTimeout(UniieWinUIError):
class UiError(UniieWinUIError):
```

- `UniieWinUIError`：所有 uniiewinui3 异常的基类。
- `ProtocolError`：消息不符合协议。通常意味着两端版本不匹配或序列化有 bug。
- `ProtocolVersionError`：握手时发现协议版本不兼容。
- `HostStartError`：宿主进程启动失败：可执行文件缺失、握手超时、进程立刻退出等。
- `HostExited`：宿主进程在会话中途退出。
- `HostTimeout`：等待宿主响应超时。
- `UiError`：宿主报告的渲染错误，通常指向某个具体节点。

## 模块级辅助函数（非 `__all__` 导出）

> 以下名称在模块里不以 `_` 开头，但**未出现在 `uniiewinui3.__all__`**，
> 属于内部辅助或协议编解码工具，仅供二次开发参考，普通应用代码不应依赖。

### `HostProcess`

一个宿主进程实例，提供线程安全的消息收发。

定义位置：`python/uniiewinui3/transport.py`

**构造**

```python
def HostProcess(self, exe: Path | str | None = None, *, extra_args: list[str] | None = None):
```

**方法**

```python
def start(self) -> None:
def send(self, message: dict[str, Any]) -> None:
def recv(self, timeout: float | None = None) -> dict[str, Any]:
def close(self, timeout: float = 3.0) -> None:
```

方法说明：

- `recv`：取下一条消息。超时抛 HostTimeout，宿主退出抛 HostExited。
- `close`：尽力体面地关掉宿主，失败则强杀。

**属性**

- `pid`：见源码
- `alive`：见源码
- `exit_code`：宿主退出码；仍在运行时为 ``None``。
- `stderr_text`：见源码

### `Variable`

所有变量类型的基类。

定义位置：`python/uniiewinui3/variables.py`

**构造**

```python
def Variable(self, value: Any = None, *, name: str = ''):
```

**方法**

```python
def get(self) -> Any:
def set(self, value: Any) -> None:
def trace(self, callback: Callable[[Any], None]) -> None:
def trace_add(self, _mode: str, callback: Callable[..., None]) -> None:
```

方法说明：

- `trace`：值变化时回调。回调收到新值。
- `trace_add`：tkinter 签名兼容。忽略 mode，回调按 tkinter 约定传 (name, index, mode)。

### `build_props`

定义位置：`python/uniiewinui3/widgets.py`

```python
def build_props(kwargs: dict[str, Any]) -> dict[str, Any]:
```

### `camelize`

定义位置：`python/uniiewinui3/widgets.py`

```python
def camelize(name: str) -> str:
```

``font_size`` -> ``fontSize``。已经是驼峰的串原样返回。

### `checker_texture`

定义位置：`python/uniiewinui3/extended.py`

```python
def checker_texture(width: int = 128, height: int = 128, cell: int = 16, color_a: str = '#FFFFFF', color_b: str = '#C8D8E8') -> dict[str, Any]:
```

生成棋盘格纹理，返回可直接放进 ``material["texture"]`` 的字典。

纯 Python 计算，不依赖 PIL。像素自顶行开始按 ``B, G, R, A`` 排列，
上传时由宿主翻转成 D3D11 需要的底行优先顺序。

:param cell: 单格边长（像素），必须为正
:param color_a / color_b: 两个交替的 ``#RRGGBB`` 颜色

### `close`

定义位置：`python/uniiewinui3/protocol.py`

```python
def close(code: int = 0) -> dict[str, Any]:
```

### `decode`

定义位置：`python/uniiewinui3/protocol.py`

```python
def decode(line: str | bytes) -> dict[str, Any]:
```

解析一行消息。

### `encode`

定义位置：`python/uniiewinui3/protocol.py`

```python
def encode(message: dict[str, Any]) -> bytes:
```

把消息编码成一行字节（含换行符），可直接写入管道。

### `hello`

定义位置：`python/uniiewinui3/protocol.py`

```python
def hello(pid: int, client: str = CLIENT_ID) -> dict[str, Any]:
```

### `invoke`

定义位置：`python/uniiewinui3/protocol.py`

```python
def invoke(node_id: str, method: str, args: dict[str, Any] | None = None, session: str = 'main') -> dict[str, Any]:
```

### `install_host`

定义位置：`python/uniiewinui3/installer.py`

```python
def install_host(*, version: str | None = None, force: bool = False,
                 url: str | None = None) -> Path:
```

从 GitHub Release 下载对应版本与架构的宿主 zip，校验 sha256 后解压到
`%LOCALAPPDATA%\UniieWinUI3\Host\<版本>\<架构>\`，并在注册表写入已安装标记。
宿主的定位由包内部完成，调用方无需也不应查找宿主路径。

### `message_type`

定义位置：`python/uniiewinui3/protocol.py`

```python
def message_type(message: dict[str, Any]) -> str:
```

返回出站消息的 ``t`` 字段。

### `micro`

定义位置：`python/uniiewinui3/protocol.py`

```python
def micro(request_id: str, node_id: str, program: Iterable[dict[str, Any]], *, notify: bool = False, session: str = 'main') -> dict[str, Any]:
```

把一小段指令交给宿主在 UI 线程内执行，避免逐帧跨进程往返。

``program`` 的元素形如 ``{"i": "animate", "prop": "width", "to": 200,
"ms": 320, "divisor": 15, "steps": 100}``。指令集是白名单，
不是可执行代码：宿主按固定语义解释，无法访问文件系统或任意 .NET API。

``notify=True`` 时宿主执行完回一条 ``t="microDone"``（成功或失败都回）。
返回 request_id，调用方可据此等待回执。

### `node`

定义位置：`python/uniiewinui3/protocol.py`

```python
def node(node_id: str, type_: str, props: dict[str, Any] | None = None, children: list[str] | None = None, events: dict[str, str] | None = None) -> dict[str, Any]:
```

构造一个节点声明，省略空字段以减小报文体积。

### `normalize_value`

定义位置：`python/uniiewinui3/widgets.py`

```python
def normalize_value(value: Any) -> Any:
```

把 Python 值转成协议可接受的形态。

只做协议层关心的规范化，不做类型校验——校验交给宿主，
这样新增属性不需要在 Python 侧同步维护白名单。

### `op_insert`

定义位置：`python/uniiewinui3/protocol.py`

```python
def op_insert(parent: str, index: int, node: dict[str, Any]) -> dict[str, Any]:
```

### `op_move`

定义位置：`python/uniiewinui3/protocol.py`

```python
def op_move(node_id: str, parent: str, index: int) -> dict[str, Any]:
```

### `op_remove`

定义位置：`python/uniiewinui3/protocol.py`

```python
def op_remove(node_id: str) -> dict[str, Any]:
```

### `op_set`

定义位置：`python/uniiewinui3/protocol.py`

```python
def op_set(node_id: str, props: dict[str, Any] | None = None, events: dict[str, str] | None = None) -> dict[str, Any]:
```

设置节点属性；``events`` 非 None 时整体替换该节点的事件绑定。

### `op_window`

定义位置：`python/uniiewinui3/protocol.py`

```python
def op_window(props: dict[str, Any], session: str = 'main') -> dict[str, Any]:
```

窗口级属性 op。

``_session`` 是内部键（宿主忽略、flush 时据此分组）：window op 没有
节点 id，无法像 set 那样从节点表推断会话，因此必须由调用方显式带上。
否则子窗口改标题会被归到 main，同一帧两个窗口的改动还会并成一条。

### `patch`

定义位置：`python/uniiewinui3/protocol.py`

```python
def patch(rev: int, ops: Iterable[dict[str, Any]], session: str = 'main') -> dict[str, Any]:
```

### `png_texture`

定义位置：`python/uniiewinui3/extended.py`

```python
def png_texture(path: str | Path) -> dict[str, Any]:
```

读取 PNG 文件为纹理字典（仅标准库，支持 8 位 RGB/RGBA、非隔行）。

逐行反滤波后转成 ``B, G, R, A`` 字节流；不支持的颜色类型会抛 ``ValueError``。
需要更复杂格式（JPEG、16 位、隔行）时，请自行解码后按同样结构传入。

### `query`

定义位置：`python/uniiewinui3/protocol.py`

```python
def query(request_id: str, node_id: str, key: str, args: dict[str, Any] | None = None, session: str = 'main') -> dict[str, Any]:
```

向宿主读一个运行时值。宿主回一条 ``t="result"`` 的消息配对。

与 ``invoke`` 的区别：invoke 是单向命令，query 有应答。
``request_id`` 由调用方生成，允许并发时区分不同请求。

### `render`

定义位置：`python/uniiewinui3/protocol.py`

```python
def render(rev: int, window: dict[str, Any], root: str, nodes: Iterable[dict[str, Any]], session: str = 'main') -> dict[str, Any]:
```

### `solid_texture`

定义位置：`python/uniiewinui3/extended.py`

```python
def solid_texture(color: str, width: int = 4, height: int = 4) -> dict[str, Any]:
```

生成单色纹理，常用于给无贴图网格加一层统一底色。

### `tray`

定义位置：`python/uniiewinui3/protocol.py`

```python
def tray(action: str, icon_id: str, spec: dict[str, Any] | None = None) -> dict[str, Any]:
```

托盘图标操作：create / update / destroy。

### `window_action`

定义位置：`python/uniiewinui3/protocol.py`

```python
def window_action(session: str, action: str) -> dict[str, Any]:
```

窗口级控制：hide / show / focus / close。

与 ``close`` 不同，这里只操作指定会话的那一扇窗，不结束整个宿主。

---

## 常量

```python
__version__ = "1.0.3"
PROTOCOL_VERSION = 1
```
