using System.Text.Json.Nodes;

namespace UniieWinUI3.Host.Protocol;

public sealed class WindowSpec
{
    public string? Title { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public double? MinWidth { get; set; }
    public double? MinHeight { get; set; }
    public bool? Resizable { get; set; }
    public bool? Center { get; set; }

    public double? X { get; set; }

    public double? Y { get; set; }

    public string? Icon { get; set; }

    public bool? AlwaysOnTop { get; set; }

    public bool? MaximizeRequestable { get; set; }

    public bool? ReturnButton { get; set; }

    public bool? TextInputBox { get; set; }

    public bool? MoreButton { get; set; }

    public System.Text.Json.Nodes.JsonArray? MoreMenu { get; set; }

    public string? TextInputIcon { get; set; }

    public bool? HideTitleBar { get; set; }

    public bool? Minimizable { get; set; }
    public bool? Maximizable { get; set; }

    public bool? Maximized { get; set; }

    public bool? Scroll { get; set; }

    public string? Theme { get; set; }

    public string? Backdrop { get; set; }

    public string? Parent { get; set; }

    public string? Layer { get; set; }
}

public sealed class NodeSpec
{
    public string Id { get; set; } = "";

    public string Type { get; set; } = "";

    public JsonObject Props { get; set; } = new();

    public List<string>? Children { get; set; }

    public Dictionary<string, string>? Events { get; set; }
}

public enum PatchOpKind
{
    Set,

    Insert,

    Remove,

    Move,

    Window,
}

public sealed class PatchOp
{
    public PatchOpKind Kind { get; init; }

    public string? Id { get; init; }

    public string? Parent { get; init; }

    public int Index { get; init; }

    public JsonObject? Props { get; init; }

    public Dictionary<string, string>? Events { get; init; }

    public NodeSpec? Node { get; init; }
}
