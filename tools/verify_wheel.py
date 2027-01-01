"""校验 wheel 的平台标签，以及宿主 zip 里的 exe 架构是否与期望平台一致。

为什么还要做：wheel 里只有 Python 代码（宿主 exe 由 install_host 从 GitHub Release
单独下载），但 wheel 仍带 win_amd64 / win_arm64 平台标签——标签是 retag_wheel.py
"手写"的，必须校验；同时宿主 zip 是按平台分开发布的，必须确认「标签写 arm64、
里面装的却是 x64 exe」这种贴错标签的错误不会发生。

校验内容：
1. wheel：文件名与 .dist-info/WHEEL 的 Tag 都是期望平台；且包里不含宿主 exe
   （宿主必须走 Release 下载，不能偷偷塞回 PyPI 包）；
2. 宿主 zip（传了 --host-zip 时）：根目录有 UniieWinUI3.Host.exe，PE 头
   Machine 字段与期望平台一致；同目录存在 .sha256 时顺带校验哈希。

用法：
    python tools/verify_wheel.py dist/uniiewinui3-*-win_amd64.whl --platform win_amd64 \
        --host-zip dist/UniieWinUI3.Host-*-win-x64.zip
    python tools/verify_wheel.py dist/uniiewinui3-*-win_arm64.whl --platform win_arm64 \
        --host-zip dist/UniieWinUI3.Host-*-win-arm64.zip
"""

from __future__ import annotations

import argparse
import hashlib
import struct
import sys
import zipfile
from pathlib import Path

# Windows runner 的 stdout 默认 cp1252，下面的中文提示会抛 UnicodeEncodeError。
# 强制 stdout/stderr 用 UTF-8（与 tests/smoke_*.py 同款处理）。
if sys.stdout.encoding and sys.stdout.encoding.lower() != "utf-8":
    sys.stdout.reconfigure(encoding="utf-8")
if sys.stderr.encoding and sys.stderr.encoding.lower() != "utf-8":
    sys.stderr.reconfigure(encoding="utf-8")

# PE COFF Machine 字段
IMAGE_FILE_MACHINE_AMD64 = 0x8664
IMAGE_FILE_MACHINE_ARM64 = 0xAA64
MACHINE_BY_TAG = {
    "win_amd64": IMAGE_FILE_MACHINE_AMD64,
    "win_arm64": IMAGE_FILE_MACHINE_ARM64,
}
TAG_BY_MACHINE = {v: k for k, v in MACHINE_BY_TAG.items()}

HOST_EXE = "UniieWinUI3.Host.exe"


def pe_machine(data: bytes) -> int:
    """从一个 PE 文件的字节里读出 COFF Machine 字段。"""
    if len(data) < 0x40 or data[:2] != b"MZ":
        raise ValueError("不是有效的 PE 文件（缺 MZ 头）")
    (pe_offset,) = struct.unpack_from("<I", data, 0x3C)
    if pe_offset + 6 > len(data) or data[pe_offset : pe_offset + 4] != b"PE\0\0":
        raise ValueError("不是有效的 PE 文件（缺 PE\\0\\0 签名）")
    (machine,) = struct.unpack_from("<H", data, pe_offset + 4)
    return machine


def verify(wheel_path: Path, platform_tag: str, expect_host_in_wheel: bool = False) -> list[str]:
    """校验 wheel；返回问题列表，空列表表示通过。"""
    problems: list[str] = []

    if not wheel_path.is_file():
        return [f"找不到 wheel：{wheel_path}"]

    # ---- 1. 文件名标签 ----
    if f"-{platform_tag}.whl" not in wheel_path.name:
        problems.append(
            f"文件名平台标签不符：{wheel_path.name}（期望含 -{platform_tag}.whl）"
        )

    try:
        with zipfile.ZipFile(wheel_path) as archive:
            names = archive.namelist()

            # ---- 2. WHEEL 元数据标签 ----
            wheel_meta = next(
                (n for n in names if n.endswith(".dist-info/WHEEL")), None
            )
            if wheel_meta is None:
                problems.append("wheel 里没有 .dist-info/WHEEL")
            else:
                meta = archive.read(wheel_meta).decode("utf-8", "replace")
                tags = [ln[5:] for ln in meta.splitlines() if ln.startswith("Tag: ")]
                if not any(t.endswith(f"-{platform_tag}") for t in tags):
                    problems.append(
                        f"WHEEL 元数据 Tag 不含 {platform_tag}：{tags}"
                    )
                if "Root-Is-Purelib: false" not in meta:
                    problems.append("WHEEL 元数据 Root-Is-Purelib 应为 false（平台标签包）")

            # ---- 3. wheel 是否含宿主 exe ----
            exe_entries = [n for n in names if n.endswith("/" + HOST_EXE) or n == HOST_EXE]
            if not expect_host_in_wheel:
                if exe_entries:
                    problems.append(
                        f"PyPI wheel 里不应包含宿主 exe（宿主走 GitHub Release 单独下载）：{exe_entries[:3]}"
                    )
                runtime_entries = [n for n in names if "/runtime/" in n and n.endswith(".exe")]
                if runtime_entries:
                    problems.append(f"PyPI wheel 里残留 runtime 可执行文件：{runtime_entries[:3]}")
            else:
                # GitHub Release 的完整 wheel：exe 必须存在且 PE 架构与平台标签一致
                if not exe_entries:
                    problems.append(f"完整 wheel 里没有 {HOST_EXE}")
                for exe_entry in exe_entries:
                    try:
                        machine = pe_machine(archive.read(exe_entry))
                    except ValueError as exc:
                        problems.append(f"{exe_entry}: {exc}")
                        continue
                    actual_tag = TAG_BY_MACHINE.get(machine)
                    expected = MACHINE_BY_TAG[platform_tag]
                    print(
                        f"[verify] {exe_entry}: PE Machine=0x{machine:04X} "
                        f"({actual_tag or 'unknown'})"
                    )
                    if machine != expected:
                        problems.append(
                            f"{exe_entry} 架构错误：Machine=0x{machine:04X} "
                            f"({actual_tag or 'unknown'})，期望 {platform_tag} "
                            f"(0x{expected:04X})"
                        )
    except zipfile.BadZipFile:
        problems.append(f"不是有效的 wheel（zip 损坏）：{wheel_path}")

    return problems


def verify_host_zip(host_zip: Path, platform_tag: str) -> list[str]:
    """校验宿主 zip 的 exe 架构与 .sha256；返回问题列表，空列表表示通过。"""
    problems: list[str] = []
    if not host_zip.is_file():
        return [f"找不到宿主 zip：{host_zip}"]

    try:
        with zipfile.ZipFile(host_zip) as archive:
            names = archive.namelist()
            exe_entry = HOST_EXE if HOST_EXE in names else next(
                (n for n in names if n.endswith("/" + HOST_EXE)), None
            )
            if exe_entry is None:
                problems.append(f"宿主 zip 里没有 {HOST_EXE}")
            else:
                machine = pe_machine(archive.read(exe_entry))
                actual_tag = TAG_BY_MACHINE.get(machine)
                expected = MACHINE_BY_TAG[platform_tag]
                print(
                    f"[verify] {host_zip.name}:{exe_entry} PE Machine=0x{machine:04X} "
                    f"({actual_tag or 'unknown'})"
                )
                if machine != expected:
                    problems.append(
                        f"宿主 exe 架构错误：Machine=0x{machine:04X} "
                        f"({actual_tag or 'unknown'})，期望 {platform_tag} "
                        f"(0x{expected:04X})"
                    )
    except zipfile.BadZipFile:
        problems.append(f"不是有效的 zip（损坏）：{host_zip}")
        return problems

    sha_path = host_zip.with_name(host_zip.name + ".sha256")
    if not sha_path.is_file():
        problems.append(f"缺少校验文件：{sha_path.name}")
    else:
        text = sha_path.read_text(encoding="utf-8").strip()
        expected_hash = text.split()[0] if text else ""
        digest = hashlib.sha256(host_zip.read_bytes()).hexdigest()
        if digest != expected_hash:
            problems.append(
                f"宿主 zip 的 sha256 不符：期望 {expected_hash}，实际 {digest}"
            )
        else:
            print(f"[verify] {host_zip.name}: sha256 OK")

    return problems


def main() -> int:
    parser = argparse.ArgumentParser(description="校验 wheel 标签与宿主 zip 架构一致")
    parser.add_argument("wheel", type=Path)
    parser.add_argument(
        "--platform", required=True, choices=sorted(MACHINE_BY_TAG), help="期望平台标签"
    )
    parser.add_argument("--host-zip", type=Path, default=None, help="同时校验宿主 zip")
    parser.add_argument(
        "--expect-host-in-wheel", action="store_true",
        help="校验 GitHub Release 完整 wheel（要求内含宿主 exe 且架构正确）",
    )
    args = parser.parse_args()

    problems = verify(args.wheel, args.platform, args.expect_host_in_wheel)
    if args.host_zip is not None:
        problems += verify_host_zip(args.host_zip, args.platform)

    if problems:
        for p in problems:
            print(f"[verify] FAIL: {p}", file=sys.stderr)
        return 1

    kind = "完整 wheel" if args.expect_host_in_wheel else "PyPI wheel（不含宿主）"
    print(f"[verify] OK: {args.wheel.name} {kind} 校验通过（{args.platform}）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
