"""宿主进程与管道传输。

职责边界很窄：只负责启动进程、按行收发消息、检测进程死亡。
不理解任何协议语义——那是 ``App`` 的事。这样它可以脱离 WinUI 单独测试。
"""

from __future__ import annotations
from .l10n import tr

import collections
import os
import queue
import subprocess
import sys
import threading
from pathlib import Path
from typing import Any

from .errors import HostExited, HostStartError, HostTimeout
from .protocol import decode, encode

HOST_EXE_NAME = "UniieWinUI3.Host.exe"

#: 队列里代表「读线程已结束」的哨兵。
_CLOSED = object()

HOST_PATH_ENV = "UNIIEWINUI3_HOST"

INSTALL_HOST_COMMAND = 'python -c "import uniiewinui3; uniiewinui3.install_host()"'

def _locate_host() -> Path:
    """定位宿主可执行文件。

    查找顺序：
      1. 环境变量 ``UNIIEWINUI3_HOST``
      2. 已下载的宿主缓存 ``%LOCALAPPDATA%/UniieWinUI3/Host/<版本>/<架构>/``
      3. 包内自带的 ``runtime/UniieWinUI3.Host/``（本地构建 / 旧版安装形态）
      4. 源码树里 ``host/UniieWinUI3.Host/bin/**``（开发形态，取最新构建）
    """
    override = os.environ.get(HOST_PATH_ENV)
    if override:
        path = Path(override)
        if not path.is_file():
            raise HostStartError(tr("环境变量 {v0} 指向的文件不存在: {v1}", v0=HOST_PATH_ENV, v1=path))
        return path

    from .installer import cached_host

    cached = cached_host()
    if cached.is_file():
        return cached

    here = Path(__file__).resolve().parent

    bundled = here / "runtime" / "UniieWinUI3.Host" / HOST_EXE_NAME
    if bundled.is_file():
        return bundled

    root = here.parent.parent
    pattern = f"host/UniieWinUI3.Host/bin/**/{HOST_EXE_NAME}"
    candidates = sorted(
        root.glob(pattern),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )
    if candidates:
        return candidates[0]

    raise HostStartError(
        tr("找不到 UniieWinUI3.Host.exe。\n请先下载宿主：\n  {v0}\n  已查找: {v1}\n  已查找: {v2}\n  已查找: {v3}\n（离线环境可手动下载 GitHub Release 的宿主 zip 解压到缓存目录，或设置环境变量 {v4} 指向可执行文件。）", v0=INSTALL_HOST_COMMAND, v1=cached, v2=bundled, v3=root / pattern, v4=HOST_PATH_ENV)
    )

class HostProcess:
    """一个宿主进程实例，提供线程安全的消息收发。"""

    def __init__(self, exe: Path | str | None = None, *, extra_args: list[str] | None = None):
        self._exe = Path(exe) if exe else _locate_host()
        self._extra_args = extra_args or []
        self._proc: subprocess.Popen[bytes] | None = None
        self._queue: queue.Queue[dict[str, Any] | object] = queue.Queue()
        self._write_lock = threading.Lock()
        self._stderr_tail: collections.deque[str] = collections.deque(maxlen=200)
        self._reader: threading.Thread | None = None
        self._stderr_reader: threading.Thread | None = None
        self._closed = False

    def start(self) -> None:
        if self._proc is not None:
            raise RuntimeError(tr("宿主进程已经启动过了"))

        if not self._exe.is_file():
            raise HostStartError(tr("宿主可执行文件不存在: {v0}", v0=self._exe))

        creationflags = 0
        if sys.platform == "win32":
            creationflags = subprocess.CREATE_NO_WINDOW

        try:
            self._proc = subprocess.Popen(
                [str(self._exe), *self._extra_args],
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                bufsize=0,
                creationflags=creationflags,
            )
        except OSError as exc:
            raise HostStartError(tr("无法启动宿主进程 {v0}: {v1}", v0=self._exe, v1=exc)) from exc

        self._reader = threading.Thread(
            target=self._read_loop, name="uniiewinui3-reader", daemon=True
        )
        self._reader.start()

        self._stderr_reader = threading.Thread(
            target=self._stderr_loop, name="uniiewinui3-stderr", daemon=True
        )
        self._stderr_reader.start()

    def _read_loop(self) -> None:
        assert self._proc is not None and self._proc.stdout is not None
        stream = self._proc.stdout
        try:
            while True:
                raw = stream.readline()
                if not raw:
                    break
                text = raw.decode("utf-8", errors="replace").strip()
                if not text:
                    continue
                try:
                    self._queue.put(decode(text))
                except Exception:
                    self._stderr_tail.append(tr("[uniiewinui3] 无法解析的行: {v0}", v0=text[:500]))
        except Exception as exc:
            self._stderr_tail.append(tr("[uniiewinui3] 读线程异常: {v0}", v0=exc))
        finally:
            self._queue.put(_CLOSED)

    def _stderr_loop(self) -> None:
        assert self._proc is not None and self._proc.stderr is not None
        for raw in iter(self._proc.stderr.readline, b""):
            text = raw.decode("utf-8", errors="replace").rstrip()
            if text:
                self._stderr_tail.append(text)

    def send(self, message: dict[str, Any]) -> None:
        if self._closed:
            raise HostExited(tr("宿主已关闭，无法发送消息"))
        assert self._proc is not None and self._proc.stdin is not None
        payload = encode(message)
        with self._write_lock:
            try:
                self._proc.stdin.write(payload)
                self._proc.stdin.flush()
            except (BrokenPipeError, OSError) as exc:
                raise HostExited(
                    tr("写入宿主管道失败，进程可能已退出"), self._exit_code, self.stderr_text
                ) from exc

    def recv(self, timeout: float | None = None) -> dict[str, Any]:
        """取下一条消息。超时抛 HostTimeout，宿主退出抛 HostExited。"""
        try:
            item = self._queue.get(timeout=timeout)
        except queue.Empty as exc:
            raise HostTimeout(tr("等待宿主消息超时（{v0}s）", v0=timeout)) from exc

        if item is _CLOSED:
            # 错报成「读取超时」。
            self._queue.put(_CLOSED)
            raise HostExited(
                tr("宿主进程已退出"),
                self._exit_code,
                self.stderr_text,
            )
        return item

    def close(self, timeout: float = 3.0) -> None:
        """尽力体面地关掉宿主，失败则强杀。"""
        if self._closed:
            return
        self._closed = True
        proc = self._proc
        if proc is None:
            return

        try:
            if proc.stdin and not proc.stdin.closed:
                proc.stdin.close()
        except OSError:
            pass

        try:
            proc.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            proc.terminate()
            try:
                proc.wait(timeout=2.0)
            except subprocess.TimeoutExpired:
                proc.kill()
                try:
                    proc.wait(timeout=2.0)
                except subprocess.TimeoutExpired:
                    pass

    @property
    def pid(self) -> int | None:
        return self._proc.pid if self._proc else None

    @property
    def alive(self) -> bool:
        return self._proc is not None and self._proc.poll() is None

    @property
    def _exit_code(self) -> int | None:
        return self._proc.poll() if self._proc else None

    @property
    def exit_code(self) -> int | None:
        """宿主退出码；仍在运行时为 ``None``。

        公开的读回口：上层构造 ``HostExited`` 时需要它。早期只有私有的
        ``_exit_code``，``App.query`` 误读了不存在的 ``host.exit_code``，
        在「查询过程中宿主退出」这条路径上抛 ``AttributeError`` 而不是
        ``HostExited``——测试桩恰好自带同名属性，掩盖了这个缺口。
        """
        return self._exit_code

    @property
    def stderr_text(self) -> str:
        return "\n".join(self._stderr_tail)

    def __enter__(self) -> "HostProcess":
        self.start()
        return self

    def __exit__(self, *exc_info: object) -> None:
        self.close()
