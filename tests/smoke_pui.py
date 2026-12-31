"""端到端验证 stdin importPui：Python 只传绝对路径，宿主读文件并渲染成 UI。"""

from __future__ import annotations

import argparse
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from smoke_render import Host, default_exe, list_windows, query_value  # noqa: E402
from uniiewinui3 import protocol  # noqa: E402


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, default=None)
    parser.add_argument("--pui", type=Path,
                        default=Path(__file__).resolve().parents[1] / "examples" / "hello.pui")
    parser.add_argument("--hold", type=float, default=0.0)
    args = parser.parse_args()

    exe = args.exe or default_exe()
    failures: list[str] = []

    def check(label: str, ok: bool, detail: str = "") -> None:
        print(f"  {'PASS' if ok else 'FAIL'}  {label}{'  ' + detail if detail else ''}")
        if not ok:
            failures.append(label)

    host = Host(exe)
    try:
        print("\n[1] handshake")
        host.send({"op": "hello", "protocol": protocol.PROTOCOL_VERSION,
                   "client": "smoke-pui/0.1", "pid": 0})
        ready = host.recv()
        check("收到 ready", ready.get("t") == "ready", str(ready.get("t")))

        print("\n[2] importPui")
        host.send(protocol.import_pui(str(args.pui)))
        warnings: list[str] = []
        imported = None

        def next_message() -> dict:
            while True:
                msg = host.recv(timeout=10)
                if msg.get("t") == "warning":
                    warnings.append(str(msg.get("message")))
                    print(f"        [warn] {msg.get('message')}")
                    continue
                return msg

        ack = next_message()  # ack 先到，puiImported 紧随其后
        check("导入成功并回 ack", ack.get("t") == "ack", str(ack))
        imported = next_message()
        check("无告警", not warnings, str(warnings))
        check("回报 puiImported 清单", imported is not None
              and imported.get("callbacks") == ["on_hello"]
              and any(n.get("id") == "n7" and n.get("events") == {"click": "on_hello"}
                      for n in imported.get("nodes") or []),
              str(imported))

        time.sleep(1.0)
        windows = list_windows(host.proc.pid)
        check("窗口已创建", len(windows) > 0, f"{len(windows)} 个")
        if windows:
            check("标题来自 .pui 文件", windows[0][2] == "PUI 导入示例", windows[0][2])

        print("\n[3] RelativePanel 附加属性随 .pui 生效")
        b4 = query_value(host, "n4", "bounds").get("value") or {}
        b5 = query_value(host, "n5", "bounds").get("value") or {}
        b6 = query_value(host, "n6", "bounds").get("value") or {}
        check("below 生效", b5.get("y", 0) > b4.get("y", 0), f"{b4} -> {b5}")
        check("alignRightWithPanel 生效", b6.get("x", 0) > b4.get("x", 0), f"{b6}")

        print("\n[4] 文件不存在时报错但不崩")
        host.send(protocol.import_pui("does_not_exist.pui"))
        err = None
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            msg = host.recv(timeout=5)
            if msg.get("t") == "error":
                err = msg
                break
        check("收到 pui-import-failed", bool(err and err.get("code") == "pui-import-failed"), str(err))
        check("宿主仍存活", host.proc.poll() is None)

        if args.hold > 0:
            time.sleep(args.hold)

        print("\n[5] close")
        host.send({"op": "close", "code": 0})
        check("收到 bye", host.recv(timeout=5).get("t") == "bye")
    finally:
        host.close()

    print(f"\n{'ALL PASSED' if not failures else 'FAILED: ' + str(failures)}")
    return 1 if failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
