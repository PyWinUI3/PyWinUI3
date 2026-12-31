# UniieWinUI3 v1.0.4 修改说明

本版本把控件创建改为注册表机制，新增「控件模板」——Python 声明结构、宿主 C# 负责拆解展开并复用，支持在 `mainloop` 前按 tkinter 风格声明式实例化。宿主编译 0 错误 0 警告。

## 控件注册表

- 宿主的控件创建从一长串 `switch` 迁移到 `ControlRegistry`（type → factory）注册表，公开 `Register()`。新增控件只需注册一个工厂，不再改中央分支。

## 控件模板（Template）

- **`ui.TNode`**：声明模板里的一个节点（局部 `id`、控件类型、属性、`children`）。类型可直接传控件类或类型名字符串。
- **`ui.Template(name, *nodes, root=None)`**：一个模板 = 名字 + 节点集。自动推断根节点（唯一「不作为别人 child」的节点），id 查重、`children` 引用校验都在 Python 侧完成。
- **`Template.instantiate(master, props={...})`**：实例化并挂到 `master` 下，`props` 按局部 id 覆盖/补充属性。返回 `TemplateInstance`，用 `.node(局部id)` 取子控件代理做后续 `configure` / `bind`，`.configure(局部id, **kw)` 为便捷写法。
- **拆解全在 C#**：`templateDefine` 下发节点集，`templateInstance` 带局部→真实 id 映射下发；宿主 `TemplateRegistry.Expand()` 深拷贝模板、重映射 id/children/events、套用属性覆盖、按 `id_map` 建节点并组装父子，走的是和 render 完全相同的管线。Python 端不参与拆解。
- **声明式实例化**：`instantiate()` 可在 `mainloop` 之前调用（和其他控件一样的写法）。请求先排队，render 完成后由 App 按声明顺序统一展开并等回执；同一父容器下多个实例自动依次排布，不会叠在同一位置。运行期（宿主已渲染后）调用则立即同步展开。
- 示例 `examples/23_template.py`：一张卡片模板（BorderBox + 标题 + 副标题）实例化两次，各自属性不同，并演示运行期改标题。

## CI/CD：Release 内容改为按 note 自动填充

- 发版流程改造：推 `v*` tag 时，CI 从 tag 推导版本（`v1.0.4` → `1.0.4`），读取仓库里的 `docs/release-notes-<版本>.md` 作为 Release 正文，前面自动拼一行构建声明「本版本由 CI/CD 自动构建」。note 随代码一起打进 tag，正文永远和本次发布的代码对齐。
- 不再依赖 `--generate-notes` 从 commit 历史猜更新内容——那条路会把合入消息、无关提交都写进发行说明。找不到对应 note 时才回退到自动生成，保证老 tag / 漏写 note 也能发。
- 全程用 `--notes` 覆盖式写入：重推同名 tag 会同步最新的 note 与预发布标记，不会重复叠加构建声明。`rc`/`beta`/`alpha` 后缀自动标为预发布，纯 `vX.Y.Z` 标为正式版，避免 pip 用户误装测试版。

## 其它

- 示例 21 / 22 / 23 的 pythonw 自重启引导块统一为参考实现原样（`_build_child_args`、`find_pythonw` 的 `isfile` 检查、`close_fds`、防重复重启标记）。

## 安装

```powershell
pip install https://github.com/UniieWinUI3/UniieWinUI3/releases/download/v1.0.4/uniiewinui3-1.0.4-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。
