# -*- coding: utf-8 -*-
"""自绘 WinUI 3 消息框：ui.messagebox(...)。运行：python examples/21_msgbox.py"""

from __future__ import annotations

import os
import subprocess
import sys

_GUARD_ENV = "PYWINUI_RELAUNCHED"


def is_running_as_pythonw() -> bool:
    return os.path.basename(sys.executable).lower().startswith("pythonw")


def find_pythonw() -> str | None:
    exe = os.path.basename(sys.executable)
    if exe.lower().startswith("python"):
        candidate = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
        if os.path.isfile(candidate):
            return candidate
    return None


def _build_child_args() -> list[str]:
    """子进程参数：脚本路径 + 原有参数（沿用 19_titlebar 的写法）。"""
    return [sys.argv[0], *sys.argv[1:]]


def relaunch_with_pythonw() -> bool:
    if sys.platform != "win32":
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
    env = os.environ.copy()
    env[_GUARD_ENV] = "1"
    # sys.argv[0] 是本脚本路径，必须保留——丢了它 pythonw 就没脚本可跑，直接退出。
    args = [pythonw, *_build_child_args()]
    subprocess.Popen(
        args, env=env,
        creationflags=subprocess.DETACHED_PROCESS | subprocess.CREATE_NO_WINDOW,
        stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    return True


def main() -> None:
    import pywinui3 as ui

    app = ui.App()
    win = ui.Window(app, title="msgbox 测试", width=460, height=200)
    col = ui.Column(win, padding=16, spacing=8)
    ui.Label(col, "点按钮弹出 WinUI 3 自绘消息框", font_size=14)

    def show() -> None:
        r = ui.messagebox("删除确认", "确定要删除这个文件吗？此操作无法撤销。", "yesno", "question")
        win.title = f"返回值: {r}"

    ui.Button(col, "弹出消息框", command=show, width=140)
    win.mainloop()


if __name__ == "__main__":
    if relaunch_with_pythonw():
        sys.exit(0)
    main()
