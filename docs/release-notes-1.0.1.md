# UniieWinUI3 v1.0.1 修改说明

本版本聚焦窗口外观、深色模式、控件一致性与文档，编译 0 错误 0 警告。

## 窗口与外观

- **系统原生边框**：顶层窗口不再自绘外壳，圆角与阴影交给 DWM。Win11 画系统圆角、Win10 直角；XAML 四周 1px `#707070` 描边，Win11 内容区 9px 内缩圆角配合 DWM 的 8px。最大化时描边与圆角归零。
- **删除 `win10_round_corners` 属性**：Python 属性、协议字段、C# 全部分支均已移除；`NotifyMove` 改回发无位移的 `WM_MOVE`，不再左移 50px。
- **清理自绘死代码**：删掉 `WindowResizer.cs`、resize 命中条、圆角裁剪、外框线、透明边、调试红框、尺寸补偿；自绘标题栏与嵌入子窗口路径保留。
- **关闭动画**：浮窗口（顶层，含 main）跳过淡出直接销毁——系统边框不随 XAML 缩放，动画会错位；嵌入子窗口保留 100ms 淡出。
- **最大化按钮**：顶层窗口未挂 Python 回调时也可用，点击/双击标题栏走系统原生 `Maximize()/Restore()`；挂了回调则交给回调决定；子窗口未挂回调仍禁用。
- **主题与背景**：自绘标题栏、内容底色跟随系统注册表主题（`AppTheme.IsDark`），`theme=` 可强制；内容区半透明让 Mica/Acrylic 透出（深色 alpha 128、浅色 51），标题栏保持不透明。
- **backdrop**：不传也按 `auto` 应用，Win11 Mica → Win10 Acrylic → 纯色。

## 控件与 API

- **文件对话框重写**：`open` / `openMultiple` / `save` 改用 `comdlg32.GetOpenFileNameW` / `GetSaveFileNameW`，支持自定义标题、初始目录、过滤器；`openMultiple` 加 `OFN_ALLOWMULTISELECT` 并解析多选路径回执。`folder` 仍走 IFileDialog（comdlg32 无文件夹选择）。
- **富文本**：`rich_text` 支持超链接、内联图片、多段落，`RichTextBlock` 与 `RichEditBox` 都支持。字段：`text` / `bold` / `italic` / `underline` / `size` / `color` / `url` / `image` + `width` / `height` / `break`；文字里的 `\n` 也分段。可编辑区超链接为蓝色下划线文字，不导航。
- **Canvas / Canvas2D 同名双逻辑**：节点类型统一为 `Canvas`，按有无 `shapes` 分两条渲染路径——有 shapes 走 Win2D 批量绘制（快），无 shapes 走 XAML 图元（可逐个绑事件）；`Canvas2D` 保留为强制 shapes 的别名，旧代码不用改。
- **`place()` 明确不支持**：抛 `NotImplementedError`，文档与运行时提示都推荐自适应布局 `Column` / `Row` / `Grid`。
- **示例 07_sidebar.py**：去掉写死的 `background="#F3F3F3"`，侧栏跟随系统主题。

## 文档

- **README 重构**：收敛为能力总览与索引，修正过时描述（圆角、关闭动画、最大化按钮、富文本、`place()`）。
- **新增 docs/api-guide.md**：场景化 API 用法指南，按心智模型 → 窗口 → 控件 → 布局 → 事件 → 多窗口 → WebView2 → 弹窗 → 微代码 → 常见坑组织。
- **docs/protocol.md / python-api.md**：同步上述全部语义变更与新字段。

## 安装

```powershell
pip install https://github.com/UniieWinUI3/UniieWinUI3/releases/download/v1.0.1/uniiewinui3-1.0.1-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。
