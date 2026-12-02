<div align="center">

# ⚡ PyWinUI3

**用 tkinter 的写法，画出真正的 WinUI 3 界面。**

[![Stars](https://img.shields.io/github/stars/PyWinUI3/PyWinUI3?label=Stars)](https://github.com/PyWinUI3/PyWinUI3/stargazers)
[![Release](https://img.shields.io/github/v/release/PyWinUI3/PyWinUI3?include_prereleases&style=flat-square&label=Release)](https://github.com/PyWinUI3/PyWinUI3/releases)
[![下载量](https://img.shields.io/github/downloads/PyWinUI3/PyWinUI3/total?style=social&label=下载量&logo=github)](https://github.com/PyWinUI3/PyWinUI3/releases)
![.NET](https://img.shields.io/badge/.NET-8-512bd4?style=flat-square)
![Python](https://img.shields.io/badge/Python-3.10%2B-3776ab?style=flat-square)
![Windows](https://img.shields.io/badge/Windows-10%2019041%2B-0078d4?style=flat-square)
![Version](https://img.shields.io/badge/version-1.0.0-1479D4?style=flat-square)
![License](https://img.shields.io/badge/License-GPL--3.0--only-orange?style=flat-square)
[![CI](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/ci.yml/badge.svg)](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/ci.yml)
[![Build Wheels](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/build-wheels.yml/badge.svg)](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/build-wheels.yml)

| [🚀 快速开始](#-快速开始) | [📚 协议文档](docs/protocol.md) | [🧩 Python API 签名](docs/python-api.md) | [💬 Issues](https://github.com/PyWinUI3/PyWinUI3/issues) |
| ----------------- | --------------------------- | -------------------------------------- | -------------------------------------------------------- |

</div>

Python 进程只描述控件树，一个独立的 C# 进程负责渲染窗口，两端通过 stdin/stdout 交换  
JSON Lines。`mainloop()` 的语义与 tkinter 一致，宿主崩溃不会带走 Python 解释器。

```python
import pywinui3 as ui
win = ui.Window(title="Hello", width=640, height=400)
ui.Label(win, "你好，WinUI 3", font_size=28)
ui.Button(win, "点我", command=lambda: print("clicked"))
win.mainloop()
```

---

## ✨ 功能

> [!TIP]
>
> 完整协议定义见 [docs/protocol.md](docs/protocol.md)，全部公开签名见  
> [docs/python-api.md](docs/python-api.md)。

### 窗口与外观

- [x] 真正的 WinUI 3 渲染，不是 Web 套壳，也不是 tkinter 皮肤
- [x] 无边框 + 透明圆角窗口：Win11 走 DWM 系统圆角，Win10 走 Composition 几何自绘，都带抗锯齿
- [x] XAML 自绘标题栏，标题栏图标读取窗口真实图标（与任务栏一致）
- [x] 标题栏扩展：返回按钮、带图标输入框、最大化/关闭请求回调、关窗 100 ms 淡出动画
- [x] 窗口图标 / 位置 / 置顶 / 最小化 / 最大化 / 隐藏 / 显示 / 焦点控制
- [x] 顶层窗口平级多开，会话隔离；`parent=` 可降级为 WS_CHILD 嵌入子窗口（highest / lowest 两档层级）

### 布局与控件

- [x] `Column` / `Row` / `Grid` / `Scroll` / `Frame`，整窗滚动默认开启，`Window(layout="grid")` 直接网格根
- [x] 基础控件 20 种：文本、按钮、输入、选择、进度、图片、媒体、WebView2 等
- [x] 扩展控件 43 种：NumberBox、CalendarView、ColorPicker、TabView、TreeView、NavigationView、InfoBar 等
- [x] 三种画布：`Canvas`（XAML 图元 + SVG 路径）、`Canvas2D`（Win2D，数千图元）、`Viewport3D`（D3D11，数十万面 + Lambert/Phong/纹理）
- [x] `TabView` 支持固定选项卡 `PinnedTab` 与可关闭标签页 `TabPage`，后者能放子控件
- [x] `StringVar` / `IntVar` / `DoubleVar` / `BooleanVar` 双向绑定，回声抑制

### 事件与状态

- [x] `command=` / `bind()` 回调，覆盖点击、文本变化、键盘、焦点、加载、尺寸、拖放、指针、窗口状态
- [x] `query()` 同步读回宿主真实状态（`actualWidth`、`isFocused`、`currentUrl` 等 60+ 键）
- [x] `dialog()` 模态对话框（4 种 kind），`file_dialog()` 支持自定义标题与初始目录
- [x] 系统托盘图标，多窗口并发弹窗（同窗串行、跨窗并行）

### WebView2

- [x] 导航、HTML 字符串渲染、页面 ↔ Python 双向消息、脚本执行回执
- [x] 新窗口请求与下载由 Python 逐次回执决定
- [x] 证书错误默认拒绝并告警，可用回调逐次放行自签名站点（8 秒超时）
- [x] 缺 WebView2 Runtime 时自动降级为灰色提示页，其余界面照常工作

### 性能与工程

- [x] 16 ms patch 合并窗口，几何读取节流，`pointerMoved` 按 60fps 节流，定时器精度 1 ms
- [x] `micro` 微代码：一段连续动作打包成一条消息，宿主本地跑完补间
- [x] ack 只在 `render` 成功后回一条，日志默认零磁盘 IO
- [x] CI 覆盖单测 / 编译 / 端到端冒烟；amd64 + arm64 双架构 wheel 自动构建与发布

### 尚未覆盖

- [ ] `place()` 几何管理（WinUI 没有绝对定位，调用会抛 `NotImplementedError`）
- [ ] WinUI 3 不内置的 `DataGrid` / `InkCanvas`
- [ ] 富文本超链接、内联图片、多段落；SVG 渐变 / `filter` / `mask` / 文本路径
- [ ] `RelativePanel` 附加对齐属性；`CalendarView` 多选完整回执
- [ ] WebView2 `addHostObjectToScript` / HTTP 认证 / 程序化 `zoomFactor`

---

## 🚀 快速开始

### 前置条件

| 需要                    | 说明                                 |
| --------------------- | ---------------------------------- |
| .NET SDK **8.0**      | 只在构建宿主时需要；只装 Runtime 不够            |
| Python **3.10+**      | 零第三方依赖                             |
| Windows 10 **19041+** | 宿主基于 WinUI 3 / Windows App SDK 1.8 |
| WebView2 Runtime      | **仅使用 `ui.WebView2` 时需要**；没装会自动降级  |

工具链已在 Windows 10 21H2 / .NET 8.0.427 / Windows App SDK 1.8 上端到端验证。

### 安装

从 Release 安装（推荐）：

```powershell
pip install https://github.com/PyWinUI3/PyWinUI3/releases/download/v1.0.0/pywinui3-1.0.0-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。包**没有发布到 PyPI**。wheel 的平台标签在 CI  
里会用 `tools/verify_wheel.py` 校验内部宿主 exe 的 PE 架构，杜绝贴错标签。

> Python 包名是 **`pywinui3`**（带 3），导入写作 `import pywinui3 as ui`；  
> C# 宿主程序集名仍是 `PyWinUI.Host`，与包名无关。
从源码构建（先构建宿主，再装 Python 包）：

```powershell
./tools/build_host.ps1          # 构建 Release 宿主 + 复制进 runtime/
pip install .                   # 安装 wheel，宿主随包一起安装
```

开发时可用可编辑安装，Python 侧直接从源码树查找宿主：

```powershell
dotnet build host/PyWinUI.Host/PyWinUI.Host.csproj -c Release
pip install -e python
python examples/01_hello.py
```

宿主是免安装的裸 exe（约 138 MB，自带完整 Windows App SDK 运行时），目标机器无需预装  
Windows App Runtime。Python 侧会自动定位它，也可用环境变量 `PYWINUI3_HOST` 指定路径。

---

## 📖 使用指南

<details>  

<summary>展开查看全部进阶用法（窗口、布局、事件、控件、画布、多窗口等）</summary>

### 窗口

```python
win = ui.Window(
    title="工具",
    width=900, height=600,
    x=120, y=80,               # 位置（逻辑像素）；给了就不居中
    icon=r"C:\icons\app.ico",  # 标题栏和任务栏图标
    always_on_top=True,
    minimizable=True, maximizable=True,
)
win.always_on_top = False       # 运行中改也行，走 window 补丁
win.width = 1000
win.on_resize(lambda e: print(e.data["width"], e.data["height"]))
win.on_close(lambda e: print("要关了"))   # 关闭前触发，首版不能取消
win.maximize(); win.restore(); win.minimize(); win.activate()
win.on_state_changed(lambda e: print(e.data["state"]))
win.on_activate(lambda e: print("焦点", e.data["active"]))
```

`Window(layout="grid")` 让窗口根节点直接成为 Grid，这是实现「侧栏 + 内容区」整屏布局的关键。

### 布局与滚动

整窗滚动默认开启，内容比窗口高时自动出现滚动条：

```python
win = ui.Window(title="长表单")          # scroll=True 是默认值
col = ui.Column(win, padding=20, spacing=10)
for i in range(50):
    ui.Label(col, f"第 {i} 行")          # 排到窗口外面也能滚到
```

只想让某一块滚动，用 `Scroll`——它必须有一个确定高度：

```python
box = ui.Scroll(col, height=200, spacing=4)
for line in lines:
    ui.Label(box, line)
```

`Window(scroll=False)` 关闭整窗滚动（超出部分被裁切），运行中 `win.scroll = False` 也能切换。

### 事件、变量与弹窗

`command=` 无参，与 tkinter 一致；`bind()` 的回调收到 `Event` 对象：

```python
entry.bind("change", lambda e: print(e.text))
entry.bind("submit", lambda e: print("回车了", e.text))
name = ui.StringVar("world")
ui.Entry(win, textvariable=name)
name.trace(lambda v: print("变成", v))
ui.dialog("控件事件", "Button 被点击了", kind="warn")
```

`dialog()` 是模态的，会阻塞窗口交互，适合演示和调试；生产界面请用界面内的状态文字。  
`kind` 可选 `info` / `warn` / `error` / `success`，图标、颜色与按钮文字各不相同。

### 读取运行时状态

界面的「设定值」与「真实状态」不是一回事：`width=200` 是设定值，布局完成后可能只有 184；  
`web.source` 是写进去的目标，浏览器里的地址可能已经跳转。`query()` 直接问宿主：

```python
btn = ui.Button(win, "确定")
print(btn.actual_width, btn.actual_height)   # 真实尺寸，读前会强制完成布局
print(btn.is_loaded, btn.is_focused, btn.control_type)
print(btn.query("text"))                     # 任意键都能读
print(win.state, win.is_maximized, win.is_active)
print(win.window_bounds)                     # {"x","y","width","height"}
```

常用键：`actualWidth` / `bounds` / `isLoaded` / `isVisible` / `isEnabled` / `text` /  
`value` / `checked` / `selectedIndex` / `selectedItems` / `selectionStart` /  
`selectionLength` / `selectedText` / `itemCount` / `date` / `time` / `color` /  
`currentUrl` / `canGoBack` / `canGoForward` / `position` / `duration` / `isPlaying` /  
`verticalOffset` / `controlType` / `dpiScale`（完整清单见  
[协议 3.7](docs/protocol.md#37-query-键清单)）。
各控件也封装了常用读取：`entry.selection`、`entry.selected_text`、`web.can_go_back`、  
`web.browser_url`、`media.duration`、`media.is_playing`、`scroll.vertical_offset`、  
`list.selected_item`。
`query()` 是**同步**的（默认 2 秒超时），会阻塞主线程直到宿主回 `result`。等待期间到达的  
事件不会丢，会暂存到内部队列、下一轮事件循环照常派发，因此在回调里调用也安全。读不到值  
会抛 `UiError`，不会假装读到 `None`。
键盘、焦点、加载、尺寸、拖放与指针事件：

```python
entry.on_key_down(lambda e: print(e.data["key"], e.data["ctrl"]))
entry.on_loaded(lambda e: print("布局完成", e.data["width"]))
entry.on_got_focus(lambda: print("聚焦"))
entry.enable_drop()
entry.on_drop(lambda e: print("放下了"))
```

### 按钮、图标与右键菜单

```python
ui.Button(col, "普通")
ui.Button(col, "保存", icon="\uE74E")            # 图标 + 文字
ui.Button(col, "强调色", variant="accent")        # 系统强调色样式
ui.Button(col, "自定义", background="#0F6E56")    # 任意颜色
btn = ui.Button(col, "删除")
btn.set_tooltip("从列表里移除这一项")
btn.set_menu([
    {"label": "移到废纸篓", "glyph": "\uE74D", "value": "trash"},
    {"label": "彻底删除", "glyph": "\uE711", "value": "purge"},
    "-",                                          # 分隔线
    {"label": "撤销", "value": "undo", "enabled": False},
])
btn.on_menu(lambda e: print("点了", e.data["value"]))
bold = ui.ToggleButton(col, "加粗", icon="\uE8DD")     # 双态：按下保持，再按弹回
save = ui.SplitButton(col, "保存", icon="\uE74E",
    items=[{"label": "另存为…", "value": "save-as"}, "-",
           {"label": "导出为 PDF", "value": "export"}])
ui.RepeatButton(col, "+", repeat_interval=80)        # 按住连续触发
```

自定义背景色会连同 hover / 按下两个状态一起覆盖。`icon` 用 Segoe Fluent Icons 码点，  
WinUI 自带该字体，无需额外资源文件。悬停提示与右键菜单对**所有控件**都可用。

### 进度、图片、媒体与列表

```python
ui.ProgressBar(col, value=45)                     # 确定进度
ui.ProgressBar(col, indeterminate=True)           # 不确定态，光条来回跑
ui.ProgressRing(col, size=40)                     # 不确定态加载圈
ui.Image(col, src="data:image/png;base64," + b64, height=120)  # 也接受本地路径和 URL
img.on_error(lambda e: print("加载失败", e.data["error"]))
player = ui.Media(col, src=r"C:\videos\demo.mp4", height=360)
player.play(); player.pause(); player.stop(); player.seek(30)
player.volume = 0.6; player.loop = True; player.playback_rate = 1.5
ui.Radio(col, "选项甲", group="g1", checked=True)   # 同 group 自动互斥
ui.ListBox(col, [{"text": "文档", "glyph": "\uE8A5"}, "没有图标的普通项"])
```

### WebView2

```python
web = ui.WebView2(col, source="https://www.example.com", height=360)
web.navigate("https://www.bing.com")   # 等价于 web.source = "..."
web.reload(); web.go_back(); web.go_forward()
print(web.source)        # 最后一次写进去的目标地址
print(web.current_url)   # 浏览器当前的真实地址（含跳转、重定向）
web.on_navigate(lambda e: print(e.data["url"], e.data["isSuccess"]))
web.navigate_to_string("<h1>Hello</h1>")
web.on_message(lambda e: print("页面说：", e.data["data"]))
web.post_message({"type": "ping", "seq": 1})
rid = web.execute_script("document.title")
def on_open(e):
    web.respond_new_window(e.data["requestId"], allow=True)
web.on_new_window_request(on_open)
def on_download(e):
    web.respond_download(e.data["downloadId"], allow=True, file_path=r"D:\out\a.bin")
web.on_download_starting(on_download)
```

`source` 与 `current_url` 不是一回事：前者是设定的目标，后者是宿主从导航事件回报的**实际地址**。  
`navigate_to_string()` 渲染的页面没有真实地址，`current_url` 通常是 `about:blank`。  
完整语义见 [协议 3.5.5](docs/protocol.md#355-webview2-扩展能力)。
**证书错误**默认拒绝并显示 WebView2 的 TLS 错误页，同时以 warning 回报 Python；确需访问  
自签名/内网 HTTPS 时：

```python
def allow_cert(e):
    web.respond_certificate_error(e.data["requestId"], True)
web.on_certificate_error(allow_cert)
```

8 秒不回执按拒绝，放行仅对该主机+证书生效，不是全局关闭校验。
**运行时降级**：不打包也不替你安装 WebView2 Runtime。装了就正常渲染；没装就换成灰色矩形  
提示「加载失败」，其余界面照常工作，该控件的方法调用是安全的空操作。启动前设  
`PYWINUI3_WEBVIEW2_FALLBACK=1` 可强制验证降级路径。

### 可收缩侧栏与宽度动画

```python
win = ui.Window(title="工具", layout="grid", scroll=False,
                rows=["*"], columns=["auto", "*"])
nav = ui.ListBox(win, [{"text": "概览", "glyph": "\uE80F"},
                       {"text": "任务", "glyph": "\uE9D5"}],
                 width=200, auto_collapse=True, collapsed_width=40)
nav.grid(row=0, column=0)
body = ui.Scroll(win, padding=20)
body.grid(row=0, column=1)
body.bind("pointerPressed", lambda e: nav.release())
panel.animate_width(56)                       # 一条 micro，宿主本地跑完缓出
```

`layout="grid"` 是关键：普通 `Grid(win)` 会被窗口的 StackPanel 包一层，高度变成无限。  
宽度必须显式给定且大于 `collapsed_width`。

### 扩展控件

用法与基础控件完全一致——构造传属性、赋值发 patch、`bind()` 挂事件、`query()` 读状态：

```python
num = ui.NumberBox(col, value=42, min=0, max=100, step_frequency=2, header="数量")
ui.DatePicker(col, date="2026-11-11", header="开始日期")
ui.RatingControl(col, value=4)
ui.ColorPicker(col, color="#FF0078D4")
grid_view = ui.GridView(col, items=["一", "二", "三"],
                       selection_mode="multiple", height=200)
ui.TreeView(col, items=[{"label": "根", "children": ["子1", "子2"]}], height=220)
ui.NavigationView(col, items=["首页", "设置"], pane_display_mode="left")
info = ui.InfoBar(col, title="成功", message="已保存", severity="success")
exp = ui.Expander(col, header="高级选项", is_expanded=True)
ui.Checkbox(exp, "启用实验特性")
ui.BorderBox(col, background="#FFF0F0F0", padding=12)
```

`TreeView` 的 `items` 用 `{"label": ..., "children": [...]}` 表达层级；`MenuBar` /  
`CommandBar` 的条目点击绑在父控件上，事件名是 `click`，用 `e.data["index"]` 区分。

### 标签页

```python
tabs = ui.TabView(col, can_reorder_tabs=True, tab_width_mode="sizeToContent")
home = tabs.add_pinned("首页", icon="\uE80F")     # 固定选项卡：无法关闭、拖不动
ui.Label(home, "固定页也能放子控件")
page = tabs.add_page("一个会很长很长的标签标题", icon="\uE8A5",
                     min_width=120, max_width=200)
ui.Label(page, "这里是标签内容")                   # TabPage 能放子控件
page.select()
tabs.bind("tabCloseRequested", lambda e: print("关了", e.data["value"]))
```

`PinnedTab` 不可关闭、拖不动，且始终排在普通标签之前；`TabPage` 可拖动重排、可关闭。  
`icon` 既可以是 Segoe 字形，也可以是本地图片路径（含 `.svg`）。  
拖动重排由 WinUI 内置完成，宿主不回传重排事件，Python 侧 `children` 顺序不会自动同步。

### 性能与微代码

- **16 ms patch 合并窗口**：同帧对同一节点的多次赋值合并成一条 `patch`
- **几何读取节流**：`actualWidth` / `actualHeight` / `bounds` 的 `UpdateLayout()` 16 ms 内最多一次
- **`pointerMoved` 按 16 ms 节流**，松手位置由 `pointerReleased` 补上
- **定时器精度 1 ms**：进入 `mainloop` 时调 `timeBeginPeriod(1)`，退出时还原
- **日志默认零磁盘 IO**：设 `PYWINUI3_TRACE=1` 才写 `%TEMP%/pywinui3-host-<pid>.log`

```python
panel = ui.Column(col, width=100)
panel.micro([
    {"i": "set",     "props": {"opacity": 0.0}},
    {"i": "animate", "prop": "width", "to": 240.0, "ms": 300, "steps": 20},
    {"i": "animate", "prop": "opacity", "to": 1.0, "ms": 200, "steps": 12},
    {"i": "wait",    "ms": 100},
    {"i": "emit",    "event": "revealed", "data": {"ok": True}},
], notify=True)
```

指令白名单只有 `set` / `animate` / `wait` / `emit` 四种，**不是任意代码执行**：不动态编译、  
不反射、不访问文件 / 网络 / 进程。限额：程序 ≤ 64 条、动画 ≤ 5000 ms / ≤ 1000 步、  
数值绝对值 ≤ 1e6 且拒绝 NaN / Infinity。

### 画布与图元

```python
canvas = ui.Canvas(win, width=800, height=600)
ui.Rect(canvas, left=40, top=40, width=160, height=100, fill="#E8F0FE", stroke="#0F6CBD")
ui.Ellipse(canvas, left=240, top=40, width=140, height=100, fill="#FFF4CE")
ui.Line(canvas, x1=0, y1=0, x2=200, y2=120, stroke="#C42B1C")
ui.Polygon(canvas, points=[[680, 70], [720, 30], [760, 70]], fill="#DFF6DD")
ui.Path(canvas, d="M 40 300 C 140 200, 240 400, 340 300", stroke="#5C2E91")
canvas.view = {"scale": 1.5, "offsetX": 40, "offsetY": -20}   # 整体缩放平移
box.transform = {"rotate": 15, "scaleX": 1.2, "scaleY": 1.2}  # 单图元变换
```

`Path.d` 支持完整的 SVG 路径命令（`M L H V C S Q T A Z`，小写为相对坐标）。  
每个图元都是真实 XAML 元素：几百个流畅，上千个同帧全量改属性会掉到 ~10 fps。

### Win2D 画布（大量图元）

```python
canvas = ui.Canvas2D(win, width=860, height=520, shapes=[
    {"type": "line", "x1": 0, "y1": 0, "x2": 200, "y2": 120, "stroke": "#4FC3F7"},
    {"type": "rect", "x": 240, "y": 40, "w": 120, "h": 80, "radius": 8, "fill": "#DFF6DD"},
    {"type": "ellipse", "cx": 500, "cy": 90, "rx": 50, "ry": 40, "fill": "#FFF4CE"},
])
canvas.shapes = [{"id": "p1", "type": "ellipse", "cx": 10, "cy": 10, "rx": 3, "ry": 3}]
canvas.update_shapes([{"id": "p1", "cx": 40, "cy": 60}])   # 只改位置
```

图元数组一次性交给 GPU 绘制，适合几千个图元、只读或整体刷新。不能单独绑事件或点选。  
依赖 `Microsoft.Graphics.Win2D` 的两个 DLL 随构建内嵌，目标机器无需额外安装。

### 无边框窗口与嵌入子窗口

宿主默认给每扇顶层窗口做无边框 + 透明圆角。**没挂 Python 回调时，最大化按钮是禁用的**：

```python
def on_max(e):
    win.restore() if e.data.get("maximized") else win.maximize()
win.on_maximize_request(on_max)
def ask_close(e):
    # 注册后宿主不再自动关窗，关不关由回调决定；dialog() 无返回值
    win.close()
win.on_close_request(ask_close)   # 主要用于 WS_CHILD 嵌入子窗口的标题栏关闭按钮
```

标题栏扩展（默认都关，启用时必须先挂回调，否则 `render()` 抛 `ValueError`）：

```python
win = ui.Window(title="文件管理", return_button=True, text_input_box=True,
                text_input_icon="\uE71B")  # 输入框图标，默认放大镜 \uE721
win.on_return_request(lambda e: win.close())
win.on_text_input(lambda e: print("搜索:", e.data["text"]))
```

输入框图标（`text_input_icon`）写法和其它控件的 `icon` 一致：可以是 Segoe Fluent Icons
字形，也可以是 `.png` / `.svg` 等图片路径；运行期用 `win.configure(text_input_icon=...)` 换。

启用后标题栏从 32px 加高到 46px；传 `None` 撤销最后一个回调时部件立刻隐藏。
`parent=` 让窗口降级为 WS_CHILD 子窗口：

```python
app = ui.App()
parent = ui.Window(app, title="父窗口", width=900, height=640)
front = ui.Window(app, title="置顶子窗口", parent=parent, layer="highest",
                  width=300, height=200, x=24, y=64)
back = ui.Window(app, title="垫底子窗口", parent=parent, layer="lowest",
                 width=300, height=200, x=160, y=140)
parent.mainloop()
```

层级只有 `highest` / `lowest` 两档；子窗口随父窗口移动、最小化，父窗口关闭时一并关闭，  
任务栏不会多出按钮。子窗口的父必须是顶层窗口。

### 多窗口、托盘与对话框

```python
app = ui.App()
main = ui.Window(app, title="主窗口")
second = ui.Window(app, title="副窗口")   # session = w1
second.hide(); second.show(); second.focus(); second.close()
main.mainloop()   # 启动时把所有已创建窗口都渲染出来
tray = ui.TrayIcon("app", icon="C:/path/app.ico", tooltip="我的应用")
tray.on_click(lambda e: print("点击", e.name))
tray.update(tooltip="新提示")
app.dialog("提示", "主窗口的消息", session="main")
app.dialog("提示", "副窗口的消息", session="w1")
paths = app.file_dialog("open", title="请选择文件", initial_dir="D:/docs")
```

每扇窗有独立控件树，事件按会话路由。main 窗口关闭会退出整个应用。对话框按会话串行：  
同一扇窗同时只能开一个，不同窗口可以并发。文件对话框优先走系统 `IFileDialog` COM 接口，  
不可用时回退到 WinRT picker（标题会被忽略）。

### D3D11 三维视口

```python
viewport = ui.Viewport3D(
    win, width=780, height=460,
    mesh={"vertices": [[x, y, z], ...], "indices": [0, 1, 2, ...]},
    camera={"yaw": 30, "pitch": 18, "distance": 4.0, "autoRotate": 12.0},
    material={
        "color": "#4FC3F7",
        "shading": "phong",
        "specular": 0.7,
        "shininess": 48,
        "light": {"point": {"x": 0, "y": 2, "z": 2, "radius": 9}},
    },
)
```

走真 GPU 管线：深度缓冲、面数上限几十万，渲染循环完全在宿主里跑，旋转不产生跨进程流量。
`shading` 可选 `lambert`（默认）/ `phong` / `unlit` / `normals`；还能配环境光、高光、点光源、
线框与透明混合。法线由宿主按面法线自动累加，也可在 `mesh["normals"]` 显式给定。

纹理用纯标准库助手生成，不需要 PIL：

```python
viewport.material = {
    "shading": "unlit",
    "texture": ui.checker_texture(128, 128, cell=16, color_a="#162E99", color_b="#EDF3FF"),
    "textureScaleU": 2,
    "textureScaleV": 2,
}
# 也可从 8 位 RGB/RGBA 的 PNG 读取：ui.png_texture("texture.png")
```

`mesh["uv"]` 给每个顶点的纹理坐标，`material["texture"]="none"` 移除贴图。完整字段见
[协议 3.5.6](docs/protocol.md#356-viewport3d-网格材质与相机)。
依赖 `Vortice.Direct3D11` / `Vortice.DXGI` 约 1.5 MB 随 exe 内嵌。

</details>

---

## 🧩 示例

| 文件                                 | 内容                                        |
| ---------------------------------- | ----------------------------------------- |
| `examples/01_hello.py`             | 最小示例：文字 + 按钮 + 回调改界面                      |
| `examples/02_controls.py`          | 控件总览：操作任一个都弹窗回报「哪个控件、什么事件、当前值」            |
| `examples/03_live.py`              | 实时渲染：每 50 ms 更新，还能运行中动态插入控件               |
| `examples/04_window_toolkit.py`    | 窗口图标 / 位置 / 置顶、按钮图标、data URI 图片、媒体控制      |
| `examples/05_scroll.py`            | 整窗滚动 + 局部滚动区                              |
| `examples/06_buttons.py`           | ToggleButton / SplitButton / RepeatButton |
| `examples/07_sidebar.py`           | Grid 布局 + 可折叠 ListBox 侧边栏（宽度动画）           |
| `examples/08_load_fail.py`         | 加载 → 失败：加载圈保底 + 错误界面                      |
| `examples/09_webview2.py`          | WebView2 导航 / 事件 / HTML 字符串 / 运行时降级       |
| `examples/10_extended_controls.py` | 扩展控件总览 + query 读回 + 键盘/焦点/窗口状态事件          |
| `examples/11_file_dialog.py`       | 文件 / 文件夹选择对话框                             |
| `examples/12_rich_items.py`        | 富文本与带子控件的动态条目                             |
| `examples/13_showcase.py`          | 综合展示                                      |
| `examples/14_canvas.py`            | Canvas 基础几何图元                             |
| `examples/15_win2d.py`             | Win2D 加速画布                                |
| `examples/16_viewport3d.py`        | D3D11 三维视口                                |
| `examples/17_multiwindow.py`       | 多扇平级顶层窗口与窗口控制                             |
| `examples/18_embedded.py`          | **WS_CHILD 嵌入子窗口**                        |
| `examples/19_titlebar.py`          | **标题栏扩展**：返回按钮、输入框事件、运行期开关                |

`02_controls.py` 用于肉眼验收；`03_live.py` 用来确认「实时」这件事——全程没有手动刷新调用。  
`17` 与 `18` 对照看：前者是平级顶层窗，后者是嵌进父客户区的子窗口。

---

## ⚠️ 已知限制

- **`pack()` 只实现语义子集**；`place()` 不实现（抛 `NotImplementedError`）。新代码建议直接用  
  `Column` / `Row` / `Grid`。

- **Win10 上 Mica 降级**为 Acrylic 或纯色；圆角不受影响，Win11 用 DWM 系统圆角，Win10 自绘，都是 8px。
- **顶层窗口之间是平级的**，没有 tkinter 的父子 `Toplevel` 层级；`parent=` 会降级成 WS_CHILD，  
  不再有独立任务栏按钮。

- **窗口没有尺寸上限**（AppWindow 不提供 `maxWidth` / `maxHeight`）。
- **关闭事件默认不可取消**，要拦下来用 `on_close_request(callback)`。
- **启动至少 0.5 秒**（加载圈保底显示时间）。
- **回调在主线程执行**，回调里阻塞会卡住整个 UI。
- **`query()` 同步阻塞**（默认 2 秒），读几何值时宿主会强制 `UpdateLayout()`。
- **`sizeChanged` 比 presenter 状态更新早**，在 `on_resize()` 里读 `win.state` 可能还是旧值。
- **画布只覆盖基础几何图元**，没有渐变 / `pattern` / `filter` / `mask` / `clipPath`，  
  `d` 只解析几何，文本路径 / `<use>` / SMIL 都不支持。

- **富文本只覆盖 Run 级样式**，无超链接 / 内联图片 / 多段落；`RichEditBox` 仍是纯文本。
- **`RelativePanel` 只有容器能力**，WinUI 的附加对齐属性未映射。
- **动态条目的子控件只在 `ListBox` / `ComboBox` 支持**；`TreeView` / `MenuBar` / `CommandBar`  
  等条目仍由宿主按字符串生成（`TabPage` / `PinnedTab` 例外）。

- **`CalendarView` 多选只读第一个日期**；`ItemsView` 用默认模板显示字符串。
- **WebView2 依赖系统运行时**；`navigate_to_string()` 的页面没有真实地址；  
  `addHostObjectToScript` / HTTP 认证未实现；WinUI 3 不暴露程序化 `zoomFactor`。
完整技术细节与边界说明见 [协议文档](docs/protocol.md)。

---

## 🛠 开发

![CI](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/ci.yml/badge.svg?branch=main)

| 分支                                                       | 状态         | 说明                                                 |
| -------------------------------------------------------- | ---------- | -------------------------------------------------- |
| [`main`](https://github.com/PyWinUI3/PyWinUI3/tree/main) | 稳定版 / 当前版本 | `1.0.0`；推 `v*` 标签由 CI 自动构建双架构 wheel 并发布 Release |

### 项目结构

```text
host/PyWinUI.Host/            C# WinUI 3 渲染宿主
  Protocol/                   消息类型与解析（纯逻辑，可独立单测）
  Transport/                  stdin/stdout 行分帧
  Rendering/                  控件工厂、属性映射、增量补丁、WebView2、微代码
  Interop/                    事件回传
  Session.cs                  消息循环与 invoke 分发
host/PyWinUI.Host.Tests/      xUnit 协议层单测（纯 net8.0，不依赖桌面会话）
python/pywinui3/              Python 库（包名带 3）
  protocol.py / transport.py  协议编解码、宿主进程与管道
  app.py                      生命周期、事件循环、16ms patch 合并窗口
  window.py / widgets.py / extended.py / layout.py / variables.py
  runtime/PyWinUI.Host/       构建脚本复制进来的宿主产物（随 wheel 打包）
docs/protocol.md              协议权威定义
docs/python-api.md            Python 公开 API 签名参考
examples/                     19 个可运行示例
tests/                        单测 + 端到端 smoke
tools/                        构建、打包与 wheel 校验脚本
```

### 构建与验证

```powershell
# 宿主（Release）

dotnet build host/PyWinUI.Host/PyWinUI.Host.csproj -c Release -p:Platform=x64

# Python 单测 + C# 协议层单测

$env:PYTHONPATH = "python"
python -m unittest discover -s tests -p "test_*.py"
dotnet test host/PyWinUI.Host.Tests/PyWinUI.Host.Tests.csproj -c Release

# 打分发 wheel（自动修正平台标签）

./tools/build_wheel.ps1                 # x64
./tools/build_wheel.ps1 -Platform ARM64 # ARM64
```

本项目只使用 Python 标准库；宿主自包含部署，不需要目标机器预装 Windows App Runtime。

---

## 📄 许可证

本项目基于 [GNU General Public License v3.0](LICENSE) 开源（GPL-3.0-only）。

<div align="center">

如果这个项目对您有帮助，请点亮 Star ⭐

</div>
