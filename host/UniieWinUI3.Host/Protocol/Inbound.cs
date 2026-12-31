using System.Text.Json;
using System.Text.Json.Nodes;

namespace UniieWinUI3.Host.Protocol;

/// <summary>Python → Host 的消息。</summary>
public abstract record InboundMessage;

public sealed record HelloMessage : InboundMessage
{
    public required int Protocol { get; init; }
    public required string Client { get; init; }
    public int? Pid { get; init; }
}

public sealed record RenderMessage : InboundMessage
{
    /// <summary>目标会话 id，缺省 main。首帧带新 id 时宿主会新建窗口。</summary>
    public string Session { get; init; } = "main";

    public required long Rev { get; init; }
    public required WindowSpec Window { get; init; }
    public required string Root { get; init; }

    /// <summary>扁平节点列表，父子关系由 NodeSpec.Children 表达。</summary>
    public required List<NodeSpec> Nodes { get; init; }

    /// <summary>.pui 顶层声明的回调名清单；仅静态文件导入时使用。</summary>
    public List<string>? Callbacks { get; init; }
}

/// <summary>从 stdin 导入 .pui 文件作为界面。path 由 Python 端转成绝对路径，宿主直接读文件。</summary>
public sealed record ImportPuiMessage : InboundMessage
{
    public required string Path { get; init; }
}

public sealed record PatchMessage : InboundMessage
{
    public string Session { get; init; } = "main";

    public required long Rev { get; init; }

    /// <summary>按数组顺序依次应用，操作之间允许有依赖。</summary>
    public required List<PatchOp> Ops { get; init; }
}

public sealed record InvokeMessage : InboundMessage
{
    public string Session { get; init; } = "main";

    public required string Id { get; init; }
    public required string Method { get; init; }
    public JsonObject? Args { get; init; }
}

/// <summary>
/// 同步读取一个运行时值。invoke 是「让宿主做事」的单向命令，
/// 没有返回值；query 补的是「问宿主要一个值」这半边。
/// </summary>
public sealed record QueryMessage : InboundMessage
{
    public string Session { get; init; } = "main";

    /// <summary>请求 id，回包原样带回，便于并发时配对。</summary>
    public required string Id { get; init; }

    /// <summary>目标节点 id；窗口级查询传根节点 id。</summary>
    public required string Node { get; init; }

    /// <summary>要读的键，如 actualWidth / text / windowState。</summary>
    public required string Key { get; init; }

    public JsonObject? Args { get; init; }
}

/// <summary>弹出模态对话框。主要用于调试和演示，会阻塞窗口交互。</summary>
public sealed record DialogMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public string Title { get; init; } = "提示";
    public string Body { get; init; } = "";

    /// <summary>info / warn / error</summary>
    public string? Kind { get; init; }
}

/// <summary>WinUI 3 自绘消息框，宿主回 messageBoxResult 带按下的按钮值。</summary>
public sealed record MessageBoxMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public required string Id { get; init; }
    public string Title { get; init; } = "提示";
    public string Text { get; init; } = "";
    public string Buttons { get; init; } = "ok";
    public string Icon { get; init; } = "info";
}

/// <summary>
/// 定义一个控件模板：一组带局部 id 的节点声明，存进宿主 TemplateRegistry。
/// 无应答——定义只是登记，真正展开在 templateInstance。
/// </summary>
public sealed record TemplateDefineMessage : InboundMessage
{
    public required string Name { get; init; }
    public required string Root { get; init; }
    public required List<NodeSpec> Nodes { get; init; }
}

/// <summary>
/// 实例化一个模板：idMap 把模板里的局部 id 映射到本次的真实节点 id。
/// propsOverride 按局部 id 给节点补/覆盖属性。宿主拆解模板后回 templateInstanceResult。
/// </summary>
public sealed record TemplateInstanceMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Parent { get; init; }
    public int Index { get; init; } = -1;
    public required Dictionary<string, string> IdMap { get; init; }
    public Dictionary<string, JsonObject>? PropsOverride { get; init; }
}

/// <summary>系统字体对话框（Win32 ChooseFont）。带 id，回 fontDialogResult。</summary>
public sealed record FontDialogMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public required string Id { get; init; }
    public string? Family { get; init; }
    public double? Size { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
}

/// <summary>自绘输入对话框（消息框骨架，内容换成输入框）。回 inputDialogResult。</summary>
public sealed record InputDialogMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public required string Id { get; init; }
    public string Title { get; init; } = "输入";
    public string Text { get; init; } = "";
    public string Buttons { get; init; } = "okcancel";
}

/// <summary>系统剪贴板读写。action 取 get/set，回 clipboardResult。</summary>
public sealed record ClipboardMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public required string Id { get; init; }
    public required string Action { get; init; }
    public string Text { get; init; } = "";
}

/// <summary>
/// 打开文件选择对话框（自绘，不用原生 Picker）。带 id，宿主回一条
/// <c>fileDialogResult</c> 配对——和 query/result 同一个同步读回模型：
/// invoke 只能单向做事，而文件选择必须把用户选中的路径带回来。
/// </summary>
public sealed record FileDialogMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    /// <summary>请求 id，回包原样带回。</summary>
    public required string Id { get; init; }

    /// <summary>open / openMultiple / save / folder。</summary>
    public required string Mode { get; init; }

    public string? Title { get; init; }
    public string? InitialDir { get; init; }
    public string? Filter { get; init; }
    public string? DefaultName { get; init; }
}

/// <summary>托盘图标操作：create / update / destroy。</summary>
public sealed record TrayMessage : InboundMessage
{
    public required string Action { get; init; }
    public required string Id { get; init; }
    public JsonObject? Spec { get; init; }
}

/// <summary>
/// 窗口级控制：hide / show / close / focus。
/// 与 close 协议命令不同，这里只关一个会话窗口，不结束整个宿主。
/// </summary>
public sealed record WindowActionMessage : InboundMessage
{
    public string Session { get; init; } = "main";
    public required string Action { get; init; }
}

/// <summary>
/// 设置全局 QSS 样式表。Python 端只传原始文本，解析/层叠/伪状态全在宿主 C# 完成。
/// </summary>
public sealed record SetStyleSheetMessage : InboundMessage
{
    public required string Text { get; init; }
}

public sealed record CloseMessage : InboundMessage
{
    public int Code { get; init; }
}

/// <summary>
/// 一段在宿主 UI 线程内执行的受限指令。
///
/// 这不是可执行 C# 代码：program 只是数据，由 MicroRuntime 按固定语义解释，
/// 指令白名单、数量上限、数值范围、时长上限都在这里和运行时双重校验。
/// 引入它是为了把「每帧一次跨进程往返」的动画改成「一条消息跑完整段」。
/// </summary>
public sealed record MicroMessage : InboundMessage
{
    public string Session { get; init; } = "main";

    public required string Id { get; init; }
    public required string Node { get; init; }
    public required JsonArray Program { get; init; }
    public bool Notify { get; init; }
}

/// <summary>
/// 本宿主不认识的消息类型。协议第 7 章规定「新增 op 不算不兼容变更」，
/// 因此未知 op 不能终止会话：回一条 warning 提醒版本错配，然后忽略。
/// 这样新 Python 配旧宿主时只是新功能不可用，而不是第一条 query 就把会话打死。
/// </summary>
public sealed record UnknownMessage : InboundMessage
{
    public required string Op { get; init; }
}

/// <summary>
/// 入站消息解析。所有校验都在这里做完，渲染层拿到的就是类型化的对象。
/// </summary>
public static class Inbound
{
    public static InboundMessage Parse(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            throw new ProtocolException("bad-json", "消息不是合法 JSON", inner: ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ProtocolException("bad-protocol", "消息必须是 JSON 对象");

            return RequireString(root, "op") switch
            {
                "hello" => ParseHello(root),
                "render" => ParseRender(root),
                "importPui" => ParseImportPui(root),
                "patch" => ParsePatch(root),
                "invoke" => ParseInvoke(root),
                "query" => ParseQuery(root),
                "micro" => ParseMicro(root),
                "templateDefine" => ParseTemplateDefine(root),
                "templateInstance" => ParseTemplateInstance(root),
                "dialog" => ParseDialog(root),
                "messageBox" => ParseMessageBox(root),
                "fontDialog" => ParseFontDialog(root),
                "inputDialog" => ParseInputDialog(root),
                "clipboard" => ParseClipboard(root),
                "fileDialog" => ParseFileDialog(root),
                "setStylesheet" => ParseSetStyleSheet(root),
                "close" => ParseClose(root),
                "windowAction" => ParseWindowAction(root),
                "tray" => ParseTray(root),
                // 新增 op 不算不兼容变更，旧端遇到新消息应当忽略而不是终止会话。
                // 字段缺失/类型错误走 bad-protocol：回一条 error 后跳过这一行，
                // 同样不终止——消息逐行分帧，坏一行不影响下一行。
                // 唯一致命的是 version-mismatch（见 Wire.IsFatal）。
                var op => new UnknownMessage { Op = op },
            };
        }
    }

    private static HelloMessage ParseHello(JsonElement e) => new()
    {
        Protocol = (int)RequireLong(e, "protocol"),
        Client = RequireString(e, "client"),
        Pid = (int?)TryLong(e, "pid"),
    };

    /// <summary>
    /// 解析 .pui 文件里的静态界面描述。格式与 render 消息一致，
    /// 但 rev / session 可省略（静态文件不需要版本号和会话路由）。
    /// </summary>
    public static RenderMessage ParsePui(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var e = doc.RootElement;
        if (e.ValueKind != JsonValueKind.Object)
        {
            throw new ProtocolException("bad-protocol", ".pui 根节点必须是 JSON 对象", null);
        }

        var nodesElement = RequireArray(e, "nodes");
        var nodes = new List<NodeSpec>(nodesElement.GetArrayLength());
        foreach (var n in nodesElement.EnumerateArray())
            nodes.Add(ParseNode(n));

        return new RenderMessage
        {
            Session = e.TryGetProperty("session", out var s)
                && s.ValueKind == JsonValueKind.String
                ? s.GetString() ?? "main"
                : "main",
            Rev = e.TryGetProperty("rev", out var r)
                && r.ValueKind == JsonValueKind.Number
                ? r.GetInt64()
                : 1,
            Window = ParseWindow(RequireElement(e, "window")),
            Root = RequireString(e, "root"),
            Nodes = nodes,
            Callbacks = e.TryGetProperty("callbacks", out var c)
                && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : new List<string>(),
        };
    }

    private static ImportPuiMessage ParseImportPui(JsonElement e) => new()
    {
        Path = RequireString(e, "path"),
    };

    private static RenderMessage ParseRender(JsonElement e)
    {
        var nodesElement = RequireArray(e, "nodes");
        var nodes = new List<NodeSpec>(nodesElement.GetArrayLength());
        foreach (var n in nodesElement.EnumerateArray())
            nodes.Add(ParseNode(n));

        return new RenderMessage
        {
            Session = e.TryGetProperty("session", out var sessionElement)
                && sessionElement.ValueKind == JsonValueKind.String
                ? sessionElement.GetString() ?? "main"
                : "main",
            Rev = RequireLong(e, "rev"),
            Window = ParseWindow(RequireElement(e, "window")),
            Root = RequireString(e, "root"),
            Nodes = nodes,
        };
    }

    private static PatchMessage ParsePatch(JsonElement e)
    {
        var opsElement = RequireArray(e, "ops");
        var ops = new List<PatchOp>(opsElement.GetArrayLength());
        foreach (var o in opsElement.EnumerateArray())
            ops.Add(ParseOp(o));

        return new PatchMessage
        {
            Session = TryString(e, "session") ?? "main",
            Rev = RequireLong(e, "rev"),
            Ops = ops,
        };
    }

    private static InvokeMessage ParseInvoke(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Id = RequireString(e, "id"),
        Method = RequireString(e, "method"),
        Args = e.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object
            ? ToJsonObject(a)
            : null,
    };

    private static QueryMessage ParseQuery(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Id = RequireString(e, "id"),
        Node = RequireString(e, "node"),
        Key = RequireString(e, "key"),
        Args = e.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object
            ? ToJsonObject(a)
            : null,
    };

    private static TrayMessage ParseTray(JsonElement e) => new()
    {
        Action = RequireString(e, "action"),
        Id = RequireString(e, "id"),
        Spec = e.TryGetProperty("spec", out var spec) && spec.ValueKind == JsonValueKind.Object
            ? ToJsonObject(spec)
            : null,
    };

    private static WindowActionMessage ParseWindowAction(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Action = RequireString(e, "action"),
    };

    private static SetStyleSheetMessage ParseSetStyleSheet(JsonElement e) => new()
    {
        Text = TryString(e, "text") ?? string.Empty,
    };

    private static CloseMessage ParseClose(JsonElement e) => new()
    {
        Code = (int)(TryLong(e, "code") ?? 0),
    };

    /// <summary>
    /// 解析 micro 指令序列。这里只做**形状**校验，语义校验（白名单、数值范围、
    /// 时长上限、节点是否存在）由 MicroRuntime 在 UI 线程再做一次。
    /// 校验失败一律回非致命的 bad-micro，不让一条坏指令终止整个会话。
    /// </summary>
    private static MicroMessage ParseMicro(JsonElement e)
    {
        var id = RequireString(e, "id");
        var node = RequireString(e, "node");
        var ops = RequireArray(e, "program");

        if (ops.GetArrayLength() == 0)
            throw new ProtocolException("bad-micro", "micro program 不能为空", id);
        if (ops.GetArrayLength() > 64)
            throw new ProtocolException("bad-micro", "micro program 超过 64 条指令上限", id);

        var program = new JsonArray();
        foreach (var op in ops.EnumerateArray())
        {
            if (op.ValueKind != JsonValueKind.Object
                || !op.TryGetProperty("i", out var instruction)
                || instruction.ValueKind != JsonValueKind.String)
            {
                throw new ProtocolException("bad-micro", "micro 指令必须是带 i 字段的对象", id);
            }

            // 必须复制：JsonElement 在 using(doc) 结束后就失效了
            program.Add(JsonNode.Parse(op.GetRawText()));
        }

        return new MicroMessage
        {
            // micro 必须按会话路由：非 main 窗口的节点只能由它自己的
            // MicroRuntime 执行，否则找不到节点，甚至错写到 main 的同名节点。
            Session = TryString(e, "session") ?? "main",
            Id = id,
            Node = node,
            Program = program,
            Notify = TryBool(e, "notify") ?? false,
        };
    }

    private static DialogMessage ParseDialog(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Title = TryString(e, "title") ?? "提示",
        Body = TryString(e, "body") ?? "",
        Kind = TryString(e, "kind"),
    };

    private static MessageBoxMessage ParseMessageBox(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Id = RequireString(e, "id"),
        Title = TryString(e, "title") ?? "提示",
        Text = TryString(e, "text") ?? "",
        Buttons = TryString(e, "buttons") ?? "ok",
        Icon = TryString(e, "icon") ?? "info",
    };

    private static FontDialogMessage ParseFontDialog(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Id = RequireString(e, "id"),
        Family = TryString(e, "family"),
        Size = TryDouble(e, "size"),
        Bold = TryBool(e, "bold"),
        Italic = TryBool(e, "italic"),
    };

    private static InputDialogMessage ParseInputDialog(JsonElement e) => new()
    {
        Session = TryString(e, "session") ?? "main",
        Id = RequireString(e, "id"),
        Title = TryString(e, "title") ?? "输入",
        Text = TryString(e, "text") ?? "",
        Buttons = TryString(e, "buttons") ?? "okcancel",
    };

    private static ClipboardMessage ParseClipboard(JsonElement e)
    {
        var action = RequireString(e, "action").ToLowerInvariant();
        if (action is not ("get" or "set"))
        {
            throw new ProtocolException("bad-protocol", $"未知的剪贴板动作 \"{action}\"");
        }
        return new ClipboardMessage
        {
            Session = TryString(e, "session") ?? "main",
            Id = RequireString(e, "id"),
            Action = action,
            Text = TryString(e, "text") ?? "",
        };
    }

    private static FileDialogMessage ParseFileDialog(JsonElement e)
    {
        var rawMode = RequireString(e, "mode").ToLowerInvariant();
        // 模式白名单 + 归一化：拼错就回非致命 bad-protocol，
        // 而不是打开一个行为未知的窗。归一化后 SystemFilePicker 直接用规范值判断。
        var mode = rawMode switch
        {
            "open" => "open",
            "openmultiple" => "openMultiple",
            "save" => "save",
            "folder" => "folder",
            _ => throw new ProtocolException("bad-protocol", $"未知的文件对话框模式 \"{rawMode}\""),
        };

        return new FileDialogMessage
        {
            Session = TryString(e, "session") ?? "main",
            Id = RequireString(e, "id"),
            Mode = mode,
            Title = TryString(e, "title"),
            InitialDir = TryString(e, "initialDir"),
            Filter = TryString(e, "filter"),
            DefaultName = TryString(e, "defaultName"),
        };
    }

    private static WindowSpec ParseWindow(JsonElement e)
    {
        var spec = new WindowSpec();
        spec.Title = TryString(e, "title");
        spec.Width = TryDouble(e, "width");
        spec.Height = TryDouble(e, "height");
        spec.MinWidth = TryDouble(e, "minWidth");
        spec.MinHeight = TryDouble(e, "minHeight");
        spec.Resizable = TryBool(e, "resizable");
        spec.Center = TryBool(e, "center");
        spec.X = TryDouble(e, "x");
        spec.Y = TryDouble(e, "y");
        spec.Icon = TryString(e, "icon");
        spec.AlwaysOnTop = TryBool(e, "alwaysOnTop");
        spec.Minimizable = TryBool(e, "minimizable");
        spec.Maximizable = TryBool(e, "maximizable");
        // 标题栏最大化按钮的启用开关。漏解析会让 on_maximize_request()
        // 设置的 true 在首帧就丢失——mainloop 前调用时只有 render 这一条路，
        // 按钮于是永远灰着。
        spec.MaximizeRequestable = TryBool(e, "maximizeRequestable");
        spec.Maximized = TryBool(e, "maximized");
        // 「RetrunButtom」是早期示例里写错的拼写，收下以免静默失效
        spec.ReturnButton = TryBool(e, "returnButton") ?? TryBool(e, "RetrunButtom");
        spec.TextInputBox = TryBool(e, "textInputBox") ?? TryBool(e, "TextInputBox");
        spec.MoreButton = TryBool(e, "moreButton") ?? TryBool(e, "MoreButton");
        if (e.TryGetProperty("moreMenu", out var moreMenuElement)
            && moreMenuElement.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            spec.MoreMenu = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonArray>(
                moreMenuElement.GetRawText());
        }
        spec.TextInputIcon = TryString(e, "textInputIcon");
        spec.HideTitleBar = TryBool(e, "hideTitleBar");
        spec.Scroll = TryBool(e, "scroll");
        spec.Theme = TryString(e, "theme");
        spec.Backdrop = TryString(e, "backdrop");
        spec.Parent = TryString(e, "parent");
        spec.Layer = TryString(e, "layer");
        return spec;
    }

    private static TemplateDefineMessage ParseTemplateDefine(JsonElement e)
    {
        var nodesElement = RequireArray(e, "nodes");
        var nodes = new List<NodeSpec>(nodesElement.GetArrayLength());
        foreach (var n in nodesElement.EnumerateArray())
        {
            nodes.Add(ParseNode(n));
        }
        return new TemplateDefineMessage
        {
            Name = RequireString(e, "name"),
            Root = RequireString(e, "root"),
            Nodes = nodes,
        };
    }

    private static TemplateInstanceMessage ParseTemplateInstance(JsonElement e)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        if (e.TryGetProperty("ids", out var idsElement) && idsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var pair in idsElement.EnumerateObject())
            {
                if (pair.Value.ValueKind != JsonValueKind.String)
                {
                    throw new ProtocolException("bad-protocol", $"模板 id 映射 {pair.Name} 不是字符串");
                }
                ids[pair.Name] = pair.Value.GetString()!;
            }
        }

        Dictionary<string, JsonObject>? overrides = null;
        if (e.TryGetProperty("props", out var propsElement) && propsElement.ValueKind == JsonValueKind.Object)
        {
            overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var pair in propsElement.EnumerateObject())
            {
                if (pair.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new ProtocolException("bad-protocol", $"模板属性覆盖 {pair.Name} 不是对象");
                }
                overrides[pair.Name] = ToJsonObject(pair.Value);
            }
        }

        return new TemplateInstanceMessage
        {
            Session = TryString(e, "session") ?? "main",
            Id = RequireString(e, "id"),
            Name = RequireString(e, "name"),
            Parent = RequireString(e, "parent"),
            Index = e.TryGetProperty("index", out var indexElement)
                && indexElement.TryGetInt32(out var idx) ? idx : -1,
            IdMap = ids,
            PropsOverride = overrides,
        };
    }

    private static NodeSpec ParseNode(JsonElement e)
    {
        var node = new NodeSpec
        {
            Id = RequireString(e, "id"),
            Type = RequireString(e, "type"),
        };

        if (e.TryGetProperty("props", out var props) && props.ValueKind == JsonValueKind.Object)
            node.Props = ToJsonObject(props);

        if (e.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            node.Children = new List<string>(children.GetArrayLength());
            foreach (var c in children.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.String)
                    throw new ProtocolException("bad-protocol", $"节点 {node.Id} 的 children 含非字符串项");
                node.Children.Add(c.GetString()!);
            }
        }

        if (e.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Object)
            node.Events = TryEvents(e, "events");

        return node;
    }

    private static PatchOp ParseOp(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new ProtocolException("bad-op", "patch 操作必须是 JSON 对象");

        var t = RequireString(e, "t");
        return t switch
        {
            "set" => new PatchOp
            {
                Kind = PatchOpKind.Set,
                Id = RequireString(e, "id"),
                Props = RequireObject(e, "props"),
                Events = TryEvents(e, "events"),
            },
            "insert" => new PatchOp
            {
                Kind = PatchOpKind.Insert,
                Parent = RequireString(e, "parent"),
                Index = (int)RequireLong(e, "index"),
                Node = ParseNode(RequireElement(e, "node")),
            },
            "remove" => new PatchOp
            {
                Kind = PatchOpKind.Remove,
                Id = RequireString(e, "id"),
            },
            "move" => new PatchOp
            {
                Kind = PatchOpKind.Move,
                Id = RequireString(e, "id"),
                Parent = RequireString(e, "parent"),
                Index = (int)RequireLong(e, "index"),
            },
            "window" => new PatchOp
            {
                Kind = PatchOpKind.Window,
                Props = RequireObject(e, "props"),
            },
            _ => throw new ProtocolException("bad-op", $"未知 patch 操作 \"{t}\""),
        };
    }

    // ---- 字段读取辅助 ----

    /// <summary>
    /// 把 JsonElement 转成脱离 JsonDocument 生命周期的独立 JsonObject。
    /// 直接持有 element 会在 using 结束后变成非法访问，所以必须复制。
    /// </summary>
    private static JsonObject ToJsonObject(JsonElement e) =>
        (JsonObject)JsonNode.Parse(e.GetRawText(), null, default)!;

    private static JsonElement RequireElement(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
            throw new ProtocolException("bad-protocol", $"缺少必需字段 \"{name}\"");
        return v;
    }

    private static string RequireString(JsonElement e, string name)
    {
        var v = RequireElement(e, name);
        if (v.ValueKind != JsonValueKind.String)
            throw new ProtocolException("bad-protocol", $"字段 \"{name}\" 应为字符串");
        return v.GetString()!;
    }

    private static long RequireLong(JsonElement e, string name)
    {
        var v = RequireElement(e, name);
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var n))
            throw new ProtocolException("bad-protocol", $"字段 \"{name}\" 应为整数");
        return n;
    }

    private static JsonObject RequireObject(JsonElement e, string name)
    {
        var v = RequireElement(e, name);
        if (v.ValueKind != JsonValueKind.Object)
            throw new ProtocolException("bad-protocol", $"字段 \"{name}\" 应为对象");
        return ToJsonObject(v);
    }

    private static JsonElement RequireArray(JsonElement e, string name)
    {
        var v = RequireElement(e, name);
        if (v.ValueKind != JsonValueKind.Array)
            throw new ProtocolException("bad-protocol", $"字段 \"{name}\" 应为数组");
        return v;
    }

    private static Dictionary<string, string>? TryEvents(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Object)
            return null;

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in v.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String)
                throw new ProtocolException("bad-protocol", $"事件 \"{p.Name}\" 的 handler 必须是字符串");
            map[p.Name] = p.Value.GetString()!;
        }
        return map;
    }

    private static string? TryString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? TryDouble(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static long? TryLong(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    private static bool? TryBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : null;
}
