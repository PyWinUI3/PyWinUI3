# -*- coding: utf-8 -*-
"""VMPlace 绝对定位：x/y、relx/rely、anchor 与嵌套。

运行：python examples/22_vm_place.py

place() 只把参数下发给宿主，坐标由 C# 端 VmPlacePanel 按容器实际尺寸算出；
窗口缩放时子控件会跟着重新布局，Python 端不参与任何坐标计算。
父容器必须是 VMPlace（窗口根不是，最外层用 pack() 或尺寸属性定位）。
"""

from __future__ import annotations

import os
import subprocess
import sys

# ---- pythonw 自重启：隐藏黑色控制台窗口（原样抄录 ensure_pythonw.py）----
_GUARD_ENV = "PYTHONW_RELAUNCHED"
_DETACHED_PROCESS = 0x00000008
_CREATE_NO_WINDOW = 0x08000000


def is_running_as_pythonw() -> bool:
    """当前解释器是否是 pythonw(.exe)。非 Windows 平台恒为 True。"""
    if not sys.platform.startswith("win"):
        return True
    exe = os.path.basename(sys.executable or "").lower()
    return exe.startswith("pythonw")


def find_pythonw() -> str | None:
    """在 sys.executable 同目录下找 pythonw.exe。找不到返回 None。"""
    if not sys.executable:
        return None
    exe_dir = os.path.dirname(os.path.abspath(sys.executable))
    candidate = os.path.join(exe_dir, "pythonw.exe")
    if os.path.isfile(candidate):
        return candidate
    try:
        for name in os.listdir(exe_dir):
            if name.lower() == "pythonw.exe":
                path = os.path.join(exe_dir, name)
                if os.path.isfile(path):
                    return path
    except OSError:
        pass
    return None


def _build_child_args(argv: list[str] | None) -> list[str] | None:
    """构造传给 pythonw 的参数（不含解释器路径）。拿不到脚本路径就返回 None。"""
    if argv is not None:
        return list(argv)
    if sys.argv and sys.argv[0] and os.path.isfile(sys.argv[0]):
        return list(sys.argv)
    main_file = getattr(sys.modules.get("__main__"), "__file__", None)
    if main_file and os.path.isfile(main_file):
        return [main_file] + list(sys.argv[1:])
    return None


def relaunch_with_pythonw(argv: list[str] | None = None) -> bool:
    """若当前不是 pythonw 运行，就拉起 pythonw 子进程并返回 True；否则返回 False。"""
    if not sys.platform.startswith("win"):
        return False
    if getattr(sys, "frozen", False):
        return False
    if os.environ.get(_GUARD_ENV) == "1":
        return False
    if is_running_as_pythonw():
        return False
    pythonw = find_pythonw()
    if not pythonw:
        return False
    child_args = _build_child_args(argv)
    if not child_args:
        return False
    cmd = [pythonw, *child_args]
    env = os.environ.copy()
    env[_GUARD_ENV] = "1"
    try:
        subprocess.Popen(
            cmd,
            cwd=os.getcwd(),
            env=env,
            close_fds=True,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=_DETACHED_PROCESS | _CREATE_NO_WINDOW,
        )
    except OSError:
        return False
    return True


def main() -> None:
    import uniiewinui3 as ui

    win = ui.Window(title="VMPlace 绝对定位", width=900, height=560)

    # 最外层 VMPlace 放在窗口根里：用尺寸撑开，不对它自己调 place()
    stage = ui.VMPlace(win, width=860, height=460, background="#F3F3F3")

    # 绝对像素：距离容器左上 (40, 30)
    ui.Label(stage, "左上角 (40, 30)", width=180, height=32).place(x=40, y=30)

    # 相对定位 + 锚点：容器正中央
    ui.Label(
        stage, "正中央 (relx=.5, rely=.5, anchor=center)",
        width=320, height=36,
    ).place(relx=0.5, rely=0.5, anchor="center")

    # 右下角：rel=1 + se 锚点
    ui.Label(stage, "右下角", width=90, height=30).place(relx=1, rely=1, anchor="se")

    # 相对尺寸：宽度是容器的 40%，高度 40px
    ui.Button(stage, "相对宽度 40%").place(
        x=40, rely=1, relwidth=0.4, height=40, anchor="sw",
    )

    # 嵌套：内层 VMPlace 用 place 定位到外层右下角，内部再绝对定位
    inner = ui.VMPlace(stage, width=220, height=120, background="#DDEEFF")
    inner.place(relx=1, rely=0, anchor="ne")  # 外层右上角
    ui.Label(inner, "嵌套容器内部 (10, 10)", width=190, height=28).place(x=10, y=10)

    win.mainloop()


if __name__ == "__main__":
    if relaunch_with_pythonw():
        sys.exit(0)
    main()
