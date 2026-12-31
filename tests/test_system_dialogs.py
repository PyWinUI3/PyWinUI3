"""系统字体对话框 / 输入对话框 / 剪贴板 API 的协议与往返测试。

和 test_file_dialog.py 一样：用假宿主锁住消息形状、配对/取消/超时语义，
不拉起 WinUI。系统对话框的真实弹窗行为由 smoke/手工验证。
"""

from __future__ import annotations

import collections
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python"))

import uniiewinui3 as ui  # noqa: E402
from uniiewinui3 import protocol  # noqa: E402
from uniiewinui3.errors import HostTimeout  # noqa: E402
from uniiewinui3.transport import HostProcess  # noqa: E402


class TestProtocolShapes(unittest.TestCase):
    def test_font_dialog_optional_fields(self):
        msg = protocol.font_dialog("d1", family="Segoe UI", size=14, bold=True)
        self.assertEqual(msg["op"], "fontDialog")
        self.assertEqual(msg["id"], "d1")
        self.assertEqual(msg["family"], "Segoe UI")
        self.assertEqual(msg["size"], 14)
        self.assertTrue(msg["bold"])
        self.assertNotIn("italic", msg)
        self.assertNotIn("session", msg)

    def test_font_dialog_empty(self):
        msg = protocol.font_dialog("d1")
        self.assertEqual(msg, {"op": "fontDialog", "id": "d1"})

    def test_input_dialog(self):
        msg = protocol.input_dialog("d2", "重命名", "旧值")
        self.assertEqual(msg["op"], "inputDialog")
        self.assertEqual(msg["title"], "重命名")
        self.assertEqual(msg["text"], "旧值")
        self.assertEqual(msg["buttons"], "okcancel")

    def test_clipboard_get_has_no_text(self):
        msg = protocol.clipboard("d3", "get")
        self.assertEqual(msg, {"op": "clipboard", "id": "d3", "action": "get"})

    def test_clipboard_set_carries_text(self):
        msg = protocol.clipboard("d4", "set", "hello")
        self.assertEqual(msg["text"], "hello")

    def test_clipboard_bad_action(self):
        with self.assertRaises(ValueError):
            protocol.clipboard("d", "cut")

    def test_session_field_passthrough(self):
        self.assertEqual(protocol.font_dialog("d", session="w1")["session"], "w1")
        self.assertEqual(protocol.clipboard("d", "get", session="w1")["session"], "w1")


class FakeHost(HostProcess):
    def __init__(self, replies: list[dict]):
        self._proc = None
        self._stderr_tail: collections.deque[str] = collections.deque()
        self._replies = collections.deque(replies)
        self.sent: list[dict] = []

    def send(self, message: dict) -> None:
        self.sent.append(message)

    def recv(self, timeout: float | None = None) -> dict:
        if self._replies:
            return self._replies.popleft()
        raise HostTimeout("no more replies")


class TestRoundTrip(unittest.TestCase):
    def _app(self, replies):
        app = ui.App()
        app._host = FakeHost(replies)  # type: ignore[assignment]
        return app

    def test_font_dialog_ok(self):
        app = self._app([{
            "t": "fontDialogResult", "id": "d1", "ok": True,
            "family": "Consolas", "size": 12.5, "bold": True, "italic": False,
        }])
        result = app.font_dialog()
        self.assertEqual(result, {
            "family": "Consolas", "size": 12.5, "bold": True, "italic": False,
        })

    def test_font_dialog_cancel(self):
        app = self._app([{
            "t": "fontDialogResult", "id": "d1", "ok": False,
        }])
        self.assertIsNone(app.font_dialog())

    def test_input_dialog_ok(self):
        app = self._app([{
            "t": "inputDialogResult", "id": "d1", "ok": True, "value": "新名字",
        }])
        self.assertEqual(app.input_dialog("重命名", "旧名字"), "新名字")

    def test_input_dialog_cancel(self):
        app = self._app([{
            "t": "inputDialogResult", "id": "d1", "ok": False, "value": None,
        }])
        self.assertIsNone(app.input_dialog("重命名"))

    def test_clip_set_ok(self):
        app = self._app([{"t": "clipboardResult", "id": "d1", "ok": True}])
        app.clip_set("hello")
        self.assertEqual(app._host.sent[0]["action"], "set")
        self.assertEqual(app._host.sent[0]["text"], "hello")

    def test_clip_get_ok(self):
        app = self._app([{
            "t": "clipboardResult", "id": "d1", "ok": True, "text": "world",
        }])
        self.assertEqual(app.clip_get(), "world")

    def test_timeout(self):
        app = self._app([])
        with self.assertRaises(HostTimeout):
            app.font_dialog(timeout=0.05)


if __name__ == "__main__":
    unittest.main()
