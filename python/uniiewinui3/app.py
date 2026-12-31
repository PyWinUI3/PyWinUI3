"""App —— 宿主进程的生命周期与事件循环。

这个类承担的是 tkinter 里 ``Tk`` 的角色，但把「窗口」这件事拆了出去：
``App`` 管进程与循环，``Window`` 管窗口与控件树。

事件循环的模型刻意做得和 tkinter 一样：主线程阻塞在消息接收上，
回调就在这个线程里执行。所以回调里阻塞会卡住整个 UI，
这一点和 tkinter 完全一致，不做隐藏线程池的魔法。
"""

from __future__ import annotations

import collections
import os
import sys
import time
import traceback
from pathlib import Path
from typing import Any, Callable, ClassVar

from . import protocol
from .errors import (
    HostExited,
    HostStartError,
    HostTimeout,
    ProtocolError,
    ProtocolVersionError,
    UiError,
)
from .event import Event
from .transport import HostProcess

#: 握手超时（秒）。宿主冷启动要初始化 WinUI，留足余量。
DEFAULT_TIMEOUT = 10.0

#: 事件循环的单次轮询间隔。足够跟上 60fps，又不会空转烧 CPU。
POLL_INTERVAL = 0.05


def _raise_timer_resolution() -> bool:
    """把 Windows 定时器精度提到 1ms，返回是否真的改了。

    系统默认精度约 15.6ms，``after(16)`` 实际会落到 ~31ms，
    表现就是动画卡在半个帧率上（实测 31fps，提升后 52fps）。
    改的是进程级设置，退出时要还原。
    """
    if sys.platform != "win32":
        return False
    try:
        import ctypes

        return ctypes.windll.winmm.timeBeginPeriod(1) == 0
    except Exception:
        return False


def _restore_timer_resolution(active: bool) -> None:
    if not active:
        return
    try:
        import ctypes

        ctypes.windll.winmm.timeEndPeriod(1)
    except Exception:
        pass

#: 同一帧内的多次属性赋值合并成一条 patch 的时间窗（毫秒）。
#: 见 PLAN「决策三」；不合并的话拖动 Slider 或跑实时 UI 会把管道刷爆。
MERGE_WINDOW_MS = 16


class App:
    """宿主进程与应用生命周期。

    ``popup=True`` 开启静默弹窗模式：宿主加到 ``--silent``，启动时窗口停在
    屏幕外、不显示加载圈和加载动画，等首帧界面准备好后一次性居中亮出——
    适合做短命的对话框/确认框，不会有「先闪一个加载窗口」的突兀感。
    默认 ``False``：先显示加载圈，窗口立刻可见。

    静默模式有 8 秒看门狗：超时还没收到首帧（或 Python 提前断开），
    宿主会显示失败原因而不是一直空白。两种模式都走同一套协议，
    ``popup`` 只影响启动阶段的可见性，不影响窗口建好后的行为。::

        app = ui.App(popup=True)   # 弹窗：无加载圈，首帧就绪才出现
        win = ui.Window(app, title="确认", width=360, height=200)
    """

    _default: ClassVar[App | None] = None

    def __init__(
        self,
        host: str | Path | None = None,
        *,
        popup: bool = False,
        timeout: float = DEFAULT_TIMEOUT,
        on_error: Callable[[UiError], None] | None = None,
        on_warning: Callable[[str, str | None], None] | None = None,
    ):
        self._host_path = host
        self._popup = popup
        self._timeout = timeout
        self._on_error = on_error
        #: 非致命告警（属性名拼错、未知控件/事件）的回调，签名 ``(message, node_id)``。
        #: 未设置时打到 stderr —— 不能像以前那样只留在宿主的临时日志里。
        self._on_warning = on_warning

        self._host: HostProcess | None = None
        self._rev = 0
        self._node_seq = 0
        self._handler_seq = 0
        self._query_seq = 0
        self._file_seq = 0
        self._msgbox_seq = 0
        self._dialog_seq = 0  # 字体/输入/剪贴板等有应答对话框共用
        self._template_seq = 0
        self._templates: list[Any] = []  # 已登记模板，mainloop 前统一下发 define
        # 宿主启动前声明的模板实例：(请求记录, TemplateInstance)。render 后统一展开。
        self._deferred_templates: list[tuple[dict[str, Any], Any]] = []
        # .pui 回调名 → Python 函数，由 bind_pui 注册；导入时与 .pui 声明双向校验
        self._pui_callbacks: dict[str, Callable[..., Any]] = {}
        # mainloop 前调用 import_pui 时缓存绝对路径，宿主启动后统一发送
        self._pui_imports: list[str] = []
        self._pui_pending_paths: set[str] = set()

        self._nodes: dict[str, Any] = {}
        #: 原始 QSS 样式表文本。解析、选择器匹配、层叠全在宿主 C# 端完成。
        self._stylesheet_text = ""
        self._handlers: dict[str, Callable[..., Any]] = {}
        self._window: Any = None

        #: 多窗口：session id -> Window。main 是启动时那扇，
        #: 其余由 Window(app, session="xxx") 创建。
        self._windows: dict[str, Any] = {}
        self._session_seq = 0
        #: 节点 id -> 所属会话。render/patch/事件路由都靠它。
        self._session_of_node: dict[str, str] = {}
        #: 托盘图标注册表
        self._trays: dict[str, Any] = {}

        # query() 同步等 result 时，中途到达的事件消息不能丢，先存这里，
        # 事件循环下一轮优先派发。回调里调 query 也安全（可重入）。
        # 用 deque：高频事件风暴下 list.pop(0) 是 O(n)，整轮派发会退化成 O(n²)。
        self._inbox: collections.deque[dict[str, Any]] = collections.deque()

        self._rendered = False
        self._running = False
        self._graceful = False
        # token -> (deadline, callback)。用 token 才能取消，和 tkinter 的 after 对齐。
        self._timers: dict[str, tuple[float, Callable[[], None]]] = {}
        self._timer_seq = 0

        # 16ms 合并窗口：待发 patch 按节点聚合，窗口结束时一次性发出。
        # _pending_index 记录 set/window 操作在 _pending 中的位置，便于合并；
        # 遇到 insert/remove/move 会清空索引，避免跨结构变更错误合并。
        self._pending: list[dict[str, Any]] = []
        self._pending_index: dict[str, int] = {}
        self._flush_token: str | None = None

        self._micro_seq = 0
        self._on_micro_done: Callable[[dict[str, Any]], None] | None = None

        #: 宿主回报的能力位，握手后可用。
        self.capabilities: dict[str, Any] = {}

        App._default = self

    # ------------------------------------------------------------------
    # 单例
    # ------------------------------------------------------------------

    @classmethod
    def default(cls) -> App:
        """返回当前默认 App，没有就创建一个。供 ``Window()`` 无参调用时使用。"""
        if cls._default is None:
            cls._default = cls()
        return cls._default

    # ------------------------------------------------------------------
    # 启动与握手
    # ------------------------------------------------------------------

    def start(self) -> None:
        if self._host is not None:
            return

        # 同一实例复用（quit 之后再次 mainloop）时，这些一次性状态必须复位：
        # _graceful 留着 True 会让新会话的关闭流程走错分支，_rendered 留着 True
        # 会让首帧前的属性写入被当成补丁发出去。
        self._graceful = False
        self._running = False
        self._rendered = False
        self._inbox.clear()
        self._pending.clear()
        self._pending_index.clear()
        if self._flush_token is not None:
            self.after_cancel(self._flush_token)
            self._flush_token = None

        host = HostProcess(
            self._host_path,
            extra_args=["--silent"] if self._popup else None,
        )
        host.start()
        self._host = host
        try:
            self._handshake()
        except Exception:
            host.close()
            self._host = None
            raise

    def _handshake(self) -> None:
        assert self._host is not None
        self._host.send(protocol.hello(os.getpid()))

        try:
            message = self._host.recv(timeout=self._timeout)
        except HostTimeout as exc:
            raise HostStartError(
                f"宿主在 {self._timeout:.0f} 秒内没有完成握手，可能卡在 WinUI 初始化"
            ) from exc
        except HostExited as exc:
            detail = f"\n宿主 stderr:\n{exc.stderr}" if exc.stderr else ""
            raise HostStartError(f"宿主在握手前就退出了（exit={exc.exit_code}）{detail}") from exc

        kind = message.get("t")
        if kind == "error":
            raise HostStartError(
                f"宿主拒绝握手：[{message.get('code')}] {message.get('message')}"
            )
        if kind != "ready":
            raise ProtocolError(f"握手时期望收到 ready，实际收到 {kind!r}")

        version = message.get("protocol")
        if version != protocol.PROTOCOL_VERSION:
            raise ProtocolVersionError(
                f"协议版本不匹配：客户端 {protocol.PROTOCOL_VERSION}，宿主 {version}。"
                "请重新构建宿主。"
            )

        self.capabilities = message.get("capabilities") or {}

        # 样式表可能在 mainloop / 宿主启动之前就设好了。握手后第一件事送原文，
        # Python 端不做解析；宿主在 render 之前就能拿到完整样式。
        if self._stylesheet_text:
            self._host.send(protocol.set_stylesheet(self._stylesheet_text))

    # ------------------------------------------------------------------
    # 渲染
    # ------------------------------------------------------------------

    def _attach_window(self, window: Any) -> None:
        session = getattr(window, "_session", "main")
        self._windows[session] = window
        # main 始终是 _window 快捷方式指向的那扇
        if session == "main" or self._window is None:
            self._window = window

    def _render(self, window: Any | None = None) -> None:
        """渲染一扇窗口。不传参数时渲染 main 窗口（保持旧调用方式）。"""
        target = window if window is not None else self._window
        if target is None:
            raise RuntimeError("还没有创建 Window，无法渲染")
        assert self._host is not None

        session = getattr(target, "_session", "main")

        specs: list[dict[str, Any]] = []
        target._collect_specs(specs)

        self._rev += 1
        self._host.send(
            protocol.render(
                self._rev,
                target._window_spec(),
                target._id,
                specs,
                session=session,
            )
        )
        self._rendered = True

    # ------------------------------------------------------------------
    # 事件循环
    # ------------------------------------------------------------------

    def mainloop(self) -> None:
        """启动宿主、渲染窗口、进入事件循环。阻塞直到窗口关闭。"""
        self._graceful = False
        self.start()
        # 动画/拖动依赖 after() 的精度，默认 15.6ms 会让 16ms 间隔落成 31ms
        high_resolution = _raise_timer_resolution()
        try:
            # 模板定义必须先于 render：instantiate 时宿主要能查到模板。
            self._send_template_defines()
            # 渲染所有已创建的窗口：main 先渲染（触发 FirstRenderApplied），
            # 其余会话窗口按创建顺序发送 render，宿主收到后各自建窗。
            self._render()
            for session, window in list(self._windows.items()):
                if session != "main":
                    self._render(window)

            # 模板实例是在宿主启动前声明的，父容器现已 render 完成，统一展开。
            self._flush_deferred_templates()

            # mainloop 前缓存的 .pui 导入在宿主就绪后统一发出
            self._flush_pui_imports()

            self._loop()
        finally:
            _restore_timer_resolution(high_resolution)
            self._shutdown()

    def _loop(self) -> None:
        assert self._host is not None
        self._running = True

        while self._running:
            # query() 阻塞期间攒下的消息优先派发，保证事件不丢、顺序不乱
            if self._inbox:
                self._dispatch(self._inbox.popleft())
                self._run_timers()
                continue

            try:
                message = self._host.recv(timeout=self._next_timeout())
            except HostTimeout:
                self._run_timers()
                continue
            except HostExited as exc:
                self._running = False
                if self._graceful:
                    break
                detail = f"\n宿主 stderr:\n{exc.stderr}" if exc.stderr else ""
                raise HostExited(
                    f"宿主进程意外退出（exit={exc.exit_code}）{detail}",
                    exc.exit_code,
                    exc.stderr,
                ) from exc

            self._dispatch(message)
            self._run_timers()

    def _dispatch(self, message: dict[str, Any]) -> None:
        kind = message.get("t")
        if kind == "event":
            self._dispatch_event(message)
        elif kind == "error":
            self._dispatch_error(message)
        elif kind == "warning":
            self._dispatch_warning(message)
        elif kind == "microDone":
            self._dispatch_micro_done(message)
        elif kind == "windowClosed":
            self._dispatch_window_closed(message)
        elif kind == "trayEvent":
            self._dispatch_tray_event(message)
        elif kind == "puiImported":
            self._dispatch_pui_imported(message)
        elif kind == "bye":
            self._graceful = True
            self._running = False
        # ack / ready / result 无需在此处理：result 由 query() 自己配对，
        # ack 只在 render 时回一次，rev 只是序号，不做同步等待

    def _dispatch_tray_event(self, message: dict[str, Any]) -> None:
        icon_id = str(message.get("id", ""))
        what = str(message.get("event", ""))
        tray = self._trays.get(icon_id)
        if tray is not None:
            tray._dispatch(what)

    def _dispatch_window_closed(self, message: dict[str, Any]) -> None:
        """某个非 main 窗口被关闭：从窗口表移除，节点也一并清理。"""
        session = str(message.get("session", "main"))
        window = self._windows.pop(session, None)
        if window is None:
            return

        # 这扇窗的所有节点从表里摘掉，避免事件误路由到已销毁的窗口
        for node_id, owner in list(self._session_of_node.items()):
            if owner == session:
                self._nodes.pop(node_id, None)
                del self._session_of_node[node_id]

        window._destroyed = True

    def _dispatch_event(self, message: dict[str, Any]) -> None:
        node = self._nodes.get(str(message.get("id", "")))
        if node is None:
            return

        name = message.get("event")
        if not isinstance(name, str):
            return

        data = message.get("data")
        event = Event(
            widget=node,
            name=name,
            data=data if isinstance(data, dict) else {},
            echo=bool(message.get("echo")),
        )

        # 先同步变量，再决定要不要回调——echo 事件也要同步，否则变量会落后
        node._sync_from_event(event)

        if event.echo:
            return

        node._on_event(event)

        handler_id = node._handler_ids.get(name)
        handler = self._handlers.get(handler_id) if handler_id else None
        if handler is None:
            return

        try:
            handler(event)
        except Exception:  # noqa: BLE001 - 回调异常不能杀掉事件循环
            traceback.print_exc()

    def _dispatch_warning(self, message: dict[str, Any]) -> None:
        """非致命告警：属性名拼错、未知控件类型、事件名写错等。

        默认打到 stderr，这样「拼错一个属性」立刻可见，而不是等界面不生效
        再去翻宿主临时目录里的日志。需要收集或抑制的话传 ``on_warning``。
        """
        text = str(message.get("message", ""))
        node_id = message.get("id")
        if self._on_warning is not None:
            try:
                self._on_warning(text, node_id if isinstance(node_id, str) else None)
            except Exception:  # noqa: BLE001 - 告警回调不该杀掉事件循环
                traceback.print_exc()
            return

        suffix = f" (节点 {node_id})" if isinstance(node_id, str) and node_id else ""
        print(f"[uniiewinui3][warn] {text}{suffix}", file=sys.stderr)

    def _dispatch_error(self, message: dict[str, Any]) -> None:
        error = UiError(
            str(message.get("code", "internal")),
            str(message.get("message", "")),
            message.get("id"),
        )
        if self._on_error is not None:
            try:
                self._on_error(error)
            except Exception:  # noqa: BLE001
                traceback.print_exc()
        else:
            print(f"[uniiewinui3] {error}", file=sys.stderr)

    def _dispatch_micro_done(self, message: dict[str, Any]) -> None:
        """微代码执行回执。默认只在失败时留痕，不打断事件循环。"""
        if self._on_micro_done is not None:
            try:
                self._on_micro_done(message)
            except Exception:  # noqa: BLE001
                traceback.print_exc()
        if not message.get("ok", False):
            print(
                f"[uniiewinui3][micro] {message.get('id', '?')} 执行失败: "
                f"{message.get('error', '未知原因')}",
                file=sys.stderr,
            )

    # ------------------------------------------------------------------
    # 定时器
    # ------------------------------------------------------------------

    def after(self, ms: int, callback: Callable[[], None]) -> str:
        """在 ms 毫秒后执行一次，返回可用于 :meth:`after_cancel` 的 token。

        对应 tkinter 的 ``after``，包括返回 id 这一点——没有取消能力时，
        「收起后延迟清字」这类回调会在状态已经反转后照样触发。
        """
        self._timer_seq += 1
        token = f"a{self._timer_seq}"
        self._timers[token] = (time.monotonic() + ms / 1000.0, callback)
        return token

    def after_cancel(self, token: str) -> None:
        """取消一个还没触发的 ``after``。已触发或不存在时静默忽略。"""
        self._timers.pop(token, None)

    def _next_timeout(self) -> float:
        if not self._timers:
            return POLL_INTERVAL
        nearest = min(deadline for deadline, _ in self._timers.values())
        return max(0.0, min(POLL_INTERVAL, nearest - time.monotonic()))

    def _run_timers(self) -> None:
        if not self._timers:
            return
        now = time.monotonic()
        due = [
            (token, deadline, callback)
            for token, (deadline, callback) in self._timers.items()
            if deadline <= now
        ]
        if not due:
            return

        # 先摘掉再执行：回调里可能重新 after，也可能 cancel 别人
        for token, _, _ in due:
            self._timers.pop(token, None)

        for _, _, callback in sorted(due, key=lambda item: item[1]):
            try:
                callback()
            except Exception:  # noqa: BLE001
                traceback.print_exc()

    # ------------------------------------------------------------------
    # 补丁合并与微代码
    # ------------------------------------------------------------------

    def _merge_pending(self, ops: list[dict[str, Any]]) -> None:
        """把 ops 并入待发队列，同一节点的 set 合并成一个 op。

        只合并连续的、同 id 的 set/window；insert / remove / move 会清空
        合并索引——否则「remove n1 → 重建一个也叫 n1 的节点 → set」会被
        错误地并到被删掉的那个 set 上。

        ``_session`` 是每个 patch 的内部归属键：set/insert/remove/move 从
        节点注册表查，window op 没有节点 id，由 :class:`Window` 显式带上。
        :meth:`_flush_patches` 按它分组，把补丁发到各自的会话。新建合并 op
        时必须保留这个键，否则该 op 会在 flush 时退化成 main。
        """
        for op in ops:
            # 内部键：宿主解析 PatchOp 时忽略未知字段，flush 时用它分组
            target_id = op.get("id") or op.get("parent")
            # 显式带的 _session 优先（window op 无节点 id，只能显式带）；
            # 用 "in" 而非 or，避免显式的 "main" 被节点查询覆盖。
            if "_session" in op:
                session = op["_session"]
            else:
                session = (
                    self._session_of_node.get(str(target_id), "main")
                    if target_id
                    else "main"
                )
            op = {**op, "_session": session}

            kind = op.get("t")
            if kind == "set":
                key = "set:" + str(op.get("id"))
                index = self._pending_index.get(key)
                if index is not None and self._pending[index].get("t") == "set":
                    target = self._pending[index]
                    target.setdefault("props", {}).update(op.get("props") or {})
                    if "events" in op:
                        target["events"] = op["events"]
                    continue
                merged: dict[str, Any] = {
                    "t": "set",
                    "id": op.get("id"),
                    "props": dict(op.get("props") or {}),
                    # 新建的合并 op 必须带上会话，否则 flush 时归到 main
                    "_session": session,
                }
                if "events" in op:
                    merged["events"] = op["events"]
                self._pending_index[key] = len(self._pending)
                self._pending.append(merged)
                continue

            if kind == "window":
                # 合并键按会话隔离：两个窗口同一帧改标题不能并成一条，
                # 否则子窗口的属性会打到主窗口（旧实现全局共用一个键）。
                key = "window:" + session
                index = self._pending_index.get(key)
                if index is not None and self._pending[index].get("t") == "window":
                    self._pending[index].setdefault("props", {}).update(op.get("props") or {})
                    continue
                self._pending_index[key] = len(self._pending)
                self._pending.append({
                    "t": "window",
                    "props": dict(op.get("props") or {}),
                    "_session": session,
                })
                continue

            # 结构类操作保持独立、保持顺序
            self._pending_index.clear()
            self._pending.append(op)

    def _flush_patches(self) -> None:
        """立刻发出合并窗口里攒下的 patch，并取消挂着的 flush 定时器。"""
        if self._flush_token is not None:
            self.after_cancel(self._flush_token)
            self._flush_token = None
        if not self._pending:
            return
        ops = self._pending
        self._pending = []
        self._pending_index = {}
        if self._host is None:
            return
        by_session: dict[str, list[dict[str, Any]]] = {}
        for op in ops:
            session = op.pop("_session", "main")
            by_session.setdefault(session, []).append(op)

        for session, group in by_session.items():
            self._rev += 1
            self._host.send(protocol.patch(self._rev, group, session=session))

    def _schedule_flush(self) -> None:
        if self._flush_token is None:
            self._flush_token = self.after(MERGE_WINDOW_MS, self._flush_patches)

    def micro(
        self,
        node_id: str,
        program: list[dict[str, Any]],
        *,
        notify: bool = False,
    ) -> str:
        """把一段受限指令交给宿主在 UI 线程内执行，返回请求 id。

        这是「Python 在 C# 里注入微代码」的入口：宿主按固定语义解释指令，
        不编译、不反射、不碰 IO。典型收益是动画从「每帧一次往返」变成
        「一条消息跑完整段补间」。

        发送前会强制 flush 待发 patch，保证指令看到的是最新状态。
        ``notify=True`` 时宿主执行完回 ``t="microDone"``。
        """
        self._flush_patches()
        if self._host is None:
            raise RuntimeError("宿主尚未启动，无法执行微代码")
        self._micro_seq += 1
        request_id = f"m{self._micro_seq}"
        session = self._session_of_node.get(str(node_id), "main")
        self._host.send(protocol.micro(request_id, node_id, program, notify=notify, session=session))
        return request_id

    # ------------------------------------------------------------------
    # 退出
    # ------------------------------------------------------------------

    def _host_send(self, message: dict[str, Any]) -> None:
        """直接发一条协议报文（托盘、窗口控制等非控件消息）。"""
        if self._host is not None:
            self._host.send(message)

    def _register_tray(self, tray: Any) -> None:
        self._trays[tray._id] = tray

    def _unregister_tray(self, icon_id: str) -> None:
        self._trays.pop(icon_id, None)

    def _window_action(self, session: str, action: str) -> None:
        """向宿主发窗口级控制；main 会话省略 session 字段由宿主补默认值。"""
        if self._host is None:
            return
        self._flush_patches()
        self._host.send(protocol.window_action(session, action))

    def quit(self) -> None:
        """请求关闭窗口并退出事件循环。"""
        # 合并窗口里可能还压着最后一次属性更新，关窗前必须落地
        self._flush_patches()
        self._graceful = True
        self._running = False
        if self._host is not None:
            try:
                self._host.send(protocol.close(0))
            except Exception:  # noqa: BLE001 - 退出路径上不抛
                pass

    destroy = quit

    def dialog(self, title: str, body: str, kind: str = "info", session: str = "main") -> None:
        """弹出模态对话框。

        会阻塞窗口交互，所以只适合演示和调试；生产界面请用界面内的状态文字。
        同一时刻只能有一个对话框，前一个没关时新的请求会被宿主丢弃。
        """
        if self._host is None:
            return
        self._flush_patches()
        try:
            self._host.send(protocol.dialog(title, body, kind, session=session))
        except HostExited:
            pass

    # ------------------------------------------------------------------
    # 运行时读取（query / result）
    # ------------------------------------------------------------------

    def query(
        self,
        node_id: str,
        key: str,
        *,
        timeout: float = 2.0,
        args: dict[str, Any] | None = None,
    ) -> Any:
        """同步读取宿主机上的一个运行时值。

        这是协议里唯一有应答的消息：``invoke`` 只能让宿主做事，
        ``event`` 只在发生时推送，而 ``ActualWidth``、窗口是否最大化、
        文本框选区这类值必须「随时问一句」。

        等待期间收到的事件消息会存进 ``_inbox``，事件循环下一轮照常派发，
        所以在回调里调用也是安全的。宿主没启动或超时会抛异常，
        不会静默返回 ``None``——读不到值和读到空值是两回事。

        ::

            w = ui.Button(win, "确定")
            win.after(1000, lambda: print(w.actual_width, app.query(w._id, "text")))
        """
        host = self._host
        if host is None:
            raise RuntimeError("宿主尚未启动，无法查询运行时状态")

        # 同步读回必须看到最新状态：合并窗口里压着的 patch 先发出去。
        # 少了这一步，query() 会读到上一次 flush 之前的旧值，而且很难察觉。
        self._flush_patches()

        self._query_seq += 1
        request_id = f"q{self._query_seq}"
        session = self._session_of_node.get(str(node_id), "main")
        host.send(protocol.query(request_id, node_id, key, args, session=session))

        deadline = time.monotonic() + timeout
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise HostTimeout(f"读取 \"{key}\" 超时（{timeout:.2f}s）")

            try:
                message = host.recv(timeout=min(remaining, 0.1))
            except HostTimeout:
                continue

            if message.get("t") == "result" and message.get("id") == request_id:
                if not message.get("ok", False):
                    raise UiError("query", str(message.get("error", "查询失败")), node_id)
                return message.get("value")

            if message.get("t") == "bye":
                # 宿主已经退出，继续等下去只会等到超时，把「进程没了」
                # 误报成「读取超时」。
                self._graceful = True
                self._running = False
                raise HostExited("宿主在查询过程中退出", host.exit_code, host.stderr_text)

            self._inbox.append(message)

    def file_dialog(
        self,
        mode: str,
        *,
        title: str | None = None,
        initial_dir: str | None = None,
        filter: str | None = None,
        default_name: str | None = None,
        timeout: float | None = 300.0,
        session: str = "main",
    ) -> list[str]:
        """弹出文件选择对话框，同步返回选中的路径列表。

        宿主用 **系统自带的文件选择器**（FileOpenPicker / FileSavePicker /
        FolderPicker），支持四种 ``mode``：

        - ``"open"``：选单个已存在文件
        - ``"openMultiple"``：多选，返回多个路径
        - ``"save"``：输入文件名保存，文件可以不存在
        - ``"folder"``：选一个目录

        ``filter`` 是分号分隔的扩展名，如 ``"*.txt;*.py"``（也接受
        ``"图片|*.png;*.jpg"`` 这种带标签的写法）；``default_name`` 预填文件名。

        ``title`` 通过系统 IFileDialog 的 SetTitle 生效，``initial_dir`` 指定
        初始目录；两者不可用时会自动回退到 WinRT picker。

        返回路径列表；用户取消返回空列表。默认等 300 秒——模态对话框
        由人操作，不像 query 那样几毫秒就能回。传 ``timeout=None`` 可无限等。

        等待期间到达的事件不丢，暂存到 ``_inbox`` 下一轮派发，所以在回调里
        调用也安全。宿主中途退出抛 ``HostExited``，超时抛 ``HostTimeout``。
        """
        self._flush_patches()
        if self._host is None:
            raise RuntimeError("宿主尚未启动，无法弹出文件对话框")

        self._file_seq += 1
        request_id = f"f{self._file_seq}"
        host = self._host
        host.send(protocol.file_dialog(
            request_id,
            mode,
            title=title,
            initial_dir=initial_dir,
            filter=filter,
            default_name=default_name,
            session=session,
        ))

        deadline = None if timeout is None else time.monotonic() + timeout
        while True:
            remaining = None if deadline is None else deadline - time.monotonic()
            if remaining is not None and remaining <= 0:
                raise HostTimeout(f"文件对话框超时（{timeout}s）")

            try:
                message = host.recv(timeout=min(remaining, 0.1) if remaining is not None else 0.1)
            except HostTimeout:
                continue

            if (message.get("t") == "fileDialogResult"
                    and message.get("id") == request_id):
                if not message.get("ok", False):
                    # 用户取消是正常的空结果，不是错误；只有真正的故障才带 error
                    error = message.get("error")
                    if error and error != "用户取消":
                        raise UiError("fileDialog", str(error))
                    return []
                paths = message.get("paths")
                return [str(p) for p in paths] if isinstance(paths, list) else []

            if message.get("t") == "bye":
                self._graceful = True
                self._running = False
                raise HostExited("宿主在文件对话框期间退出", host.exit_code, host.stderr_text)

            self._inbox.append(message)

    def messagebox(
        self,
        title: str,
        text: str,
        buttons: str = "ok",
        icon: str = "info",
        *,
        timeout: float | None = 300.0,
        session: str = "main",
    ) -> str:
        """弹出 WinUI 3 自绘消息框，同步返回按下的按钮。

        ``buttons``: ok / okcancel / yesno / yesnocancel；
        ``icon``: info / warning / error / question。
        返回值: ok / cancel / yes / no。点关闭按钮等同于 cancel/no。
        """
        self._flush_patches()
        if self._host is None:
            raise RuntimeError("宿主尚未启动，无法弹出消息框")

        self._msgbox_seq += 1
        request_id = f"m{self._msgbox_seq}"
        host = self._host
        host.send(protocol.message_box(
            request_id, title, text, buttons, icon, session=session))

        deadline = None if timeout is None else time.monotonic() + timeout
        while True:
            remaining = None if deadline is None else deadline - time.monotonic()
            if remaining is not None and remaining <= 0:
                raise HostTimeout(f"消息框超时（{timeout}s）")
            try:
                message = host.recv(timeout=min(remaining, 0.1) if remaining is not None else 0.1)
            except HostTimeout:
                continue

            if (message.get("t") == "messageBoxResult"
                    and message.get("id") == request_id):
                return str(message.get("value", "cancel"))
            if message.get("t") == "bye":
                self._graceful = True
                self._running = False
                raise HostExited("宿主在消息框期间退出", host.exit_code, host.stderr_text)
            self._inbox.append(message)

    def _typed_result(
        self,
        message_type: str,
        request_id: str,
        sent_message: dict[str, Any],
        *,
        timeout: float | None,
        what: str,
    ) -> dict[str, Any]:
        """等待一条带 id 的应答消息，事件暂存、超时与宿主退出统一处理。

        供 font_dialog / input_dialog / clipboard 共用——它们的等待循环
        和 messagebox/file_dialog 完全同构，只是回包类型不同。返回原始
        消息 dict，调用方自己取字段。
        """
        host = self._host
        if host is None:
            raise RuntimeError(f"宿主尚未启动，无法弹出{what}")
        host.send(sent_message)

        deadline = None if timeout is None else time.monotonic() + timeout
        while True:
            remaining = None if deadline is None else deadline - time.monotonic()
            if remaining is not None and remaining <= 0:
                raise HostTimeout(f"{what}超时（{timeout}s）")
            try:
                message = host.recv(timeout=min(remaining, 0.1) if remaining is not None else 0.1)
            except HostTimeout:
                continue

            if message.get("t") == message_type and message.get("id") == request_id:
                return message
            if message.get("t") == "bye":
                self._graceful = True
                self._running = False
                raise HostExited(f"宿主在{what}期间退出", host.exit_code, host.stderr_text)
            self._inbox.append(message)

    def font_dialog(
        self,
        *,
        family: str | None = None,
        size: float | None = None,
        bold: bool | None = None,
        italic: bool | None = None,
        timeout: float | None = 300.0,
        session: str = "main",
    ) -> dict[str, Any] | None:
        """打开系统字体对话框，同步返回选中的字体信息。

        返回 ``{"family", "size", "bold", "italic"}``；用户取消返回 ``None``。
         ``size`` 单位是磅。传 ``timeout=None`` 可无限等。
        """
        self._flush_patches()
        self._dialog_seq += 1
        rid = f"d{self._dialog_seq}"
        answer = self._typed_result(
            "fontDialogResult",
            rid,
            protocol.font_dialog(rid, family=family, size=size, bold=bold,
                                 italic=italic, session=session),
            timeout=timeout,
            what="字体对话框",
        )
        if not answer.get("ok", False):
            return None
        return {
            "family": str(answer.get("family") or ""),
            "size": float(answer.get("size") or 0.0),
            "bold": bool(answer.get("bold", False)),
            "italic": bool(answer.get("italic", False)),
        }

    def input_dialog(
        self,
        title: str,
        text: str = "",
        *,
        buttons: str = "okcancel",
        timeout: float | None = 300.0,
        session: str = "main",
    ) -> str | None:
        """弹出自绘输入对话框，同步返回输入的文本。

        外观和消息框一致，只是把图标与文字换成输入框；``text`` 是初始值。
        返回输入字符串；用户取消返回 ``None``。``buttons`` 取 ok/okcancel。
        """
        self._flush_patches()
        self._dialog_seq += 1
        rid = f"d{self._dialog_seq}"
        answer = self._typed_result(
            "inputDialogResult",
            rid,
            protocol.input_dialog(rid, title, text, buttons=buttons, session=session),
            timeout=timeout,
            what="输入对话框",
        )
        if not answer.get("ok", False):
            return None
        return str(answer.get("value") or "")

    def clip_set(self, text: str, *, timeout: float | None = 5.0, session: str = "main") -> None:
        """把文本写入系统剪贴板。失败抛 :class:`UiError`。"""
        self._flush_patches()
        self._dialog_seq += 1
        rid = f"d{self._dialog_seq}"
        answer = self._typed_result(
            "clipboardResult",
            rid,
            protocol.clipboard(rid, "set", text, session=session),
            timeout=timeout,
            what="剪贴板写入",
        )
        if not answer.get("ok", False):
            raise UiError("clipboard", str(answer.get("error") or "写入剪贴板失败"))

    def clip_get(self, *, timeout: float | None = 5.0, session: str = "main") -> str:
        """从系统剪贴板读取文本；剪贴板为空返回空字符串。"""
        self._flush_patches()
        self._dialog_seq += 1
        rid = f"d{self._dialog_seq}"
        answer = self._typed_result(
            "clipboardResult",
            rid,
            protocol.clipboard(rid, "get", session=session),
            timeout=timeout,
            what="剪贴板读取",
        )
        if not answer.get("ok", False):
            raise UiError("clipboard", str(answer.get("error") or "读取剪贴板失败"))
        return str(answer.get("text") or "")

    def _shutdown(self) -> None:
        self._flush_patches()
        host = self._host
        self._host = None
        self._rendered = False
        self._running = False
        self._deferred_templates.clear()

        # 默认单例不能继续指向已经关掉的 App：否则 Window() 会拿到死实例，
        # 新建控件的补丁被静默丢弃（不报错也不显示）。
        if App._default is self:
            App._default = None

        if host is None:
            return
        if not self._graceful:
            try:
                host.send(protocol.close(0))
            except Exception:  # noqa: BLE001
                pass
        host.close()

    # ------------------------------------------------------------------
    # 内部注册表（供 Widget 调用）
    # ------------------------------------------------------------------

    def _alloc_session_id(self) -> str:
        self._session_seq += 1
        return f"w{self._session_seq}"

    def _alloc_node_id(self) -> str:
        node_id = f"n{self._node_seq}"
        self._node_seq += 1
        return node_id

    def _register_template(self, template: Any) -> None:
        """登记模板。重复名字以最后一次为准（和宿主 TemplateRegistry 一致）。"""
        self._templates = [t for t in self._templates if t.name != template.name]
        self._templates.append(template)
        # 宿主已启动就立刻下发；否则等 mainloop 启动前统一 define
        if self._host is not None and self._rendered:
            self._host.send(template.define_message())

    def _send_template_defines(self) -> None:
        """mainloop 启动后、render 之前把所有模板定义下发。"""
        if self._host is None:
            return
        for template in self._templates:
            self._host.send(template.define_message())

    def _flush_deferred_templates(self) -> None:
        """render 之后展开宿主启动前声明的模板实例。

        这些实例在 ``instantiate()`` 时还拿不到宿主，所以只登记了请求记录和
        代理。现在父容器已在宿主里建好、模板也已 define，按声明顺序逐条发送
        templateInstance 并同步等回执。回执里的真实 id 和事先分配的一致。
        """
        if not self._deferred_templates:
            return
        host = self._host
        if host is None:
            return

        pending = self._deferred_templates
        self._deferred_templates = []  # 先清空，避免回执等待期间被重入

        # 同一父容器的实例按顺序插入：基准 index 是声明时记录的父容器子数，
        # 每展开一个就 +1，否则多个实例会叠在同一个位置上互相挤。
        parent_index: dict[tuple[str, str], int] = {}
        for record, _instance in pending:
            key = (record["session"], record["parent"])
            base = parent_index.get(key)
            if base is None:
                base = record["index"]
            parent_index[key] = base + 1

            self._flush_patches()
            host.send(protocol.template_instance(
                record["request_id"],
                record["name"],
                record["parent"],
                record["id_map"],
                index=base,
                props=record["overrides"] or None,
                session=record["session"],
            ))

            deadline = record.get("timeout")
            if deadline is not None:
                deadline = time.monotonic() + deadline
            while True:
                remaining = None if deadline is None else deadline - time.monotonic()
                if remaining is not None and remaining <= 0:
                    raise TimeoutError(
                        f"模板 \"{record['name']}\" 实例化超时（{record.get('timeout')}s）")
                try:
                    message = host.recv(
                        timeout=min(remaining, 0.1) if remaining is not None else 0.1)
                except Exception:
                    continue
                if (message.get("t") == "templateInstanceResult"
                        and message.get("id") == record["request_id"]):
                    if not message.get("ok", False):
                        raise RuntimeError(
                            f"模板 \"{record['name']}\" 实例化失败: "
                            f"{message.get('error', '未知错误')}")
                    break
                if message.get("t") == "bye":
                    self._graceful = True
                    self._running = False
                    raise RuntimeError("宿主在模板实例化期间退出")
                self._inbox.append(message)

            # 展开完成，清掉延迟标记：之后运行期的 configure 应直接发 patch，
            # 而不是继续攒进已经发出去的 overrides。
            for proxy in _instance._proxies.values():
                proxy.__dict__.pop("_template_deferred", None)
                proxy.__dict__.pop("_template_local_id", None)

    def _register_node(self, widget: Any) -> None:
        self._nodes[widget._id] = widget
        session = getattr(widget, "_session", "main")
        self._session_of_node[widget._id] = session

    def _unregister_node(self, node_id: str) -> None:
        self._nodes.pop(node_id, None)
        self._session_of_node.pop(node_id, None)

    def _register_handler(self, handler: Callable[..., Any]) -> str:
        self._handler_seq += 1
        handler_id = f"h{self._handler_seq}"
        self._handlers[handler_id] = handler
        return handler_id

    def _unregister_handler(self, handler_id: str) -> None:
        self._handlers.pop(handler_id, None)

    # ------------------------------------------------------------------
    # 全局样式表
    # ------------------------------------------------------------------
    def set_stylesheet(self, text: str | None) -> None:
        """设置全局 QSS 样式表，立即重刷宿主里所有已创建控件。

        Python 只保存并转发原始文本；选择器、层叠、伪状态、值转换都在
        宿主 C# 样式引擎里完成。传 ``None`` 或空串清空。
        """
        self._stylesheet_text = text or ""
        if self._host is not None:
            self._host.send(protocol.set_stylesheet(self._stylesheet_text))

    def bind_pui(self, name: str, func: Callable[..., Any]) -> None:
        """按名挂接 .pui 顶层 ``callbacks`` 声明的回调。"""
        self._pui_callbacks[name] = func

    def import_pui(self, path: str) -> None:
        """把 .pui 绝对路径交给宿主导入；宿主启动前调用会缓存到 mainloop。"""
        abs_path = os.path.abspath(path)
        if self._host is None:
            self._pui_imports.append(abs_path)
            return
        self._pui_pending_paths.add(abs_path)
        self._host_send(protocol.import_pui(abs_path))

    def _flush_pui_imports(self) -> None:
        pending = self._pui_imports
        self._pui_imports = []
        for path in pending:
            self._pui_pending_paths.add(path)
            self._host_send(protocol.import_pui(path))

    def _unregister_subtree(self, widget: Any) -> None:
        for child in getattr(widget, "_children", ()):
            self._unregister_subtree(child)
        self._unregister_node(widget._id)

    def _dispatch_pui_imported(self, message: dict[str, Any]) -> None:
        """宿主回报 .pui 节点清单：同步 Python 控件树、挂接回调、双向校验回调名。"""
        path = str(message.get("path", ""))
        self._pui_pending_paths.discard(path)
        session = str(message.get("session", "main"))
        root_id = str(message.get("root", ""))
        nodes = message.get("nodes") or []
        declared = list(message.get("callbacks") or [])
        bound = self._pui_callbacks

        # 少挂、多挂都报 warn：.pui 声明的回调名与 bind_pui 的键必须一致
        missing = [n for n in declared if n not in bound]
        extra = [n for n in bound if n not in declared]
        if missing:
            self._dispatch_warning({
                "message": f".pui 回调未挂接: {', '.join(missing)}（请用 bind_pui 挂接）"})
        if extra:
            self._dispatch_warning({
                "message": f"bind_pui 挂接了 .pui 未声明的回调: {', '.join(extra)}"})

        master = self._windows.get(session) or self._window
        if master is None:
            return

        # 导入替换整棵 UI：先清掉上一次导入建的代理
        for child in list(master._children):
            self._unregister_subtree(child)
        master._children.clear()

        from .widgets import Widget

        proxies: dict[str, Any] = {}
        for spec in nodes:
            nid = str(spec.get("id", ""))
            if not nid:
                continue
            proxy = Widget._proxy(self, nid, str(spec.get("type", "")), session)
            proxies[nid] = proxy
            for event_name, callback_name in (spec.get("events") or {}).items():
                fn = bound.get(str(callback_name))
                if fn is not None:
                    proxy._handler_ids[str(event_name)] = self._register_handler(fn)

        for spec in nodes:
            proxy = proxies.get(str(spec.get("id", "")))
            if proxy is None:
                continue
            for cid in spec.get("children") or []:
                child = proxies.get(str(cid))
                if child is not None:
                    child._parent = proxy
                    proxy._children.append(child)

        root_proxy = proxies.get(root_id)
        if root_proxy is not None:
            root_proxy._parent = master
            master._children.append(root_proxy)

    def _on_node_added(self, parent: Any, child: Any) -> None:
        """控件树变化时同步给宿主。首次渲染前只改本地状态，不发消息。"""
        if not self._rendered or self._host is None:
            return
        index = len(parent._children) - 1
        ops: list[dict[str, Any]] = []
        child._collect_insert_ops(parent._id, index, ops)
        self._send_patch(ops)

    def _send_patch(self, ops: list[dict[str, Any]]) -> None:
        """进入 16ms 合并窗口，而不是立刻发一条消息。

        ``query`` / ``invoke`` / ``dialog`` / ``close`` / ``micro`` 之前都会
        强制 flush，保证「先改属性再读回来」的因果顺序不被窗口打乱。
        """
        if not ops or not self._rendered or self._host is None:
            return
        self._merge_pending(ops)
        self._schedule_flush()

    def _send_invoke(self, node_id: str, method: str, args: dict[str, Any] | None = None) -> None:
        if self._host is None:
            return
        # invoke 常紧跟在 insert / set 之后（例如插入节点后立刻 focus），
        # 不 flush 的话宿主会先执行 invoke、再看到节点，报 unknown-node。
        self._flush_patches()
        session = self._session_of_node.get(str(node_id), "main")
        self._host.send(protocol.invoke(node_id, method, args, session=session))

    # ------------------------------------------------------------------
    # 上下文管理
    # ------------------------------------------------------------------

    def __enter__(self) -> App:
        self.start()
        return self

    def __exit__(self, *exc_info: object) -> None:
        self._shutdown()
