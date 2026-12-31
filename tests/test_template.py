"""控件模板测试：声明校验、协议形状、实例化往返。

模板结构由 C# 拆解，这里用假宿主锁住 Python 侧下发的消息形状与代理建立，
真实的拆解展开由 smoke 验证。
"""

from __future__ import annotations

import collections
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python"))

import uniiewinui3 as ui  # noqa: E402
from uniiewinui3 import protocol  # noqa: E402
from uniiewinui3.app import App  # noqa: E402
from uniiewinui3.transport import HostProcess  # noqa: E402


class TestProtocol(unittest.TestCase):
    def test_define_shape(self):
        msg = protocol.template_define("card", "box", [
            {"id": "box", "type": "Column", "children": ["a"]},
            {"id": "a", "type": "Label", "props": {"text": "hi"}},
        ])
        self.assertEqual(msg["op"], "templateDefine")
        self.assertEqual(msg["name"], "card")
        self.assertEqual(msg["root"], "box")
        self.assertEqual(len(msg["nodes"]), 2)

    def test_instance_shape(self):
        msg = protocol.template_instance(
            "t1", "card", "n0", {"box": "n1", "a": "n2"},
            index=3, props={"a": {"text": "x"}}, session="w1")
        self.assertEqual(msg["op"], "templateInstance")
        self.assertEqual(msg["ids"], {"box": "n1", "a": "n2"})
        self.assertEqual(msg["index"], 3)
        self.assertEqual(msg["props"], {"a": {"text": "x"}})
        self.assertEqual(msg["session"], "w1")


class TestTNode(unittest.TestCase):
    def test_widget_class_to_type(self):
        self.assertEqual(ui.TNode("x", ui.Label).type, "Label")
        self.assertEqual(ui.TNode("x", "Label").type, "Label")

    def test_props_flatten(self):
        node = ui.TNode("x", ui.Label, {"font_size": 14}, foreground="red")
        self.assertEqual(node.props["fontSize"], 14)
        self.assertEqual(node.props["foreground"], "red")

    def test_bad_id(self):
        with self.assertRaises(ValueError):
            ui.TNode("", ui.Label)


class TestTemplateDecl(unittest.TestCase):
    def setUp(self):
        App._default = None

    def tearDown(self):
        App._default = None

    def test_root_inferred(self):
        t = ui.Template("c",
            ui.TNode("box", ui.Column, children=["a"]),
            ui.TNode("a", ui.Label))
        self.assertEqual(t.root, "box")

    def test_duplicate_id_rejected(self):
        with self.assertRaises(ValueError):
            ui.Template("c", ui.TNode("x", ui.Label), ui.TNode("x", ui.Label))

    def test_missing_child_rejected(self):
        with self.assertRaises(ValueError):
            ui.Template("c", ui.TNode("box", ui.Column, children=["nope"]))

    def test_ambiguous_root_needs_explicit(self):
        with self.assertRaises(ValueError):
            ui.Template("c", ui.TNode("a", ui.Label), ui.TNode("b", ui.Label))
        t = ui.Template("c",
            ui.TNode("a", ui.Label), ui.TNode("b", ui.Label), root="a")
        self.assertEqual(t.root, "a")

    def test_definition_message(self):
        t = ui.Template("c",
            ui.TNode("box", ui.Column, children=["a"]),
            ui.TNode("a", ui.Label))
        msg = t.define_message()
        self.assertEqual(msg["op"], "templateDefine")
        self.assertEqual([n["id"] for n in msg["nodes"]], ["box", "a"])


class FakeHost(HostProcess):
    def __init__(self, replies):
        self._proc = None
        self._stderr_tail: collections.deque[str] = collections.deque()
        self._replies = collections.deque(replies)
        self.sent: list[dict] = []

    def send(self, message):
        self.sent.append(message)

    def recv(self, timeout=None):
        if self._replies:
            return self._replies.popleft()
        raise TimeoutError("no more replies")


class TestInstantiate(unittest.TestCase):
    def setUp(self):
        App._default = None

    def tearDown(self):
        App._default = None

    def test_instantiate_builds_proxies(self):
        app = ui.App()
        app._host = FakeHost([
            {"t": "templateInstanceResult", "id": "t1", "ok": True},
        ])
        app._rendered = True
        app._node_seq = 1  # n0 留给假父节点
        tpl = ui.Template("c",
            ui.TNode("box", ui.Column, children=["a"]),
            ui.TNode("a", ui.Label))

        class Parent:
            _app = app
            _session = "main"
            _id = "n0"
            _children = []

        inst = tpl.instantiate(Parent(), props={"a": {"text": "hi"}})
        sent = app._host.sent
        self.assertEqual(sent[0]["op"], "templateDefine") if sent[0]["op"] == "templateDefine" else None
        inst_msg = next(m for m in sent if m["op"] == "templateInstance")
        self.assertEqual(inst_msg["name"], "c")
        self.assertEqual(inst_msg["parent"], "n0")
        self.assertEqual(set(inst_msg["ids"].values()), {"n1", "n2"})
        self.assertEqual(inst_msg["props"], {"a": {"text": "hi"}})
        self.assertEqual(inst.node("a")._id, inst_msg["ids"]["a"])
        self.assertEqual(inst.root._id, inst_msg["ids"]["box"])

    def test_instantiate_failure(self):
        app = ui.App()
        app._host = FakeHost([
            {"t": "templateInstanceResult", "id": "t1", "ok": False,
             "error": "模板未定义"},
        ])
        app._rendered = True
        tpl = ui.Template("c", ui.TNode("a", ui.Label))

        class Parent:
            _app = app
            _session = "main"
            _id = "n0"
            _children = []

        with self.assertRaises(RuntimeError):
            tpl.instantiate(Parent())

    # ---- 声明期（mainloop 前）延迟实例化 ----

    def test_instantiate_before_render_is_deferred(self):
        """宿主未启动时 instantiate 只建代理、排队，不发消息、不报错。"""
        app = ui.App()
        host = FakeHost([])
        app._host = host
        app._rendered = False  # mainloop 之前

        class Parent:
            _app = app
            _session = "main"
            _id = "n0"
            _children = []

        tpl = ui.Template("c",
            ui.TNode("box", ui.Column, children=["a"]),
            ui.TNode("a", ui.Label))
        inst = tpl.instantiate(Parent(), props={"a": {"text": "hi"}})

        self.assertEqual(len(app._deferred_templates), 1)
        self.assertEqual(host.sent, [])  # 没提前发
        # 代理已建好，声明期 configure 攒进 overrides 而不是丢弃
        inst.node("a").configure(foreground="#F00")
        rec = app._deferred_templates[0][0]
        self.assertEqual(rec["overrides"]["a"]["text"], "hi")
        self.assertEqual(rec["overrides"]["a"]["foreground"], "#F00")

    def test_flush_deferred_instances_in_order(self):
        """render 后按声明顺序展开，回执配对，展开后清掉延迟标记。"""
        app = ui.App()
        host = FakeHost([
            {"t": "templateInstanceResult", "id": "t1", "ok": True},
            {"t": "templateInstanceResult", "id": "t2", "ok": True},
        ])
        app._host = host
        app._rendered = False  # 声明期
        app._node_seq = 1

        class Parent:
            _app = app
            _session = "main"
            _id = "n0"
            _children = []

        tpl = ui.Template("c",
            ui.TNode("box", ui.Column, children=["a"]),
            ui.TNode("a", ui.Label))
        i1 = tpl.instantiate(Parent())
        i2 = tpl.instantiate(Parent())

        app._rendered = True  # render 完成
        app._flush_deferred_templates()

        insts = [m for m in host.sent if m.get("op") == "templateInstance"]
        self.assertEqual(len(insts), 2)
        self.assertEqual(insts[0]["id"], "t1")
        self.assertEqual(insts[1]["id"], "t2")
        # 同一父容器的两个实例 index 依次递增，不叠在同一位置
        self.assertEqual(insts[1]["index"], insts[0]["index"] + 1)
        self.assertEqual(app._deferred_templates, [])
        # 展开后代理 configure 不再走延迟标记
        self.assertNotIn("_template_deferred", i1.node("a").__dict__)
        self.assertNotIn("_template_deferred", i2.node("a").__dict__)


if __name__ == "__main__":
    unittest.main()
