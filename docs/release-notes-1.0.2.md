# UniieWinUI3 v1.0.2 修改说明

本版本新增 DataGrid / ToolBar / Svg / ScrollBar / 消息框 / QSS 样式表，重做标题栏「...」菜单与侧栏动画，修复 SVG 解析与列表焦点抖动。宿主编译 0 错误 0 警告。

## 新控件

- **DataGrid**：自绘单元格网格（横竖线）+ 列头排序 / 拖拽调宽 / 漏斗过滤 + 行选择复选框。自带 `set_rows` / `set_selected_cells` / `select_all` / `clear_selection`，回执带 `selected_cells`（行号、列号）与 `selected_items`。不依赖第三方 NuGet。
- **ToolBar**：基于 WinUI `CommandBar` 的内置工具条，工具项支持 `label` / `icon` / `key` / `toggle` / `checked` / `disabled` / `separator`；`set_items` / `add_item` / `clear` 运行期可改，`click` / `change` 回执带 `index` / `key` / `label`。
- **Svg**：完整 SVG 控件，走 Win2D `CanvasSvgDocument`（Direct2D SVG 1.1：路径、渐变、裁剪、mask、filter、文本、textPath）。支持文件路径 / data URI / 原始 XML，`preserveAspectRatio` 与 `set_text` / `set_source` 运行期替换。解析延迟到 `Draw` 回调，避免 CanvasDevice 未绑定导致的失败告警。
- **ScrollBar**：独立滚动条，`value` / `minimum` / `maximum` 可读写，`small_change` / `large_change` / `viewport_size` 控制步长与滑块长度，`click` / `change` 事件齐全。
- **消息框**：`ui.messagebox(title, text, buttons, icon)`，自绘 WinUI 3 窗口，标题栏 / 配色 / Acrylic 与主窗口一致，宽高按内容自适应。
- **QSS 样式表**：`setStylesheet` 全局下发样式表，支持选择器与状态匹配，空串清空；解析在 UI 线程外进行，不泄漏 WinUI 类型到协议层。

## 标题栏与侧栏

- **「...」悬浮菜单**：`more_button` 点击改为弹出 `MenuFlyout`，从按钮下方展开、右缘对齐；配 `more_menu` 定义条目，支持图标 / 分隔线 / 禁用 / `children` 嵌套子菜单，`moreMenuClick` 回执带 `path` / `key` / `label` / `value`。运行期可用 `set_more_menu` 替换。
- **标题栏高度**：只显示「...」按钮时也用加高标题栏，不再停在窄条 32px。
- **侧栏抽搐修复**：`RefreshNodeStyle` 不再重放显式属性（`items` / `selectedIndex` / `autoCollapse`），消除 hover / focus 引发的反复重建；指针 `Entered/Exited` 按真实坐标判断，去掉 `LostFocus` 收起。
- **侧栏动画 0 误差**：宽度动画改为在 `CompositionTarget.Rendering` 里直接算原公式闭式解 `target-(target-start)·(14/15)^n`，不再套 easing 近似，也不靠 `Task.Delay` 挤帧。收起宽度默认 44px（12 左 padding + 16 图标 + 12 右 padding + 4 选中指示条）。
- **列表项圆角**：自动收缩时 `ListViewItem.MinWidth` 归零，收起态选中背景四角一致；默认选中指示条与悬停视觉保留。

## 安装

```powershell
pip install https://github.com/UniieWinUI3/UniieWinUI3/releases/download/v1.0.2/uniiewinui3-1.0.2-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。
