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

# ---- pythonw 自重启：隐藏黑色控制台窗口（原样抄录）----
_GUARD_ENV = "PYTHONW_RELAUNCHED"
_DETACHED_PROCESS = 0x00000008
_CREATE_NO_WINDOW = 0x08000000


def is_running_as_pythonw() -> bool:
    if not sys.platform.startswith("win"):
        return True
    return os.path.basename(sys.executable or "").lower().startswith("pythonw")


def find_pythonw() -> str | None:
    if not sys.executable:
        return None
    exe_dir = os.path.dirname(os.path.abspath(sys.executable))
    candidate = os.path.join(exe_dir, "pythonw.exe")
    if os.path.isfile(candidate):
        return candidate
    try:
        for name in os.listdir(exe_dir):
            if name.lower() == "pythonw.exe":
                return os.path.join(exe_dir, name)
    except OSError:
        pass
    return None


def relaunch_with_pythonw() -> bool:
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
    if not (sys.argv and sys.argv[0] and os.path.isfile(sys.argv[0])):
        return False
    env = os.environ.copy()
    env[_GUARD_ENV] = "1"
    try:
        subprocess.Popen(
            [pythonw, *sys.argv],
            cwd=os.getcwd(), env=env, close_fds=True,
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=_DETACHED_PROCESS | _CREATE_NO_WINDOW,
        )
    except OSError:
        return False
    return True


def main() -> None:
    import pywinui3 as ui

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
