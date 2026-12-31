"""宿主端到端冒烟测试。

刻意不 import uniiewinui3：直接按 docs/protocol.md 手写 JSON 与宿主对话。
这样测的是「宿主有没有正确实现协议」，而不是「Python 库能不能自洽」。

用法：
    python tests/smoke_render.py                 # 跑一遍，3 秒后关闭
    python tests/smoke_render.py --hold 15       # 渲染后保持 15 秒，便于截图
    python tests/smoke_render.py --exe <path>    # 指定宿主可执行文件
"""

from __future__ import annotations

import argparse
import ctypes
import json
import queue
import subprocess
import sys
import threading
import time
from ctypes import wintypes
from pathlib import Path

# Windows runner 的控制台默认编码是 cp1252，check() 里的中文标签会直接
# UnicodeEncodeError 把冒烟脚本打断（Linux/macOS 是 UTF-8 所以本地不暴露）。
# 强制把 stdout/stderr 换成 UTF-8，保证冒烟在 CI 的 windows-latest 上能跑完。
if sys.stdout.encoding and sys.stdout.encoding.lower() != "utf-8":
    sys.stdout.reconfigure(encoding="utf-8")
if sys.stderr.encoding and sys.stderr.encoding.lower() != "utf-8":
    sys.stderr.reconfigure(encoding="utf-8")

HOST_EXE = "UniieWinUI3.Host.exe"
PROTOCOL_VERSION = 1


def default_exe() -> Path:
    root = Path(__file__).resolve().parents[1]
    candidates = sorted(
        root.glob(f"host/UniieWinUI3.Host/bin/**/{HOST_EXE}"),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )
    if not candidates:
        raise SystemExit(f"找不到 {HOST_EXE}，先 dotnet build")
    return candidates[0]


class Host:
    def __init__(self, exe: Path):
        self.exe = exe
        self.proc = subprocess.Popen(
            [str(exe)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            bufsize=0,
            creationflags=0x08000000,  # CREATE_NO_WINDOW
        )
        self._queue: queue.Queue[str | None] = queue.Queue()
        threading.Thread(target=self._read_loop, daemon=True).start()
        threading.Thread(target=self._stderr_loop, daemon=True).start()

    def _read_loop(self) -> None:
        assert self.proc.stdout is not None
        for raw in self.proc.stdout:
            self._queue.put(raw.decode("utf-8", "replace").strip())
        self._queue.put(None)

    def _stderr_loop(self) -> None:
        assert self.proc.stderr is not None
        for raw in self.proc.stderr:
            line = raw.decode("utf-8", "replace").rstrip()
            if line:
                print(f"  [host stderr] {line}")

    def send(self, message: dict) -> None:
        assert self.proc.stdin is not None
        payload = (json.dumps(message, ensure_ascii=False) + "\n").encode("utf-8")
        self.proc.stdin.write(payload)
        self.proc.stdin.flush()

    def send_raw(self, line: str) -> None:
        """发一行原文，用于故意构造坏 JSON。"""
        assert self.proc.stdin is not None
        self.proc.stdin.write((line.rstrip() + "\n").encode("utf-8"))
        self.proc.stdin.flush()

    def recv(self, timeout: float = 10.0) -> dict:
        try:
            item = self._queue.get(timeout=timeout)
        except queue.Empty:
            raise TimeoutError("等待宿主响应超时") from None
        if item is None:
            raise RuntimeError("宿主已关闭连接")
        return json.loads(item)

    def close(self) -> None:
        try:
            if self.proc.stdin:
                self.proc.stdin.close()
        except OSError:
            pass
        try:
            self.proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.proc.terminate()
            try:
                self.proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                self.proc.kill()


def list_windows(pid: int) -> list[tuple[int, bool, str, int, int]]:
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    enum_proc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    found: list[tuple[int, bool, str, int, int]] = []

    def callback(hwnd, _lparam):
        owner = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
        if owner.value == pid:
            length = user32.GetWindowTextLengthW(hwnd)
            buf = ctypes.create_unicode_buffer(length + 1)
            user32.GetWindowTextW(hwnd, buf, length + 1)
            rect = wintypes.RECT()
            user32.GetWindowRect(hwnd, ctypes.byref(rect))
            found.append(
                (hwnd, bool(user32.IsWindowVisible(hwnd)), buf.value,
                 rect.right - rect.left, rect.bottom - rect.top)
            )
        return True

    user32.EnumWindows(enum_proc(callback), 0)
    return [w for w in found if w[1]]


def build_nodes() -> tuple[str, list[dict]]:
    """一张覆盖主要控件的测试表单。"""
    nodes = [
        {
            "id": "n0", "type": "Column",
            "props": {"padding": 32, "spacing": 14, "background": "#F3F3F3"},
            "children": ["n1", "n2", "n3", "n4", "n7", "n9", "n11"],
            "events": {"moreMenuClick": "h1"},
        },
        {"id": "n1", "type": "Label",
         "props": {"text": "UniieWinUI3", "fontSize": 34, "weight": "semibold"}},
        {"id": "n2", "type": "Label",
         "props": {"text": "由 Python 描述界面，C# 宿主用 WinUI 3 渲染。",
                   "fontSize": 15, "foreground": "#5A5A5A", "wrap": True}},
        {"id": "n3", "type": "Entry",
         "props": {"text": "输入点什么", "placeholder": "占位文本"}},
        {"id": "n4", "type": "Row", "props": {"spacing": 10},
         "children": ["n5", "n6"]},
        {"id": "n5", "type": "Button",
         "props": {"text": "点我"}, "events": {"click": "h1"}},
        {"id": "n6", "type": "Checkbox",
         "props": {"text": "勾选项", "checked": True},
         "events": {"change": "h2"}},
        {"id": "n7", "type": "ProgressBar",
         "props": {"value": 45, "min": 0, "max": 100}},
        # vm_place：绝对定位容器 + 一个用 x/y 定位的子控件（C# 端算坐标）
        {"id": "n9", "type": "VMPlace",
         "props": {"width": 400, "height": 120, "background": "#E8E8E8"},
         "children": ["n10"]},
        {"id": "n10", "type": "Label",
         "props": {"text": "绝对定位", "x": 40, "y": 30, "width": 120, "height": 40}},
        # relative panel：布尔对齐 + 兄弟引用，验证 16 个附加属性链路
        {"id": "n11", "type": "RelativePanel",
         "props": {"width": 420, "height": 120, "background": "#E6EFF8"},
         "children": ["n12", "n13", "n14"]},
        {"id": "n12", "type": "Label",
         "props": {"text": "锚点", "alignLeftWithPanel": True, "alignTopWithPanel": True}},
        {"id": "n13", "type": "Label",
         "props": {"text": "锚点下方", "below": "n12", "alignLeftWith": "n12"}},
        {"id": "n14", "type": "Label",
         "props": {"text": "右下角", "alignRightWithPanel": True, "alignBottomWithPanel": True}},
    ]
    return "n0", nodes


_QUERY_SEQ = iter(range(1, 100_000))


def query_value(host: "Host", node: str, key: str) -> dict:
    """发一条 query 并等到对应的 result。

    patch 不再逐条回 ack，所以「补丁/插入是否生效」只能靠同步读回来验证。
    沿途的 warning、event 一律跳过，只认 id 匹配的那条。
    """
    request_id = f"q{next(_QUERY_SEQ)}"
    host.send({"op": "query", "id": request_id, "node": node, "key": key})
    while True:
        message = host.recv(timeout=8)
        if message.get("t") == "result" and message.get("id") == request_id:
            return message


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, default=None)
    parser.add_argument("--hold", type=float, default=3.0,
                        help="渲染完成后保持窗口的秒数")
    args = parser.parse_args()

    exe = args.exe or default_exe()
    print(f"host: {exe}")

    failures: list[str] = []
    warnings: list[str] = []

    def check(label: str, ok: bool, detail: str = "") -> None:
        print(f"  {'PASS' if ok else 'FAIL'}  {label}{'  ' + detail if detail else ''}")
        if not ok:
            failures.append(label)

    host = Host(exe)
    try:
        # --- 握手 ---
        print("\n[1] handshake")
        host.send({"op": "hello", "protocol": PROTOCOL_VERSION,
                   "client": "smoke/0.1", "pid": 0})
        ready = host.recv()
        check("收到 ready", ready.get("t") == "ready", str(ready.get("t")))
        check("协议版本一致", ready.get("protocol") == PROTOCOL_VERSION,
              str(ready.get("protocol")))
        caps = ready.get("capabilities") or {}
        print(f"        capabilities = {caps}")

        # --- 全量渲染 ---
        print("\n[2] render")
        root, nodes = build_nodes()
        host.send({
            "op": "render", "rev": 1,
            "window": {"title": "UniieWinUI3 渲染测试", "width": 720, "height": 460,
                       "center": True, "backdrop": "auto",
                       "moreButton": True,
                       "moreMenu": [{"label": "菜单项", "value": "m1"}]},
            "root": root,
            "nodes": nodes,
        })
        # 渲染期间的非致命告警会先于 ack 到达，逐条打印出来便于发现属性问题
        ack = None
        while True:
            msg = host.recv()
            if msg.get("t") == "warning":
                text = str(msg.get("message"))
                warnings.append(text)
                print(f"        [warn] {text}")
                continue
            ack = msg
            break
        check("收到 ack", ack.get("t") == "ack", str(ack.get("t")))
        check("rev 匹配", ack.get("rev") == 1, str(ack.get("rev")))
        check("绑定 moreMenuClick 无未知事件告警",
              not any("未知事件" in w for w in warnings), str(warnings))

        time.sleep(1.5)
        windows = list_windows(host.proc.pid)
        check("窗口已创建", len(windows) > 0, f"{len(windows)} 个可见窗口")
        if windows:
            _hwnd, _visible, title, w, h = windows[0]
            print(f"        title={title!r} size={w}x{h}")
            check("标题正确", title == "UniieWinUI3 渲染测试", title)

        # --- 增量补丁 ---
        print("\n[3] patch")
        host.send({
            "op": "patch", "rev": 2,
            "ops": [
                {"t": "set", "id": "n1", "props": {"text": "补丁生效了"}},
                {"t": "set", "id": "n7", "props": {"value": 88}},
                {"t": "set", "id": "n3", "props": {"text": "程序设置的值"}},
                {"t": "window", "props": {
                    "moreMenu": [{"label": "补丁菜单", "value": "m2"}]}},
            ],
        })

        # patch 不再逐条回 ack（协议 2.2），用 query 读回来验证它真的落地了
        patched = query_value(host, "n1", "text")
        check("patch 生效（读回 text）", patched.get("value") == "补丁生效了", str(patched))

        # --- vm_place 绝对定位 ---
        print("\n[3b] vm_place")
        ct = query_value(host, "n9", "controlType")
        check("VMPlace 建成 VmPlacePanel", ct.get("value") == "VmPlacePanel", str(ct.get("value")))
        b0 = query_value(host, "n10", "bounds").get("value") or {}
        # n10 初始 x=40,y=30（相对 vm_place 左上角），容器在 n0 里还带 padding
        check("place 绝对坐标已布局",
              isinstance(b0.get("x"), (int, float)) and isinstance(b0.get("y"), (int, float)),
              str(b0))
        # patch 改成居中（relx/rely + anchor），坐标必须变化——证明 C# 端重算了
        host.send({
            "op": "patch", "rev": 4,
            "ops": [{
                "t": "set", "id": "n10",
                "props": {"x": 0, "y": 0, "relX": 0.5, "relY": 0.5, "anchor": "center"},
            }],
        })
        # InvalidateArrange 是异步的，等一帧让布局跑完再读
        time.sleep(0.2)
        b1 = query_value(host, "n10", "bounds").get("value") or {}
        check("relx/rely 触发重新布局",
              b1.get("x") != b0.get("x") or b1.get("y") != b0.get("y"),
              f"{b0} -> {b1}")

        # --- RelativePanel 附加属性 ---
        print("\n[3c] relative panel")
        b_anchor = query_value(host, "n12", "bounds").get("value") or {}
        b_below = query_value(host, "n13", "bounds").get("value") or {}
        b_corner = query_value(host, "n14", "bounds").get("value") or {}
        check("below 把子节点排到锚点下方",
              b_below.get("y", 0) > b_anchor.get("y", 0),
              f"anchor={b_anchor} below={b_below}")
        check("alignLeftWith 与锚点左对齐",
              abs(b_below.get("x", 0) - b_anchor.get("x", 0)) < 2,
              f"anchor={b_anchor.get('x')} below={b_below.get('x')}")
        check("alignRightWithPanel / alignBottomWithPanel 生效",
              b_corner.get("x", 0) > b_anchor.get("x", 0)
              and b_corner.get("y", 0) > b_anchor.get("y", 0),
              f"corner={b_corner}")
        # 运行期改引用属性：below -> above，坐标应跟着变
        host.send({
            "op": "patch", "rev": 4,
            "ops": [{"t": "set", "id": "n13", "props": {"below": None, "above": "n12"}}],
        })
        time.sleep(0.2)
        b_above = query_value(host, "n13", "bounds").get("value") or {}
        check("运行期改附加属性触发重排",
              b_above.get("y", 0) != b_below.get("y", 0),
              f"below={b_below} -> above={b_above}")

        # --- 插入节点 ---
        print("\n[4] insert")
        host.send({
            "op": "patch", "rev": 5,
            "ops": [{
                "t": "insert", "parent": "n0", "index": 7,
                "node": {"id": "n8", "type": "Label",
                         "props": {"text": "这是运行中插入的一行", "fontSize": 13}},
            }],
        })

        inserted = query_value(host, "n8", "text")
        check("insert 生效（读回 text）", inserted.get("value") == "这是运行中插入的一行", str(inserted))

        # --- 模板：C# 拆解展开 ---
        print("\n[5] template define + instance")
        host.send({
            "op": "templateDefine", "name": "smokeCard", "root": "tb",
            "nodes": [
                {"id": "tb", "type": "BorderBox",
                 "props": {"padding": 8}, "children": ["tl"]},
                {"id": "tl", "type": "Label", "props": {"text": "模板默认"}},
            ],
        })
        host.send({
            "op": "templateInstance", "id": "ti1", "name": "smokeCard",
            "parent": "n0", "index": 9,
            "ids": {"tb": "ntb", "tl": "ntl"},
            "props": {"tl": {"text": "模板实例化成功"}},
        })
        tpl_result = None
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            msg = host.recv()
            if msg.get("t") == "templateInstanceResult" and msg.get("id") == "ti1":
                tpl_result = msg
                break
        check("模板实例化应答 ok", bool(tpl_result and tpl_result.get("ok")), str(tpl_result))
        tpl_text = query_value(host, "ntl", "text")
        check("模板展开子节点存在且属性覆盖生效",
              tpl_text.get("value") == "模板实例化成功", str(tpl_text))

        # --- 保持窗口以便外部截图 ---
        if args.hold > 0:
            print(f"\n[5] 保持窗口 {args.hold:.0f} 秒供截图…")
            time.sleep(args.hold)

        # --- 关闭 ---
        print("\n[6] close")
        host.send({"op": "close", "code": 0})
        try:
            bye = host.recv(timeout=5)
            check("收到 bye", bye.get("t") == "bye", str(bye.get("t")))
        except (TimeoutError, RuntimeError) as exc:
            check("收到 bye", False, str(exc))

    finally:
        host.close()

    print("\n" + "=" * 50)
    if failures:
        print(f"FAILED: {len(failures)} 项未通过 -> {failures}")
        return 1

    print("ALL PASSED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
