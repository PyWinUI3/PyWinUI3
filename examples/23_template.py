# -*- coding: utf-8 -*-
"""控件模板：用 TNode 声明模板，宿主 C# 拆解展开，多次实例化复用。

运行：python examples/23_template.py

Python 侧只声明结构（TNode）并分配节点 id，真正的拆解、建节点、组装父子关系
全在宿主 C# 完成；实例化的子控件按局部 id 取代理 configure/bind。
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

    win = ui.Window(title="控件模板", width=560, height=420)
    col = ui.Column(win, padding=16, spacing=10)
    ui.Label(col, "模板由 Python 声明，宿主 C# 拆解展开：", font_size=14)

    # 声明模板：一张卡片 = BorderBox + 标题 + 副标题。
    # 局部 id（box/title/sub）只在模板内有效，实例化时映射到真实节点 id。
    card = ui.Template(
        "card",
        ui.TNode("box", "BorderBox", padding=10,
                 background="#F3F3F3", children=["title", "sub"]),
        ui.TNode("title", "Label", font_size=16, weight="semibold"),
        ui.TNode("sub", "Label", foreground="#888"),
    )

    # 实例化两次，各自的 props 覆盖不同。node(局部id) 取子控件做后续操作。
    a = card.instantiate(col, props={
        "title": {"text": "第一张卡片"},
        "sub": {"text": "模板复用示例"},
    })
    b = card.instantiate(col, props={
        "title": {"text": "第二张卡片"},
        "sub": {"text": "同一模板，不同数据"},
    })

    # 拿到代理后照常 configure
    b.node("sub").configure(foreground="#0F6CBD")

    def change() -> None:
        a.configure("title", text="我改了第一张的标题")

    ui.Button(col, "改第一张标题", command=change, width=160)
    win.mainloop()


if __name__ == "__main__":
    if relaunch_with_pythonw():
        sys.exit(0)
    main()
