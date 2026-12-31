# UniieWinUI3 API 用法指南

这篇按**场景**讲怎么用，代码都可单独运行。三份文档的分工：

| 文档 | 用途 |
|---|---|
| [README](../README.md) | 能力总览、安装、示例索引 |
| **本文** | 按场景把控件、事件、布局、多窗口串成一条线 |
| [python-api.md](python-api.md) | 每个公开类/函数的签名速查 |
| [protocol.md](protocol.md) | Python ↔ 宿主的 wire 协议，改两端实现时必读 |

---

## 目录

1. [心智模型](#1-心智模型)
2. [第一扇窗口](#2-第一扇窗口)
3. [控件的三个动作](#3-控件的三个动作)
4. [布局](#4-布局)
5. [事件与数据](#5-事件与数据)
6. [时间：定时器与动态控件](#6-时间定时器与动态控件)
7. [窗口外观、主题与背景](#7-窗口外观主题与背景)
8. [多窗口与嵌入子窗口](#8-多窗口与嵌入子窗口)
9. [WebView2](#9-webview2)
10. [弹窗与对话框](#10-弹窗与对话框)
11. [微代码与动画](#11-微代码与动画)
12. [常见坑](#12-常见坑)

---

## 1. 心智模型

四句话，决定了后面所有写法：

1. **Python 只描述控件树**，真正的 WinUI 3 渲染在一个独立的 C# 进程里。宿主崩了不会带走你的解释器。
2. **赋值即渲染**。`label.text = "新值"` 就发出一条 patch，没有 `update()` / `refresh()`。
3. **`mainloop()` 与 tkinter 同义**：进去之后靠回调活着，回调都在主线程执行，别在里面做阻塞活。
4. **设定值 ≠ 真实值**。`width=200` 是你想要的；布局算完可能只有 184，真实值用 `query()` 或 `actual_width` 读。

约定：`import uniiewinui3 as ui`。包名带 3，宿主程序集叫 `UniieWinUI3.Host`，与包名无关。

---

## 2. 第一扇窗口

```python
import uniiewinui3 as ui

win = ui.Window(title="Hello", width=640, height=420)
label = ui.Label(win, "还没有点过按钮", font_size=20)

def on_click():
    label.text = "按钮被点了 ✓"

ui.Button(win, "点我", command=on_click)
win.mainloop()
```

`Window` 同时是窗口和控件树的根——不需要再套一层容器。第一个 `Window()` 的会话 id 是
`main`，后续自动是 `w1`、`w2`。`main` 关闭会退出整个应用。

运行前确认宿主可用：

```python
import uniiewinui3 as ui
print(ui.__file__)                      # 模块从哪加载
from uniiewinui3.transport import locate_host
print(locate_host())                    # 宿主 exe 在哪
```

若 `locate_host()` 抛「找不到宿主」，先确认 wheel 是对应架构的版本（x64 机器不能用
arm64 wheel），或用 `UNIIEWINUI3_HOST` 显式指定 exe 路径。`pip install -e python` 的
开发版会从源码树找宿主。

---

## 3. 控件的三个动作

### 构造：父节点是第一个位置参数

```python
col = ui.Column(win, padding=24, spacing=10)   # col 挂在 win 下
btn = ui.Button(col, "确定", width=120)         # btn 挂在 col 下
```

所有控件都是 `Widget(父节点, **属性)`。构造参数里的属性名用下划线风格
（`font_size`、`background`），宿主侧自动转成驼峰。

### 改属性：直接赋值或 `configure()`

```python
btn.text = "保存"
btn.configure(text="保存", background="#0F6E56")  # 多条属性合并成一条 patch
```

`configure` 会把同一次调用里的属性打包，比逐条赋值少几轮进程通信。它的别名是 `config`。

### 销毁与显隐

```python
btn.destroy()             # 从控件树移除
btn.set_tooltip("提示文字")
btn.set_tooltip(None)     # 清除
```

### 富文本混排

`RichTextBlock` / `RichEditBox` 除了 `text=` 纯文本，还能用 `rich_text=[...]` 逐段混排：

```python
ui.RichTextBlock(win, rich_text=[
    {"text": "警告：", "bold": True, "color": "#C42B1C"},
    {"text": "查看详情", "url": "https://example.com", "underline": True},
    {"image": "C:/img/chart.png", "width": 240, "height": 120},
    {"break": True},
    {"text": "第二段\n第二行"},
])
```

每段支持 `text` / `bold` / `italic` / `underline` / `size` / `color`、`url`（超链接）、
`image` + `width` / `height`（内联图片，也可传 data URI）、`break`（另起一段）。文字里的
`\n` 也分段。列表里可直接混裸字符串。`RichTextBlock` 的链接可点跳转；`RichEditBox`
的链接是蓝色下划线文字（可编辑区不导航）。

---

## 4. 布局

### 堆叠：Column / Row

`Window` 默认是垂直堆叠（`layout="column"`）。需要横向排布就用 `Row`：

```python
row = ui.Row(win, spacing=12)
ui.Label(row, "进度")
ui.ProgressBar(row, value=45, width=300)
```

### 整屏布局：Grid

侧栏 + 内容区这类"撑满整窗"的结构，必须把窗口根设为 Grid：

```python
win = ui.Window(title="工具", layout="grid", scroll=False,
                rows=["*"], columns=["auto", "*"])
nav = ui.ListBox(win, ["概览", "任务"], width=200)
nav.grid(row=0, column=0)
body = ui.Scroll(win, padding=20)
body.grid(row=0, column=1)
```

`layout="grid"` 是关键：普通 `Grid(win)` 外面会被包一层 StackPanel，高度变成无限，`*`
行拿不到真实剩余高度。`scroll=False` 避免整窗滚动把 Grid 撑开。

### 滚动

整窗滚动默认开启，内容超出就自动出滚动条：

```python
win = ui.Window(title="长表单")          # scroll=True 是默认值
col = ui.Column(win, padding=20, spacing=10)
for i in range(50):
    ui.Label(col, f"第 {i} 行")
```

只想让局部滚动，用 `Scroll`——它需要一个确定高度：

```python
box = ui.Scroll(col, height=200, spacing=4)
```

---

## 5. 事件与数据

### command 与 bind

`command=` 无参，和 tkinter 一致；`bind()` 的回调收到一个 `Event` 对象，细节在
`e.data` 字典和 `e.text`：

```python
ui.Button(col, "点我", command=lambda: print("clicked"))

def on_change(e):
    print("文本变成", e.text, "| 原始事件数据", e.data)

entry = ui.Entry(col)
entry.bind("change", on_change)
entry.bind("submit", lambda e: print("回车", e.text))
```

事件名用下划线风格（`key_down`、`textInputSubmitted` 也收）。全部事件名见
[协议 4.1](protocol.md#41-事件名)。常用简写：`entry.on_key_down(...)`、
`entry.on_loaded(...)`、`entry.on_got_focus(...)`。

### 变量绑定

`StringVar` / `IntVar` / `DoubleVar` / `BooleanVar` 双向绑定，带回声抑制——程序设值
不会再次触发 trace，不会死循环：

```python
name = ui.StringVar("world")
ui.Entry(win, textvariable=name)
name.trace(lambda value: print("变成", value))
name.set("uniiewinui3")            # 控件同步更新，但不触发 trace
```

### 读运行时状态

`query()` 是同步的（默认 2 秒超时），直接问宿主真实状态：

```python
btn = ui.Button(win, "确定")
print(btn.actual_width, btn.actual_height)   # 布局后的真实尺寸
print(btn.is_loaded, btn.is_focused, btn.control_type)
print(btn.query("text"))                     # 任意键都能读
print(win.state, win.is_maximized, win.window_bounds)
```

`btn.actual_width` 等封装属性读前会强制完成布局。完整键清单见
[协议 3.7](protocol.md#37-query-键清单)。`query()` 等待期间到达的事件不会丢，会排队到
下一轮循环派发，所以在回调里调用也安全。读不到值抛 `UiError`，不会假装返回 `None`。

---

## 6. 时间：定时器与动态控件

`after(ms, callback)` 执行一次，返回可用于 `after_cancel()` 的 token：

```python
def tick():
    clock.text = time.strftime("%H:%M:%S")
    win.after(1000, tick)

win.after(0, tick)
```

运行中插入/删除控件，直接构造或 `destroy()` 即可，结构变化也走 patch：

```python
rows = ui.Column(win, spacing=6)

def add_row():
    ui.Label(rows, f"新的一行 {len(rows.children) + 1}")

ui.Button(win, "添加一行", command=add_row)
```

回调在主线程执行——网络请求、大文件读取请丢到工作线程，再回到主线程改界面。

---

## 7. 窗口外观、主题与背景

### 主题

不传 `theme` 时跟随系统注册表里的应用主题；显式指定则强制：

```python
win = ui.Window(title="深色", theme="dark")
win.configure(theme="light")       # 运行期可切换
```

自绘标题栏、内容底色、系统控件会一起切换。

### 背景（backdrop）

不传也按 `auto` 应用：Win11 用 Mica，Win10 降级 Acrylic，再老就是纯色。内容区是半透明的，
让背景透出来；标题栏保持不透明。

```python
win = ui.Window(title="主窗口", backdrop="mica")   # 不支持时静默降级，不报错
ui.Window(title="纯色", backdrop="none")
```

### 标题栏扩展

返回按钮、搜索框默认关闭，启用时 Python 要求**先挂回调**——否则 `render()` 抛 `ValueError`：

```python
win = ui.Window(title="文件管理", return_button=True,
                text_input_box=True, text_input_icon="\uE71B")
win.on_return_request(lambda e: win.close())
def submit(e):
    print("搜索:", e.data["text"])
win.on_text_input(submit)
```

撤销最后一个回调时部件立即隐藏。`text_input_icon` 可以是 Segoe Fluent Icons 字形，
也可以是 `.png` / `.svg` 图片路径。

### 最大化与关闭

顶层窗口的最大化按钮**默认就能用**——点按钮或双击标题栏走系统原生切换。如果你想自己接管
（比如先保存状态），再挂回调；挂上之后宿主不再自行切换：

```python
def on_max(e):
    win.restore() if e.data.get("maximized") else win.maximize()
win.on_maximize_request(on_max)
win.on_maximize_request(None)    # 交还给系统原生切换
```

嵌入子窗口没有最大化语义，未挂回调时按钮是禁用的。

关闭分两层：`on_close` 是窗口已经在关的路上（不能取消）；`on_close_request` 接管标题栏
关闭按钮，窗口还开着，关不关由你定：

```python
win.on_close(lambda e: print("要关了"))
def ask(_e):
    if input("确认关闭？[y/N] ").lower() == "y":
        win.close()
win.on_close_request(ask)        # 传 None 恢复默认直接关
```

浮窗口关闭时不播淡出动画（系统边框不随 XAML 缩放，动画会错位）；嵌入子窗口保留淡出。

---

## 8. 多窗口与嵌入子窗口

### 平级多窗口

每扇窗有独立控件树，事件按会话路由。`mainloop()` 会渲染所有已创建的窗口：

```python
app = ui.App()
main = ui.Window(app, title="主窗口")
second = ui.Window(app, title="副窗口")

ui.Button(main, "打开副窗口", command=second.show)
ui.Button(second, "关掉我", command=second.close)
main.mainloop()
```

`hide()` / `show()` / `focus()` / `close()` 都走会话级控制。`dialog()` 和
`file_dialog()` 可以传 `session=` 指定挂在哪个窗口上。

### 嵌入子窗口

传 `parent=` 后窗口降级为 WS_CHILD，嵌进父窗口客户区，没有独立任务栏按钮：

```python
app = ui.App()
parent = ui.Window(app, title="父窗口", width=900, height=640)
front = ui.Window(app, title="置顶子窗口", parent=parent,
                  layer="highest", width=300, height=200, x=24, y=64)
back = ui.Window(app, title="垫底子窗口", parent=parent,
                 layer="lowest", width=300, height=200, x=160, y=140)
parent.mainloop()
```

`layer` 只有 `highest` / `lowest` 两档，对应子 HWND 唯一有效的两个 z 序位置。子窗口随父
窗口移动、最小化，父窗口关闭时一并关闭。父必须是顶层窗口，不能是另一个子窗口。

---

## 9. WebView2

```python
web = ui.WebView2(col, source="https://www.example.com", height=360)
web.navigate("https://www.bing.com")
web.reload(); web.go_back(); web.go_forward()

print(web.source)        # 最后写进去的目标地址
print(web.current_url)   # 浏览器里的真实地址（含跳转重定向）
```

`source` 是设定值，`current_url` 是宿主从导航事件回报的实际地址，两者不同。渲染本地 HTML：

```python
web.navigate_to_string("<h1>Hello</h1>")
web.on_message(lambda e: print("页面说:", e.data["data"]))
web.post_message({"type": "ping", "seq": 1})
rid = web.execute_script("document.title")
```

新窗口和下载由 Python 逐次回执决定：

```python
web.on_new_window_request(
    lambda e: web.respond_new_window(e.data["requestId"], allow=True))
web.on_download_starting(
    lambda e: web.respond_download(e.data["downloadId"], allow=True,
                                   file_path=r"D:\out\a.bin"))
```

证书错误默认拒绝；确需访问自签名站点时放行，8 秒不回执按拒绝：

```python
web.on_certificate_error(
    lambda e: web.respond_certificate_error(e.data["requestId"], True))
```

没装 WebView2 Runtime 会自动降级成灰色提示页，其他界面照常工作，控件方法变成安全空操作。

---

## 10. 弹窗与对话框

`dialog()` 模态、阻塞窗口交互，适合演示和调试：

```python
ui.dialog("控件事件", "Button 被点击了", kind="warn")
# kind: info / warn / error / success
```

`file_dialog()` 同步返回选中的路径列表：

```python
paths = ui.file_dialog("open", title="请选择文件", initial_dir="D:/docs")
many = ui.file_dialog("openMultiple", filter="*.py;*.txt;*.md")
save = ui.file_dialog("save", default_name="output.txt")
folder = ui.file_dialog("folder")
```

先走系统 `IFileDialog` COM 接口，不可用时回退到 WinRT picker（标题会被忽略）。

---

## 11. 微代码与动画

`micro()` 把一段**受限指令**打包成一条消息，宿主在 UI 线程本地跑完补间——适合复杂的
连续动画，避免每帧跨进程：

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

白名单只有 `set` / `animate` / `wait` / `emit` 四种，**不是任意代码执行**：不动态编译、
不反射、不碰文件/网络/进程。限额：程序 ≤ 64 条、动画 ≤ 5000 ms / ≤ 1000 步、数值绝对值
≤ 1e6 且拒绝 NaN / Infinity。

简单宽度动画用现成的 `animate_width(target)` 即可。

---

## 12. 常见坑

| 现象 | 原因 / 解法 |
|---|---|
| 双击示例没反应、找不到 `uniiewinui3` | 没装包。装 wheel 或 `pip install -e python`；别用裸 `python`（可能是别的解释器） |
| 「找不到宿主」 | wheel 架构与机器不符，或开发版宿主没构建。用 `locate_host()` 排查，或设 `UNIIEWINUI3_HOST` |
| 侧栏撑不满整窗高度 | 没用 `layout="grid"`，`*` 行拿不到真实剩余高度 |
| 深色主题下白底白字 | 示例自己写死了浅色 `background=`。去掉硬编码，让控件跟随主题 |
| 看不到 Acrylic / Mica 效果 | 内容区被不透明底色盖住了；确认没给根容器刷不透明 `background` |
| `return_button=True` 报 `ValueError` | Python 要求启用即挂回调，先调 `on_return_request()` |
| 最大化按钮点了没反应 | 挂了 `on_maximize_request` 就要自己在回调里调 `maximize()` / `restore()`；传 `None` 交还系统 |
| `on_resize()` 里读 `win.state` 是旧值 | `sizeChanged` 比 presenter 状态更新早，延后一帧再读 |
| 回调里卡住整个界面 | 回调在主线程，别做阻塞操作 |
| WebView2 是灰色提示页 | 没装 WebView2 Runtime；装了会自动恢复 |
| 图元上千个后掉帧 | 无 `shapes` 的 `Canvas` 是真实 XAML 元素；传 `shapes=[...]`（或用别名 `Canvas2D`）切到 Win2D 批量渲染 |
| 调 `place()` 抛 `TypeError` 说父容器不是 VMPlace | `place()` 只在 `VMPlace` 里可用；先建 `stage = ui.VMPlace(win, width=800, height=600)`，再把控件放进去。最外层用 `pack()` 或尺寸属性定位 |

---

进一步阅读：[README](../README.md) 的能力清单与示例索引、[python-api.md](python-api.md)
的完整签名、[protocol.md](protocol.md) 的消息与字段定义。
