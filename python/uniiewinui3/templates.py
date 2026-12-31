"""控件模板：Python 声明模板，宿主 C# 负责拆解展开。

模板是一组带「局部 id」的节点声明。Python 只负责登记模板和给每次实例化
分配真实 node id；真正的建节点、套属性、组装父子、挂事件都在宿主完成，
走的是和 render/insert 完全相同的管线。

典型用法::

    tpl = ui.Template("card",
        ui.TNode("box", "Column", padding=12, children=["title", "sub"]),
        ui.TNode("title", "Label", font_size=16, weight="semibold"),
        ui.TNode("sub", "Label", foreground="#888"),
    )

    card = tpl.instantiate(win, title={"text": "标题"}, sub={"text": "副标题"})
    card.node("title").configure(text="改标题")

不会自动调用 ``define()``——要确保宿主已收到模板定义再实例化。
``ui.App`` 会在 mainloop 启动前统一 define 所有已创建的模板。
"""

from __future__ import annotations

from typing import Any

from . import protocol
from .widgets import Widget

__all__ = ["TNode", "Template", "TemplateInstance"]


class TNode:
    """模板里的一个节点声明。``id`` 是局部 id，实例化时映射到真实节点 id。"""

    def __init__(
        self,
        id: str,
        widget: Any,
        *props: Any,
        children: list[str] | None = None,
        **kwargs: Any,
    ) -> None:
        if not id or not isinstance(id, str):
            raise ValueError("模板节点 id 必须是非空字符串")
        self.id = id
        # 允许传控件类（取 _type）或直接传类型名字符串
        if isinstance(widget, str):
            self.type = widget
        else:
            self.type = getattr(widget, "_type", None)
            if self.type is None:
                raise TypeError(f"{widget!r} 不是控件类或类型名")
        self.children = list(children) if children else None
        # 位置参数 props 是 dict，合并进 kwargs
        merged: dict[str, Any] = {}
        for p in props:
            if not isinstance(p, dict):
                raise TypeError("TNode 的位置参数属性必须是 dict")
            merged.update(p)
        merged.update(kwargs)
        from .widgets import build_props

        self.props = build_props(merged)

    def to_spec(self) -> dict[str, Any]:
        spec: dict[str, Any] = {"id": self.id, "type": self.type}
        if self.props:
            spec["props"] = self.props
        if self.children:
            spec["children"] = self.children
        return spec


class Template:
    """一个控件模板：名字 + 节点声明。实例化走宿主的拆解展开。"""

    def __init__(
        self,
        name: str,
        *nodes: TNode,
        root: str | None = None,
        session: str = "main",
    ) -> None:
        if not name or not isinstance(name, str):
            raise ValueError("模板名必须是非空字符串")
        if not nodes:
            raise ValueError("模板至少要有一个节点")
        self.name = name
        self.nodes: list[TNode] = list(nodes)
        self.session = session

        ids = [n.id for n in nodes]
        if len(ids) != len(set(ids)):
            raise ValueError(f"模板 \"{name}\" 里有重复的局部 id")

        # root 缺省：谁不作为别人的 child 就是根
        child_ids = {c for n in nodes for c in (n.children or [])}
        roots = [n.id for n in nodes if n.id not in child_ids]
        if root is None:
            if len(roots) != 1:
                raise ValueError(
                    f"模板 \"{name}\" 的根节点不唯一（{roots}），请显式指定 root="
                )
            self.root = roots[0]
        else:
            if root not in ids:
                raise ValueError(f"模板 \"{name}\" 的 root={root!r} 不在节点列表里")
            self.root = root

        # 校验 children 引用都存在
        for n in nodes:
            for c in n.children or []:
                if c not in ids:
                    raise ValueError(f"模板 \"{name}\" 的 {n.id} 引用了不存在的子节点 {c}")

        # 登记到默认 App，mainloop 前统一下发 define
        from .app import App

        self._app = App.default()
        self._app._register_template(self)

    def define_message(self) -> dict[str, Any]:
        return protocol.template_define(
            self.name,
            self.root,
            [n.to_spec() for n in self.nodes],
        )

    def instantiate(
        self,
        master: Any,
        *,
        props: dict[str, dict[str, Any]] | None = None,
        timeout: float = 5.0,
    ) -> "TemplateInstance":
        """实例化模板，挂到 master 下。``props`` 按局部 id 覆盖属性。

        返回实例对象，用 ``.node(局部id)`` 取子控件代理做后续配置/绑定。
        """
        app = self._app
        host = app._host
        session = getattr(master, "_session", "main")

        # 每个模板节点分配一个真实 id，建立局部→真实映射
        id_map = {n.id: app._alloc_node_id() for n in self.nodes}
        app._template_seq += 1
        request_id = f"t{app._template_seq}"

        # props 用 build_props 翻译 snake_case → camelCase
        from .widgets import build_props

        overrides = (
            {local: build_props(p) for local, p in props.items()}
            if props
            else None
        )

        index = -1
        if hasattr(master, "_children"):
            index = len(master._children)

        record = {
            "request_id": request_id,
            "name": self.name,
            "parent": master._id,
            "id_map": id_map,
            "index": index,
            "overrides": overrides or {},
            "session": session,
            "timeout": timeout,
        }

        if host is None or not app._rendered:
            # 声明期：宿主还没起来/还没 render。先建代理并登记请求，
            # 等 mainloop 在 render 之后统一展开。代理上的 configure 会把
            # 属性攒进 record["overrides"]，届时一起下发。
            instance = self._make_proxies(app, session, id_map, record)
            app._deferred_templates.append((record, instance))
            return instance

        # 运行期：宿主已就绪，走同步往返立即展开。
        app._flush_patches()
        host.send(protocol.template_instance(
            request_id,
            self.name,
            master._id,
            id_map,
            index=index,
            props=overrides,
            session=session,
        ))

        import time

        deadline = None if timeout is None else time.monotonic() + timeout
        while True:
            remaining = None if deadline is None else deadline - time.monotonic()
            if remaining is not None and remaining <= 0:
                raise TimeoutError(f"模板 \"{self.name}\" 实例化超时（{timeout}s）")
            try:
                message = host.recv(
                    timeout=min(remaining, 0.1) if remaining is not None else 0.1)
            except Exception:
                continue
            if (message.get("t") == "templateInstanceResult"
                    and message.get("id") == request_id):
                if not message.get("ok", False):
                    raise RuntimeError(
                        f"模板 \"{self.name}\" 实例化失败: {message.get('error', '未知错误')}")
                break
            if message.get("t") == "bye":
                app._graceful = True
                app._running = False
                raise RuntimeError("宿主在模板实例化期间退出")
            app._inbox.append(message)

        return self._make_proxies(app, session, id_map)

    def _make_proxies(
        self,
        app: Any,
        session: str,
        id_map: dict[str, str],
        deferred: dict[str, Any] | None = None,
    ) -> "TemplateInstance":
        """建 Python 侧代理。宿主已按 id_map 建好节点，这里只做 id 登记，
        不 adopt、不发 patch，避免和宿主的树重复。

        ``deferred`` 不为 None 时给代理打标记，configure 会把属性攒进该记录。
        """
        proxies: dict[str, Widget] = {}
        for n in self.nodes:
            real_id = id_map[n.id]
            proxy = Widget._proxy(app, real_id, n.type, session)
            if deferred is not None:
                proxy.__dict__["_template_deferred"] = deferred
                proxy.__dict__["_template_local_id"] = n.id
            proxies[n.id] = proxy

        root = proxies[self.root]
        return TemplateInstance(self, None, root, proxies, id_map)


class TemplateInstance:
    """一次模板实例化的结果。``node(局部id)`` 取子控件代理。"""

    def __init__(
        self,
        template: Template,
        master: Any,
        root: Widget,
        proxies: dict[str, Widget],
        id_map: dict[str, str],
    ) -> None:
        self._template = template
        self._master = master
        self._root = root
        self._proxies = proxies
        self._id_map = id_map

    @property
    def root(self) -> Widget:
        """实例根节点代理。"""
        return self._root

    def node(self, local_id: str) -> Widget:
        """按模板局部 id 取对应的控件代理。"""
        if local_id not in self._proxies:
            raise KeyError(
                f"模板 \"{self._template.name}\" 没有局部 id {local_id!r}")
        return self._proxies[local_id]

    def configure(self, local_id: str, **kwargs: Any) -> None:
        """按局部 id 配置一个节点的属性（便捷写法）。"""
        self.node(local_id).configure(**kwargs)
