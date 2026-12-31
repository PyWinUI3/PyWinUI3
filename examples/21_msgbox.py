# -*- coding: utf-8 -*-
"""对话框合集：消息框 / 系统字体框 / 输入框 / 剪贴板。运行：python examples/21_msgbox.py"""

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

    app = ui.App()
    win = ui.Window(app, title="对话框合集", width=520, height=340)
    col = ui.Column(win, padding=16, spacing=8)
    status = ui.Label(col, "结果会显示在这里", font_size=14)
    state = {"text": "UniieWinUI3"}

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
