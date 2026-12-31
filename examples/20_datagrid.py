# -*- coding: utf-8 -*-
"""DataGrid 表格：宿主自绘表格。

运行：
    python examples/20_datagrid.py

要点：
- ``columns`` 用字符串（表头=键）或 ``{"header", "key", "width"}`` 字典定义列。
- ``rows`` 是字典列表，键名对应列的 key；值转成字符串显示。
- ``grid.set_rows(...)`` 可在运行期替换全部行。
- 表格自带排序 / 列宽拖拽 / 单元格选择（宿主自绘能力）。
- ``editable=True`` 开启可编辑模式：双击单元格进入透明编辑框，Enter/失焦提交、
  Esc 取消，提交通过 ``on_cell_edit`` 回传行号/列键/新值。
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
    exe = os.path.basename(sys.executable or "").lower()
    return exe.startswith("pythonw")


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
                path = os.path.join(exe_dir, name)
                if os.path.isfile(path):
                    return path
    except OSError:
        pass
    return None


def _build_child_args(argv: list[str] | None) -> list[str] | None:
    if argv is not None:
        return list(argv)
    if sys.argv and sys.argv[0] and os.path.isfile(sys.argv[0]):
        return list(sys.argv)
    main_file = getattr(sys.modules.get("__main__"), "__file__", None)
    if main_file and os.path.isfile(main_file):
        return [main_file] + list(sys.argv[1:])
    return None


def relaunch_with_pythonw(argv: list[str] | None = None) -> bool:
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

    env = os.environ.copy()
    env[_GUARD_ENV] = "1"
    try:
        subprocess.Popen(
            [pythonw, *child_args],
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

    win = ui.Window(app, title="DataGrid 表格", width=680, height=420)

    col = ui.Column(win, padding=20, spacing=10)

    ui.Label(col, "DataGrid（宿主自绘）", font_size=20, weight="semibold")
    ui.Label(
        col,
        "表头可拖拽调宽、点击排序；单元格可选中，双击可编辑（Enter 提交 / Esc 取消）。下面按钮替换全部行。",
        font_size=12,
        foreground="#8A8A8A",
    )

    columns = [
        "姓名",
        {"header": "城市", "key": "city", "width": 140},
        {"header": "年龄", "key": "age", "width": 90},
    ]
    rows_a = [
        {"姓名": "张三", "city": "北京", "age": "28"},
        {"姓名": "李四", "city": "上海", "age": "34"},
        {"姓名": "王五", "city": "广州", "age": "25"},
    ]
    rows_b = [
        {"姓名": "赵六", "city": "深圳", "age": "41"},
        {"姓名": "钱七", "city": "杭州", "age": "30"},
    ]

    grid = ui.DataGrid(col, columns=columns, rows=rows_a, height=240, editable=True)
    edit_label = ui.Label(col, "编辑事件：双击单元格试试", font_size=12, foreground="#0078D4")

    def on_cell_edit(e) -> None:
        d = e.data
        edit_label.configure(
            text=f"第 {d['row']} 行 {d['key']}：{d['oldValue']} → {d['value']}")

    state = {"a": True}

    def toggle_rows() -> None:
        state["a"] = not state["a"]
        grid.set_rows(rows_a if state["a"] else rows_b)
        btn.configure(text="切换到 A 组数据" if not state["a"] else "切换到 B 组数据")

    btn = ui.Button(col, "切换到 B 组数据", command=toggle_rows, width=150)

    def show_selection() -> None:
        cells = grid.selected_cells
        items = grid.selected_items
        status.configure(text=f"选中 {len(cells)} 格：{cells}  行数据：{items}")

    def select_first_row() -> None:
        grid.set_selected_cells([(0, c) for c in range(len(columns))])

    status = ui.Label(col, "单击 / Shift+单击 / 拖动框选单元格", font_size=12)

    row = ui.Row(col, spacing=8)
    ui.Button(row, "显示选中", command=show_selection, width=110)
    ui.Button(row, "选中首行", command=select_first_row, width=110)
    grid.on_cell_edit(on_cell_edit)
    ui.Button(row, "清空选中", command=grid.clear_selection, width=110)

    win.mainloop()


if __name__ == "__main__":
    if relaunch_with_pythonw():
        sys.exit(0)
    main()
