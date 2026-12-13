# -*- coding: utf-8 -*-
"""对话框合集：消息框 / 系统字体框 / 输入框 / 剪贴板。运行：python examples/21_msgbox.py"""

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
    win = ui.Window(app, title="对话框合集", width=520, height=340)
    col = ui.Column(win, padding=16, spacing=8)
    status = ui.Label(col, "结果会显示在这里", font_size=14)
    state = {"text": "PyWinUI3"}

    def say(text: str) -> None:
        state["text"] = text
        status.set_text(text)

    def show_msgbox() -> None:
        r = ui.messagebox("删除确认", "确定要删除这个文件吗？此操作无法撤销。", "yesno", "question")
        say(f"消息框: {r}")

    def pick_font() -> None:
        font = ui.font_dialog(family="Segoe UI", size=14)
        say(f"字体: {font}" if font else "字体: 取消")

    def ask_input() -> None:
        value = ui.input_dialog("重命名", "新名称")
        say(f"输入: {value!r}" if value is not None else "输入: 取消")

    def copy_text() -> None:
        ui.set_clipboard(state["text"])
        say("已写入剪贴板")

    def paste_text() -> None:
        say("剪贴板: " + ui.get_clipboard())

    ui.Button(col, "自绘消息框", command=show_msgbox, width=180)
    ui.Button(col, "系统字体对话框", command=pick_font, width=180)
    ui.Button(col, "自绘输入对话框", command=ask_input, width=180)
    ui.Button(col, "写入剪贴板", command=copy_text, width=180)
    ui.Button(col, "读取剪贴板", command=paste_text, width=180)
    win.mainloop()


if __name__ == "__main__":
    if relaunch_with_pythonw():
        sys.exit(0)
    main()
