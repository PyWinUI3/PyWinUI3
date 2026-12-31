# UniieWinUI3 v1.0.5 修改说明

本版本补齐 `RelativePanel` 附加属性、新增 `.pui` 界面文件导入、DataGrid 可编辑模式，并修复一批属性应用与事件告警问题。宿主编译 0 错误 0 警告。

## 更名：PyWinUI3 → UniieWinUI3

- PyPI 发行名与导入包统一更名为 **`uniiewinui3`**：`import uniiewinui3 as ui`，安装 `pip install uniiewinui3`（此前的 `pywinui3` 发行名被他人占用）。
- 宿主程序集/命名空间更名为 `UniieWinUI3.Host`（`UniieWinUI3.Host.exe`），协议 `HostId` 为 `UniieWinUI3.Host/1.0.5`，`CLIENT_ID` 为 `uniiewinui3/1.0.5`；`hello` 的 client 前缀与单测同步更新。
- 环境变量改名：`PYWINUI3_HOST` → `UNIIEWINUI3_HOST`、`PYWINUI3_TRACE` → `UNIIEWINUI3_TRACE`、`PYWINUI3_WEBVIEW2_FALLBACK` → `UNIIEWINUI3_WEBVIEW2_FALLBACK`、示例里的 `PYWINUI3_DEMO_AUTOQUIT` / `PYWINUI3_SHOWCASE_START` 一并改名。
- 仓库地址与 GitHub Release 链接同步更名为 `github.com/UniieWinUI3/UniieWinUI3`（加速站域名保持 `pywinui3.cc.cd`），wheel 文件名变为 `uniiewinui3-1.0.5-py3-none-win_amd64.whl`。

## DataGrid 可编辑模式

- **`editable=True`**（或运行期 `grid.editable = True`）开启编辑：双击单元格清空选中，并在原格内放一个透明编辑框，文本为原值、自动全选；文字位置/行高与标题栏搜索框同一套对齐算法，和原文本完全重合。
- **提交**：按 Enter 或失焦提交并变回文本，写回行数据；文本未变化时不改数据、不发事件。**Esc 取消**，恢复原文。
- **`cellEdit` 事件**：`grid.on_cell_edit(handler)` 绑定时先同步 Python 侧行缓存，`e.data` 含 `row`（源行号）/ `col` / `key` / `value`（新值）/ `oldValue`。
- 示例 `examples/20_datagrid.py` 已同步演示。

## `.pui` 界面文件导入

- 新增协议消息 `importPui` / 回执 `puiImported`：Python 只下发 `.pui` 的绝对路径，不读也不解析文件；宿主自己读取并按 `render` 的结构渲染。
- `.pui` 就是一份 `render` 主体（`window` / `root` / `nodes`，`rev` 与 `session` 可省略），可带顶层 `callbacks` 声明回调名。
- Python 侧 `ui.App.import_pui(path)` / `bind_pui(name, fn)`：按名挂接回调，与 `callbacks` 双向核对，少挂或多挂都会告警；导入后建代理同步控件树，可继续用 `patch` 增量更新。
- 示例文件 `examples/hello.pui`，协议细节见 `docs/protocol.md`。

## RelativePanel 附加属性

- 补齐 16 个附加定位属性：6 个 `align*WithPanel` 布尔开关 + 10 个兄弟节点引用（`above` / `below` / `leftOf` / `rightOf` 与 `align*With`）。
- 引用在整棵树组装完成后统一解析，支持前向引用；目标必须同属一个 `RelativePanel`，否则告警跳过。Python 侧直接传 Widget 对象即可。

## 修复与容错

- **`moreMenuClick` 等标题栏事件**加入事件白名单，不再误报「未知事件」。
- **外边距 / 内边距 / 圆角**：`ValueParsers` 支持字符串写法（`"12"`、`"12,8"`、`"12,8,4,8"`），属性表传字符串也能生效。
- **`patch` 清除属性**：`set` 里值为 `null` 时按依赖属性 `ClearValue` 回默认值（`text` 类转空串），清空属性不再残留旧值。
- C# 单测版本号断言继续从 `python/pyproject.toml` 读取。

## 安装

```powershell
pip install https://github.com/UniieWinUI3/UniieWinUI3/releases/download/v1.0.5/uniiewinui3-1.0.5-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。
