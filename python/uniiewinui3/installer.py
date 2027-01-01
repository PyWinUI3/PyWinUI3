"""宿主安装器：从 GitHub Release 下载并校验 UniieWinUI3.Host.exe。

PyPI 上的 ``uniiewinui3`` 只有 Python 代码；渲染界面用的宿主 exe 按架构单独发布在
GitHub Release 里。首次使用（或换架构 / 清缓存）后执行::

    python -c "import uniiewinui3; uniiewinui3.install_host()"

脚本会按当前版本与 CPU 架构下载 ``UniieWinUI3.Host-<版本>-win-<架构>.zip``，
校验 release 里的 ``.sha256`` 后解压到::

    %LOCALAPPDATA%\\UniieWinUI3\\Host\\<版本>\\<x64|arm64>\\

``transport._locate_host()`` 会自动从这里找到宿主（内部函数，外部不要调用）。
"""

from __future__ import annotations

import hashlib
import os
import platform
import shutil
import sys
import tempfile
import urllib.error
import urllib.request
import zipfile
from pathlib import Path

from .l10n import tr

GITHUB_REPO = "UniieWinUI3/UniieWinUI3"
HOST_EXE_NAME = "UniieWinUI3.Host.exe"
MIRROR_ENV = "UNIIEWINUI3_MIRROR"
_CHUNK = 1 << 20

REG_PATH = r"Software\UniieWinUI3"
REG_VALUE = "HostInstalled"
INSTALL_COMMAND = 'python -c "import uniiewinui3; uniiewinui3.install_host()"'

def _set_installed_flag(value: int = 1) -> None:
    if sys.platform != "win32":
        return
    try:
        import winreg

        with winreg.CreateKeyEx(
            winreg.HKEY_CURRENT_USER, REG_PATH, 0, winreg.KEY_SET_VALUE
        ) as key:
            winreg.SetValueEx(key, REG_VALUE, 0, winreg.REG_DWORD, int(value))
    except OSError:
        pass

def is_host_installed() -> bool:
    """注册表标记：是否执行过 install_host（安装成功后置 1）。"""
    if sys.platform != "win32":
        return False
    try:
        import winreg

        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, REG_PATH) as key:
            value, _ = winreg.QueryValueEx(key, REG_VALUE)
            return int(value) == 1
    except (OSError, ValueError):
        return False

def announce_if_missing() -> None:
    """import uniiewinui3 时调用：注册表标记不为 1 就输出安装提示。"""
    if sys.platform != "win32":
        return
    if is_host_installed():
        return
    print(
        tr("[uniiewinui3] 尚未安装宿主（UniieWinUI3.Host.exe）。\n"
           "  请运行以下命令从 GitHub Release 下载并安装宿主：\n  {cmd}").format(cmd=INSTALL_COMMAND),
        flush=True,
    )

def _package_version() -> str:
    from . import __version__

    return __version__

def host_arch() -> str:
    """当前 CPU 架构对应的宿主包前缀：x64 / arm64。"""
    machine = (platform.machine() or "").lower()
    if machine in ("arm64", "aarch64"):
        return "arm64"
    if machine in ("amd64", "x86_64", "x64"):
        return "x64"
    raise RuntimeError(tr("不支持的 CPU 架构：{v0}（仅支持 x64 / ARM64）", v0=machine or '(未知)'))

def host_cache_root(version: str | None = None) -> Path:
    base = os.environ.get("LOCALAPPDATA") or (Path.home() / "AppData" / "Local")
    return Path(base) / "UniieWinUI3" / "Host" / (version or _package_version())

def cached_host(version: str | None = None, arch: str | None = None) -> Path:
    """已下载宿主 exe 的缓存路径（不保证文件存在）。"""
    return host_cache_root(version) / (arch or host_arch()) / HOST_EXE_NAME

def host_asset_name(version: str, arch: str) -> str:
    return f"UniieWinUI3.Host-{version}-win-{arch}.zip"

def host_release_url(version: str, arch: str) -> str:
    return (
        f"https://github.com/{GITHUB_REPO}/releases/download/"
        f"v{version}/{host_asset_name(version, arch)}"
    )

def _download(url: str, dest: Path) -> None:
    print(tr("[uniiewinui3] 下载 {v0}", v0=url))
    req = urllib.request.Request(url, headers={"User-Agent": "uniiewinui3-installer"})
    with urllib.request.urlopen(req, timeout=60) as resp, open(dest, "wb") as fh:
        total = int(resp.headers.get("Content-Length") or 0)
        done = 0
        last_print = -1
        while True:
            chunk = resp.read(_CHUNK)
            if not chunk:
                break
            fh.write(chunk)
            done += len(chunk)
            if total:
                pct = done * 100 // total
                if pct != last_print and pct % 5 == 0:
                    print(f"[uniiewinui3] {pct}% ({done / (1024 * 1024):.1f}/{total / (1024 * 1024):.1f} MB)")
                    last_print = pct
    print(tr("[uniiewinui3] 下载完成：{v0:.1f} MB", v0=dest.stat().st_size / (1024 * 1024)))

def _sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(_CHUNK), b""):
            digest.update(chunk)
    return digest.hexdigest()

def _fetch_expected_sha256(url: str) -> str | None:
    """下载 ``<zip>.sha256``；拿不到返回 None（例如镜像站没同步校验文件）。"""
    try:
        req = urllib.request.Request(
            url + ".sha256", headers={"User-Agent": "uniiewinui3-installer"}
        )
        with urllib.request.urlopen(req, timeout=30) as resp:
            text = resp.read().decode("utf-8", "replace").strip()
    except (urllib.error.URLError, OSError):
        return None
    token = text.split()[0] if text else ""
    return token.lower() if len(token) == 64 else None

def _candidate_urls(version: str, arch: str, explicit_url: str | None) -> list[str]:
    if explicit_url:
        return [explicit_url]
    name = host_asset_name(version, arch)
    urls: list[str] = []
    mirror = os.environ.get(MIRROR_ENV, "").strip()
    if mirror:
        urls.append(mirror.rstrip("/") + "/" + name)
    urls.append(host_release_url(version, arch))
    return urls

def install_host(
    *,
    version: str | None = None,
    force: bool = False,
    url: str | None = None,
) -> Path:
    """下载并安装当前版本、当前架构的宿主，返回宿主 exe 路径。

    已存在且未指定 ``force=True`` 时直接返回已有路径。可用环境变量
    ``UNIIEWINUI3_MIRROR`` 指定镜像基址（放的是与 Release 同名的 zip 文件），
    镜像失败会自动回退到 GitHub Release；也可传 ``url`` 直接指定 zip 地址。
    """
    if sys.platform != "win32":
        raise RuntimeError(tr("UniieWinUI3 宿主只支持 Windows"))

    ver = version or _package_version()
    arch = host_arch()
    exe_path = cached_host(ver, arch)
    if exe_path.is_file() and not force:
        print(tr("[uniiewinui3] 宿主已存在：{v0}", v0=exe_path))
        return exe_path

    errors: list[str] = []
    for source in _candidate_urls(ver, arch, url):
        tmp_dir = Path(tempfile.mkdtemp(prefix="uniiewinui3-host-"))
        zip_path = tmp_dir / host_asset_name(ver, arch)
        try:
            _download(source, zip_path)
            expected = _fetch_expected_sha256(source)
            actual = _sha256_of(zip_path)
            if expected is None:
                print(tr("[uniiewinui3] 警告：未取到 .sha256 校验文件，跳过完整性校验"))
            elif expected != actual:
                raise RuntimeError(
                    tr("sha256 校验失败：期望 {v0}，实际 {v1}", v0=expected, v1=actual)
                )
            else:
                print(tr("[uniiewinui3] sha256 校验通过"))

            extract_dir = tmp_dir / "extract"
            with zipfile.ZipFile(zip_path) as archive:
                archive.extractall(extract_dir)
            if not (extract_dir / HOST_EXE_NAME).is_file():
                raise RuntimeError(tr("压缩包里没有 {v0}", v0=HOST_EXE_NAME))

            exe_path.parent.mkdir(parents=True, exist_ok=True)
            if exe_path.parent.exists():
                shutil.rmtree(exe_path.parent, ignore_errors=True)
            shutil.move(str(extract_dir), str(exe_path.parent))
            _set_installed_flag(1)
            print(tr("[uniiewinui3] 宿主安装完成：{v0}", v0=exe_path))
            return exe_path
        except Exception as exc:
            errors.append(f"{source}: {exc}")
            print(tr("[uniiewinui3] 该源失败，尝试下一个：{v0}", v0=exc))
        finally:
            shutil.rmtree(tmp_dir, ignore_errors=True)

    detail = "\n  ".join(errors)
    raise RuntimeError(
        tr("宿主下载失败。\n  {v0}\n可手动从 GitHub Release 下载 {v1}，解压到 {v2}，或用环境变量 {v3} 指向镜像目录。", v0=detail, v1=host_asset_name(ver, arch), v2=exe_path.parent, v3=MIRROR_ENV)
    )
