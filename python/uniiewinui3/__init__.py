"""UniieWinUI3 —— 用 tkinter 的写法，渲染真正的 WinUI 3 界面。

最小的例子::

    import uniiewinui3 as ui

    win = ui.Window(title="Hello", width=640, height=400)
    ui.Label(win, "你好，WinUI 3", font_size=28)
    ui.Button(win, "点我", command=lambda: print("clicked"))
    win.mainloop()

Python 进程不直接持有任何 XAML 对象：它把界面描述成一份「表单」，
通过管道发给独立的 C# 宿主进程渲染。UI 崩了不会带走 Python，
`mainloop()` 的语义也因此和 tkinter 完全一致。
"""

from __future__ import annotations

from typing import Any

from .app import App
from .installer import install_host
from .errors import (
    HostExited,
    HostStartError,
    HostTimeout,
    ProtocolError,
    ProtocolVersionError,
    UniieWinUIError,
    UiError,
)
from .event import Event
from .extended import (
    AutoSuggestBox,
    TrayIcon,
    DataGrid,
    BorderBox,
    BreadcrumbBar,
    CalendarDatePicker,
    CalendarView,
    ColorPicker,
    CommandBar,
    DatePicker,
    DropDownButton,
    Expander,
    FlipView,
    GridView,
    InfoBar,
    ItemsView,
    MenuBar,
    NavigationView,
    NumberBox,
    PasswordBox,
    PersonPicture,
    Pivot,
    RadioButtons,
    RatingControl,
    RefreshContainer,
    RelativePanel,
    RichEditBox,
    Icon,
    Canvas,
    Canvas2D,
    VMPlace,
    Ellipse,
    Line,
    Path,
    Polygon,
    Polyline,
    Rect,
    RichTextBlock,
    SelectorBar,
    Svg,
    TabView,
    PinnedTab,
    TabPage,
    TimePicker,
    ToggleSplitButton,
    ToolBar,
    TreeView,
    TwoPaneView,
    Viewbox,
    Viewport3D,
    checker_texture,
    solid_texture,
    png_texture,
)
from .layout import Column, Frame, Grid, Row, Scroll
from .protocol import PROTOCOL_VERSION
from .variables import BooleanVar, DoubleVar, IntVar, StringVar
from .widgets import (
    Button,
    Checkbox,
    ComboBox,
    Entry,
    HyperlinkButton,
    Image,
    Label,
    ListBox,
    Media,
    ProgressBar,
    ProgressRing,
    Radio,
    RepeatButton,
    ScrollBar,
    Separator,
    Slider,
    SplitButton,
    Switch,
    ToggleButton,
    WebView2,
    Widget,
)
from .window import Window
from .templates import TNode, Template, TemplateInstance

__version__ = "1.0.6"


def set_stylesheet(text: str | None) -> None:
    """设置全局 QSS 样式表，立即重刷所有控件。

    Python 只把原始文本转发给宿主；选择器解析、层叠、伪状态和值转换都在
    C# 端样式引擎完成::

        ui.set_stylesheet('''
            Button { background: #E81123; font-size: 14px; }
            #okBtn:hover { background: linear-gradient(180deg, red, darkred); }
            Grid > Label.secondary { color: rgb(128, 128, 128); }
        ''')

    传 ``None`` 或空串清空。显式传给控件的属性优先于样式表。
    """
    App.default().set_stylesheet(text)


def bind_pui(name: str, func: Callable[..., Any]) -> None:
    """按名挂接 ``.pui`` 顶层 ``callbacks`` 声明的回调。

    ::

        ui.bind_pui("on_save", lambda e: print("saved"))
        ui.import_pui("main.pui")

    导入后回调名与 ``callbacks`` 双向核对，少挂或多挂都会报 warning。
    """
    App.default().bind_pui(name, func)


def import_pui(path: str) -> None:
    """把 ``.pui`` 文件作为界面导入宿主。

    Python 端只把路径转成绝对路径传给宿主，不解析文件内容；文件读取、
    结构解析与渲染全在 C# 宿主完成。``mainloop()`` 之前调用会缓存，
    等宿主启动后发出::

        ui.import_pui("ui/main.pui")
    """
    App.default().import_pui(path)


def dialog(title: str, message: str, kind: str = "info") -> None:
    """在当前窗口弹出模态对话框。

    会阻塞窗口交互，适合演示和调试。生产界面请用界面内的状态文字。

    ::

        ui.dialog("控件事件", "Button 被点击了")
    """
    App.default().dialog(title, message, kind)


def messagebox(
    title: str,
    text: str,
    buttons: str = "ok",
    icon: str = "info",
    *,
    timeout: float | None = 300.0,
) -> str:
    """弹出 WinUI 3 自绘消息框，返回按下的按钮（ok/cancel/yes/no）。

    ::

        if ui.messagebox("确认", "确定删除？", "yesno", "question") == "yes":
            ...
    """
    return App.default().messagebox(
        title, text, buttons, icon, timeout=timeout)


def font_dialog(
    *,
    family: str | None = None,
    size: float | None = None,
    bold: bool | None = None,
    italic: bool | None = None,
    timeout: float | None = 300.0,
) -> dict[str, Any] | None:
    """打开系统字体对话框（Win32 ChooseFont），返回选中的字体。

    返回 ``{"family", "size", "bold", "italic"}``；用户取消返回 ``None``::

        font = ui.font_dialog(family="Segoe UI", size=14)
        if font:
            label.configure(font=font["family"], font_size=font["size"])
    """
    return App.default().font_dialog(
        family=family, size=size, bold=bold, italic=italic, timeout=timeout)


def input_dialog(
    title: str,
    text: str = "",
    *,
    buttons: str = "okcancel",
    timeout: float | None = 300.0,
) -> str | None:
    """弹出自绘输入对话框，外观与消息框一致，内容区换成输入框。

    ``text`` 是输入框初始值；返回输入字符串，用户取消返回 ``None``::

        name = ui.input_dialog("重命名", "新名称")
    """
    return App.default().input_dialog(
        title, text, buttons=buttons, timeout=timeout)


def set_clipboard(text: str, *, timeout: float | None = 5.0) -> None:
    """把文本写入系统剪贴板。失败抛异常。"""
    App.default().clip_set(text, timeout=timeout)


def get_clipboard(*, timeout: float | None = 5.0) -> str:
    """读取系统剪贴板文本；为空返回空字符串。"""
    return App.default().clip_get(timeout=timeout)


def file_dialog(
    mode: str,
    *,
    title: str | None = None,
    initial_dir: str | None = None,
    filter: str | None = None,
    default_name: str | None = None,
    timeout: float | None = 300.0,
) -> list[str]:
    """弹出自绘文件对话框，同步返回选中的路径列表。

    ``mode`` 取 ``"open"``（单个）、``"openMultiple"``（多选）、``"save"``
    （保存路径）、``"folder"``（目录）。用户取消返回空列表。

    ::

        files = ui.file_dialog("openMultiple", title="选择图片", filter="*.png;*.jpg")
        if files:
            print("选中了", files)
    """
    return App.default().file_dialog(
        mode,
        title=title,
        initial_dir=initial_dir,
        filter=filter,
        default_name=default_name,
        timeout=timeout,
    )


__all__ = [
    # 应用与窗口
    "App",
    "Window",
    "TrayIcon",
    "TNode",
    "Template",
    "TemplateInstance",
    # 布局
    "Column",
    "Row",
    "Grid",
    "Frame",
    "Scroll",
    # 控件
    "Widget",
    "Label",
    "Button",
    "HyperlinkButton",
    "ToggleButton",
    "SplitButton",
    "RepeatButton",
    "Entry",
    "Checkbox",
    "Radio",
    "Switch",
    "Slider",
    "ScrollBar",
    "ProgressBar",
    "ProgressRing",
    "ComboBox",
    "ListBox",
    "Image",
    "Media",
    "WebView2",
    "Separator",
    # 扩展控件：表单输入
    "NumberBox",
    "PasswordBox",
    "Icon",
    "Canvas",
    "Canvas2D",
    "VMPlace",
    "Svg",
    "Ellipse",
    "Line",
    "Path",
    "Polygon",
    "Polyline",
    "Rect",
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
    # 扩展控件：数据 / 导航
    "DataGrid",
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
    "ToolBar",
    "BreadcrumbBar",
    "ItemsView",
    "RadioButtons",
    "SelectorBar",
    # 扩展控件：信息 / 容器
    "InfoBar",
    "Expander",
    "BorderBox",
    "Viewbox",
    "Viewport3D",
    "checker_texture",
    "solid_texture",
    "png_texture",
    "RelativePanel",
    "TwoPaneView",
    "RefreshContainer",
    # 变量
    "StringVar",
    "IntVar",
    "DoubleVar",
    "BooleanVar",
    # 其他
    "Event",
    "set_stylesheet",
    "bind_pui",
    "import_pui",
    "dialog",
    "messagebox",
    "input_dialog",
    "font_dialog",
    "set_clipboard",
    "get_clipboard",
    "file_dialog",
    "PROTOCOL_VERSION",
    "__version__",
    "install_host",
    # 异常
    "UniieWinUIError",
    "ProtocolError",
    "ProtocolVersionError",
    "HostStartError",
    "HostExited",
    "HostTimeout",
    "UiError",
]

# 导入时检查注册表标记：宿主还没装过（或从未执行过 install_host）就打印安装提示。
from .installer import announce_if_missing as _announce_if_missing

_announce_if_missing()
