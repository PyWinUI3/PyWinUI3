"""把宿主目录注入一个已构建好的 wheel，产出 GitHub Release 用的完整 wheel。

PyPI wheel 严格不含宿主；完整 wheel 只是在同名 wheel 的基础上追加
``uniiewinui3/runtime/UniieWinUI3.Host/`` 并重算 RECORD，构建流程与
PyPI wheel 完全一致，不会出现「两套打包配置漂移」。

用法：
    python tools/add_host_to_wheel.py dist/release/uniiewinui3-1.0.6-py3-none-win_amd64.whl \
        python/uniiewinui3/runtime/UniieWinUI3.Host
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import sys
import zipfile
from pathlib import Path

if sys.stdout.encoding and sys.stdout.encoding.lower() != "utf-8":
    sys.stdout.reconfigure(encoding="utf-8")

RUNTIME_PREFIX = "uniiewinui3/runtime/UniieWinUI3.Host/"


def record_hash(data: bytes) -> str:
    return "sha256=" + base64.urlsafe_b64encode(hashlib.sha256(data).digest()).decode().rstrip("=")


def inject_host(wheel_path: Path, host_dir: Path) -> None:
    if not wheel_path.is_file():
        raise SystemExit(f"找不到 wheel：{wheel_path}")
    exe = host_dir / "UniieWinUI3.Host.exe"
    if not exe.is_file():
        raise SystemExit(f"宿主目录里没有 UniieWinUI3.Host.exe：{host_dir}")

    with zipfile.ZipFile(wheel_path) as archive:
        entries = {
            name: archive.read(name)
            for name in archive.namelist()
            if not name.startswith(RUNTIME_PREFIX)
        }

    for path in sorted(host_dir.rglob("*")):
        if not path.is_file():
            continue
        arcname = RUNTIME_PREFIX + path.relative_to(host_dir).as_posix()
        entries[arcname] = path.read_bytes()

    record_name = next((n for n in entries if n.endswith(".dist-info/RECORD")), None)
    if record_name is None:
        raise SystemExit("wheel 里没有 .dist-info/RECORD")

    record_lines = []
    for name, data in entries.items():
        if name == record_name:
            continue
        record_lines.append(f"{name},{record_hash(data)},{len(data)}")
    record_lines.append(f"{record_name},,")
    entries[record_name] = ("\n".join(record_lines) + "\n").encode("utf-8")

    with zipfile.ZipFile(wheel_path, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, data in entries.items():
            archive.writestr(name, data)

    print(f"[full-wheel] 已注入宿主：{wheel_path.name}（{len(entries) - 1} 个文件）")


def main() -> int:
    parser = argparse.ArgumentParser(description="向 wheel 注入宿主目录并重算 RECORD")
    parser.add_argument("wheel", type=Path)
    parser.add_argument("host_dir", type=Path)
    args = parser.parse_args()
    inject_host(args.wheel, args.host_dir)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
