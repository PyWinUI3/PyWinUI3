# UniieWinUI3 v1.0.6 修改说明

本版本把 PyPI 分发拆成「Python 代码 + 宿主单独下载」，同时保留 GitHub Release 的含宿主完整 wheel 供离线一步安装。宿主编译 0 错误 0 警告。

## PyPI 包不再包含宿主 exe

- `pip install uniiewinui3` 现在只装 Python 代码（几十 KB），不再把 140+ MB 的宿主打进 wheel；wheel 仍保留 `win_amd64` / `win_arm64` 平台标签，让非 Windows 在 pip 安装阶段就被拒绝。
- 新增 **`uniiewinui3.install_host()`**：按当前版本与 CPU 架构从 GitHub Release 下载 `UniieWinUI3.Host-<版本>-win-<x64|arm64>.zip`，校验 `.sha256` 后解压到 `%LOCALAPPDATA%\UniieWinUI3\Host\<版本>\<架构>\`。
- **注册表标记**：`HKCU\Software\UniieWinUI3\HostInstalled` 在宿主安装成功后写为 `1`；`import uniiewinui3` 时若该值不为 `1`，会输出安装提示（不会中断导入）。
- 宿主定位改为包内部实现（`_locate_host()`，禁止外部调用）：查找顺序为环境变量 `UNIIEWINUI3_HOST` → 宿主缓存目录 → 包内 `runtime/`（兼容本地开发 / 完整 wheel）→ 源码树构建产物；找不到时提示运行 `python -c "import uniiewinui3; uniiewinui3.install_host()"`。
- 支持环境变量 `UNIIEWINUI3_MIRROR` 指定镜像基址（镜像失败自动回退 GitHub Release），`install_host(url=..., force=True, version=...)` 可手动指定 zip 或重装。

## GitHub Release 仍保留完整 wheel

- Release 同时发布三种资产（x64 / ARM64 各一份）：
  - `uniiewinui3-1.0.6-py3-none-win_amd64.whl`：**含宿主**的完整 wheel，离线一条 `pip install` 即可，无需再运行 `install_host()`；
  - `UniieWinUI3.Host-1.0.6-win-x64.zip` 与 `.sha256`：供 `install_host()` 下载的宿主包；
  - PyPI 上同名 wheel **不含宿主**，注意区分来源。
- CI 的 `build_wheel.ps1` / `build_full_wheel.ps1` / `package_host.ps1` / `verify_wheel.py` 分别构建并校验三种产物：PyPI wheel 不得含 exe，完整 wheel 与宿主 zip 的 PE 架构必须与平台标签一致，宿主 zip 的 sha256 必须校验通过。
- `publish-pypi` job 只上传 PyPI wheel（不含宿主 zip 与完整 wheel）。

## 本地化（L10n）与注释清理

- 统一词条表 `i18n/strings.json`（358 条）由 `tools/gen_l10n.py` 生成 Python 的 `l10n_catalog.py` 与 C# 的 `L10n.Catalog.cs`，支持简体中文 `zh-CN`、繁体中文（中国香港）`zh-HK`、繁体中文（中国台湾）`zh-TW`、美式英语 `en-US`、英式英语 `en-GB` 五种语言；语言通过 `hello.lang` 或环境变量 `UNIIEWINUI3_LANG` 切换，识别不到或词条缺失时回退 `en-US`（英文通用性更高）。
- 宿主与 Python 包中所有面向用户的字符串（加载提示、错误与告警、对话框、安装提示）已接入 `L.Get` / `L.Fmt` / `tr`；保留 Python 零第三方依赖。
- 删除全部 `<summary>` XML 折叠块、分隔块与元注释，只保留简短功能描述。

## 安装

```powershell
# PyPI（推荐，下载宿主单独执行）
pip install uniiewinui3
python -c "import uniiewinui3; uniiewinui3.install_host()"
```

或从 GitHub Release 直接安装含宿主的完整 wheel：

```powershell
pip install https://github.com/UniieWinUI3/UniieWinUI3/releases/download/v1.0.6/uniiewinui3-1.0.6-py3-none-win_amd64.whl
```

ARM64 设备把 `win_amd64` 换成 `win_arm64`。
