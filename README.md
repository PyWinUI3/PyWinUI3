<div align="center">

# ⚡ PyWinUI3

**用 tkinter 的写法，画出真正的 WinUI 3 界面。**

[![Stars](https://img.shields.io/github/stars/PyWinUI3/PyWinUI3?label=Stars)](https://github.com/PyWinUI3/PyWinUI3/stargazers)
[![Release](https://img.shields.io/github/v/release/PyWinUI3/PyWinUI3?include_prereleases&style=flat-square&label=Release)](https://github.com/PyWinUI3/PyWinUI3/releases)
[![下载量](https://img.shields.io/github/downloads/PyWinUI3/PyWinUI3/total?style=social&label=下载量&logo=github)](https://github.com/PyWinUI3/PyWinUI3/releases)
![.NET](https://img.shields.io/badge/.NET-8-512bd4?style=flat-square)
![Python](https://img.shields.io/badge/Python-3.10%2B-3776ab?style=flat-square)
![Windows](https://img.shields.io/badge/Windows-10%2019041%2B-0078d4?style=flat-square)
![Version](https://img.shields.io/badge/version-1.0.1-1479D4?style=flat-square)
![License](https://img.shields.io/badge/License-MPL--2.0-orange?style=flat-square)
[![CI](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/ci.yml/badge.svg)](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/ci.yml)
[![Build Wheels](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/build-wheels.yml/badge.svg)](https://github.com/PyWinUI3/PyWinUI3/actions/workflows/build-wheels.yml)

| [🚀 快速开始](#-快速开始) | [📖 API 用法](docs/api-guide.md) | [📚 协议文档](docs/protocol.md) | [🧩 API 签名](docs/python-api.md) |
| ----------------- | ------------------------ | --------------------------- | -------------------------------- |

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

> 第一次写完整应用？从 [API 用法指南](docs/api-guide.md) 开始，它按场景把控件、事件、
> 布局、多窗口串成一条线。本文侧重能力总览与索引。

---

## ✨ 能力总览

### 窗口与外观

- [x] 真正的 WinUI 3 渲染，不是 Web 套壳，也不是 tkinter 皮肤
- [x] 系统原生边框：圆角与阴影交给 DWM——Win11 系统圆角，Win10 直角；四周 1px `#707070` 描边
- [x] XAML 自绘标题栏，标题栏图标读取窗口真实图标（与任务栏一致）
- [x] 标题栏扩展：返回按钮、带图标输入框、最大化/关闭请求回调
- [x] 窗口图标 / 位置 / 置顶 / 最小化 / 最大化 / 隐藏 / 显示 / 焦点控制
- [x] 主题跟随系统，`theme=` 可强制浅色/深色；backdrop 按能力降级（Win11 Mica → Win10 Acrylic）
- [x] 顶层窗口平级多开，会话隔离；`parent=` 可降级为 WS_CHILD 嵌入子窗口（highest / lowest 两档层级）

### 布局与控件

- [x] `Column` / `Row` / `Grid` / `Scroll` / `Frame`，整窗滚动默认开启，`Window(layout="grid")` 直接网格根
- [x] 基础控件 20 种：文本、按钮、输入、选择、进度、图片、媒体、WebView2 等
- [x] 扩展控件 43 种：NumberBox、CalendarView、ColorPicker、TabView、TreeView、NavigationView、InfoBar 等
- [x] 画布同源双逻辑：`Canvas` 按有无 `shapes` 选 XAML 图元（可逐个交互）或 Win2D 批量（数千图元），`Canvas2D` 是后者的别名；另有 `Viewport3D`（D3D11，数十万面 + Lambert/Phong/纹理）
- [x] `TabView` 支持固定选项卡 `PinnedTab` 与可关闭标签页 `TabPage`，后者能放子控件
- [x] `StringVar` / `IntVar` / `DoubleVar` / `BooleanVar` 双向绑定，回声抑制
- [x] 富文本 `rich_text`：超链接、内联图片、多段落，`RichTextBlock` / `RichEditBox` 都支持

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

- [ ] `place()` 不支持（WinUI 没有绝对定位，抛 `NotImplementedError`）；请用自适应布局 `Column` / `Row` / `Grid`
- [ ] SVG 渐变 / `filter` / `mask` / 文本路径
- [ ] `RelativePanel` 附加对齐属性；`CalendarView` 多选完整回执
- [ ] WebView2 `addHostObjectToScript` / HTTP 认证 / 程序化 `zoomFactor`

完整协议定义见 [docs/protocol.md](docs/protocol.md)，全部公开签名见
[docs/python-api.md](docs/python-api.md)。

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
pip install https://github.com/PyWinUI3/PyWinUI3/releases/download/v1.0.1/pywinui3-1.0.1-py3-none-win_amd64.whl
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

## 🧩 示例

19 个可运行示例，从最小窗口到 D3D11 三维视口，覆盖全部能力：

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

- **`pack()` 只实现语义子集**；**`place()` 明确不支持**（抛 `NotImplementedError`）——WinUI 没有
  绝对定位，请改用自适应布局 `Column` / `Row` / `Grid`（需要给定坐标的画布场景用 `Canvas` 的
  `left` / `top`，但那是画布内定位，不是窗口几何管理）。
- **圆角跟随系统**：Win11 由 DWM 画系统圆角（XAML 内容用 9px 内缩配合），Win10 是直角；
  两者都带 1px `#707070` 描边和系统阴影。Mica 在 Win10 降级为 Acrylic。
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
| [`main`](https://github.com/PyWinUI3/PyWinUI3/tree/main) | 稳定版 / 当前版本 | `1.0.1`；推 `v*` 标签由 CI 自动构建双架构 wheel 并发布 Release |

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
docs/                         协议定义、API 签名、API 用法指南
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

本项目基于 [Mozilla Public License 2.0](LICENSE) 开源（MPL-2.0）。

<div align="center">

如果这个项目对您有帮助，请点亮 Star ⭐

</div>
