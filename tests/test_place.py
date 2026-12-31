"""vm_place 绝对定位容器：类型、参数翻译、父容器校验、嵌套。

不构造真实控件（需要宿主进程），用只记录消息的假 Host 验证「Python 侧
有没有把 place() 的参数按协议要求翻译成属性下发」。真正的坐标计算在
宿主 C# 的 VmPlacePanel.ArrangeOverride。
"""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python"))

import uniiewinui3 as ui  # noqa: E402


class FakeHost:
    def __init__(self) -> None:
        self.sent: list[dict] = []

    def send(self, message: dict) -> None:
        self.sent.append(message)


class TestPlace(unittest.TestCase):
    def setUp(self) -> None:
        self.app = ui.App()
        self.host = FakeHost()
        self.app._host = self.host  # type: ignore[assignment]
        self.app._rendered = True
        self.win = ui.Window(self.app, title="test", width=400, height=300)

    def tearDown(self) -> None:
        self.app._host = None
        self.app._timers.clear()

    def reset(self) -> None:
        """清掉构造控件时挂起的 patch，并让后续断言只看 place 的那条。"""
        self.app._flush_patches()
        self.host.sent.clear()

    def last_props(self) -> dict:
        self.app._flush_patches()
        msg = self.host.sent[-1]
        return msg["ops"][0]["props"]

    def test_vm_place_type_and_export(self):
        self.assertEqual(ui.VMPlace._type, "VMPlace")
        self.assertIn("VMPlace", ui.__all__)

    def test_place_translates_absolute_params(self):
        stage = ui.VMPlace(self.win, width=800, height=600)
        btn = ui.Button(stage, "ok", width=100, height=36)
        self.reset()
        btn.place(x=20, y=30)
        p = self.last_props()
        self.assertEqual(p["x"], 20)
        self.assertEqual(p["y"], 30)
        self.assertEqual(p["relX"], 0)
        self.assertEqual(p["relY"], 0)
        self.assertEqual(p["anchor"], "nw")

    def test_place_translates_relative_params(self):
        stage = ui.VMPlace(self.win, width=800, height=600)
        btn = ui.Button(stage, "ok")
        self.reset()
        btn.place(relx=0.5, rely=0.5, relwidth=0.25, relheight=0.1, anchor="center")
        p = self.last_props()
        self.assertEqual(p["relX"], 0.5)
        self.assertEqual(p["relY"], 0.5)
        self.assertEqual(p["relWidth"], 0.25)
        self.assertEqual(p["relHeight"], 0.1)
        self.assertEqual(p["anchor"], "center")

    def test_place_explicit_size_when_given(self):
        stage = ui.VMPlace(self.win, width=800, height=600)
        btn = ui.Button(stage, "ok")
        self.reset()
        btn.place(x=5, y=5, width=120, height=40)
        p = self.last_props()
        self.assertEqual(p["width"], 120)
        self.assertEqual(p["height"], 40)
        self.assertNotIn("relWidth", p)
        self.assertNotIn("relHeight", p)

    def test_place_requires_vm_place_parent(self):
        # 窗口根不是 VMPlace：最外层不能 place 自身
        with self.assertRaises(TypeError):
            ui.Button(self.win, "bad").place(x=1, y=2)
        # 普通容器也不行
        with self.assertRaises(TypeError):
            col = ui.Column(self.win)
            ui.Button(col, "bad").place(x=1, y=2)

    def test_nested_vm_place_can_place_itself(self):
        stage = ui.VMPlace(self.win, width=800, height=600)
        inner = ui.VMPlace(stage, width=200, height=150)
        self.reset()
        inner.place(relx=1, rely=1, anchor="se")
        p = self.last_props()
        self.assertEqual(p["relX"], 1)
        self.assertEqual(p["relY"], 1)
        self.assertEqual(p["anchor"], "se")

    def test_place_returns_self(self):
        stage = ui.VMPlace(self.win, width=800, height=600)
        btn = ui.Button(stage, "ok")
        self.assertIs(btn.place(x=1, y=2), btn)


if __name__ == "__main__":
    unittest.main()
