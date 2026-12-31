"""Viewport3D 材质 / 纹理助手的单元测试（不需要宿主进程）。"""

from __future__ import annotations

import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python"))

import uniiewinui3 as ui  # noqa: E402
from uniiewinui3 import protocol  # noqa: E402
from uniiewinui3.app import App  # noqa: E402
from uniiewinui3.window import Window  # noqa: E402


class FakeHost:
    def __init__(self) -> None:
        self.sent: list[dict] = []

    def send(self, message: dict) -> None:
        self.sent.append(message)

    @property
    def exit_code(self) -> int | None:
        return None


class TestTextureHelpers(unittest.TestCase):
    def test_checker_size_and_layout(self):
        t = ui.checker_texture(4, 4, cell=2, color_a="#FFFFFF", color_b="#000000")
        self.assertEqual(t["width"], 4)
        self.assertEqual(t["height"], 4)
        self.assertEqual(len(t["data"]), 4 * 4 * 4)
        # 首格白色 -> BGRA 全 255；第二格黑色 -> B/G/R=0, A=255
        self.assertEqual(t["data"][:4], [255, 255, 255, 255])
        self.assertEqual(t["data"][8:12], [0, 0, 0, 255])  # x=2 进入第二格
        self.assertEqual(t["data"][32:36], [0, 0, 0, 255])  # 字节 32 = 第 8 个像素 = y2,x0

    def test_checker_rejects_bad_args(self):
        with self.assertRaises(ValueError):
            ui.checker_texture(0, 8)
        with self.assertRaises(ValueError):
            ui.checker_texture(8, 8, cell=0)
        with self.assertRaises(ValueError):
            ui.checker_texture(8, 8, color_a="fff")

    def test_solid_texture(self):
        t = ui.solid_texture("#102030", width=2, height=2)
        # #102030 -> R=16, G=32, B=48 -> BGRA 48,32,16,255
        self.assertEqual(t["data"], [48, 32, 16, 255] * 4)

    def test_png_rgb(self):
        def chunk(tag: bytes, data: bytes) -> bytes:
            return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

        raw = b"\x00" + bytes([255, 0, 0]) + bytes([0, 255, 0])
        raw += b"\x00" + bytes([0, 0, 255]) + bytes([255, 255, 0])
        png = (
            b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", 2, 2, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw))
            + chunk(b"IEND", b"")
        )
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "t.png"
            path.write_bytes(png)
            t = ui.png_texture(path)
        self.assertEqual((t["width"], t["height"]), (2, 2))
        self.assertEqual(t["data"][:4], [0, 0, 255, 255])  # red -> BGRA
        self.assertEqual(t["data"][4:8], [0, 255, 0, 255])  # green

    def test_png_rejects_non_png(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "bad.png"
            path.write_bytes(b"not a png")
            with self.assertRaises(ValueError):
                ui.png_texture(path)


class TestViewport3DProps(unittest.TestCase):
    def setUp(self) -> None:
        self.app = App()
        self.app._host = FakeHost()  # type: ignore[assignment]
        self.app._rendered = True
        self.win = Window(self.app, title="t")
        self.view = ui.Viewport3D(self.win, mesh={"vertices": [], "indices": []})

    def test_material_property_routes_as_set(self):
        material = {"shading": "phong", "texture": ui.solid_texture("#FFFFFF")}
        self.app._flush_patches()
        self.app._host.sent.clear()  # type: ignore[attr-defined]
        self.view.material = material
        self.assertEqual(self.view.material, material)
        self.app._flush_patches()
        ops = self.app._host.sent[-1]["ops"]  # type: ignore[attr-defined]
        self.assertIn("material", ops[0]["props"])

    def test_camera_fov_passes_through(self):
        self.view.camera = {"yaw": 10, "fov": 60}
        self.assertEqual(self.view.camera["fov"], 60)


if __name__ == "__main__":
    unittest.main()
