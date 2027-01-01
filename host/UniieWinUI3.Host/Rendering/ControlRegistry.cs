using System.Text.Json.Nodes;
using UniieWinUI3.Host;
using Microsoft.UI.Xaml;

namespace UniieWinUI3.Host.Rendering;

internal static class ControlRegistry
{
    public delegate FrameworkElement Factory(string nodeId, JsonObject? props, Action<string> warn);

    private static readonly Dictionary<string, Factory> Factories = new(StringComparer.Ordinal);

    static ControlRegistry()
    {
        NodeFactory.RegisterBuiltins(Register);
        ExtendedControls.RegisterBuiltins(Register);
    }

    public static void Register(string type, Factory factory)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new ArgumentException(L.Get("控件类型名不能为空"), nameof(type));
        }
        ArgumentNullException.ThrowIfNull(factory);
        Factories[type] = factory;
    }

    public static bool TryCreate(
        string type, string nodeId, JsonObject? props, Action<string> warn,
        out FrameworkElement element)
    {
        if (Factories.TryGetValue(type, out var factory))
        {
            element = factory(nodeId, props, warn);
            return true;
        }

        element = null!;
        return false;
    }

    public static IReadOnlyCollection<string> RegisteredTypes => Factories.Keys;
}
