# UniieWinUI3 v1.0.3 修改说明

本版本新增 `VMPlace` 绝对定位容器与 tkinter 风格 `place()`，补齐系统字体对话框、自绘输入对话框与系统剪贴板 API，修正 `query("bounds")` 返回真实坐标。宿主编译 0 错误 0 警告。

## 绝对定位：VMPlace + place()

- **`ui.VMPlace`**：映射宿主新增的 `VmPlacePanel`（自定义 `Panel`，非普通 Canvas）。内部可做绝对定位，可嵌套进另一个 `VMPlace`；最外层 `VMPlace` 父为窗口根，用普通布局定位自身。
- **`Widget.place()`**：tkinter 风格参数 `x`/`y`（绝对像素）、`relx`/`rely`（相对容器宽高比例）、`width`/`height`、`relwidth`/`relheight`、`anchor`（九宫格对齐）。父容器必须是 `VMPlace`，否则抛 `TypeError`。
- **布局全在 C# 端**：`place()` 只把参数翻译成宿主属性，不做任何坐标计算。`VmPlacePanel.ArrangeOverride` 按容器实际尺寸算出位置与大小，容器缩放时由 WinUI 自动重新布局；属性 setter 调 `InvalidateArrange()`，运行期 patch 改坐标会立即重排。不是 Python 侧 hack。

## 对话框与剪贴板

- **`ui.font_dialog()`**：系统字体对话框（Win32 `ChooseFont`），以发起会话的窗口为 owner，返回 `{"family","size","bold","italic"}`，取消返回 `None`。修正好 `CHOOSEFONT` 结构布局（`nSizeMin`/`nSizeMax` 为 4 字节 `INT` 且 `nFontType` 后有对齐填充），避免 `lStructSize` 不匹配导致对话框直接返回取消。
- **`ui.input_dialog()`**：自绘输入对话框，骨架沿用消息框（标题栏 / Acrylic / 按钮区 / 主题跟随），内容区换成输入框。回车确定、Esc 取消，输入框自动全选；返回输入字符串，取消返回 `None`。
- **`ui.set_clipboard()` / `ui.get_clipboard()`**：系统剪贴板文本读写（Win32 CF_UNICODETEXT，占用时重试 8 次）。新增 `clipboard` 协议 op 与 `clipboardResult` 应答；`fontDialog` / `inputDialog` 同样走 id 配对应答。
- 示例 `examples/21_msgbox.py` 扩充为对话框合集：消息框、字体框、输入框、剪贴板读写。

## 其它修正

- **`query("bounds")`**：原来 x/y 写死 0，现用 `TransformToVisual` 返回相对窗口内容根的真实坐标，可用于验证 C# 端算出的位置。
- **DataGrid 文案**：docstring、要点与示例标题从「基于社区控件 WinUI.TableView / 社区控件原生能力」更正为「宿主自绘」。
- 示例数 21 → 22（新增 `22_vm_place.py`）。

## 安装

```powershell
pip install https://github.com/UniieWinUI3/UniieWinUI3/releases/download/v1.0.3/uniiewinui3-1.0.3-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。
