using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 控件类型注册表：把原来散在 NodeFactory / ExtendedControls 的 switch 变成可查表、可注册。
///
/// 工厂签名统一为 <c>(nodeId, props, warn) → FrameworkElement</c>。少数需要 nodeId 或
/// warn 的类型（WebView2 降级提示）靠这两个参数；其余用 <c>(_, _, _) =&gt;</c> 忽略。
///
/// 内置注册在静态构造里完成；<see cref="Register"/> 公开给将来可能的动态注册（插件 /
/// 模板自定义类型）使用。重复注册同名类型以最后一次为准，便于覆盖。
///
/// 未知类型不在这里兜底——由调用方 <see cref="NodeFactory.Create"/> 负责回占位块 + 告警，
/// 这样「注册表没有」和「渲染失败」两件事职责分开。
/// </summary>
internal static class ControlRegistry
{
    /// <summary>控件工厂委托。</summary>
    public delegate FrameworkElement Factory(string nodeId, JsonObject? props, Action<string> warn);

    private static readonly Dictionary<string, Factory> Factories = new(StringComparer.Ordinal);

    static ControlRegistry()
    {
        NodeFactory.RegisterBuiltins(Register);
        ExtendedControls.RegisterBuiltins(Register);
    }

    /// <summary>注册 / 覆盖一个控件类型。线程：仅启动期调用，不做并发保护。</summary>
    public static void Register(string type, Factory factory)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new ArgumentException("控件类型名不能为空", nameof(type));
        }
        ArgumentNullException.ThrowIfNull(factory);
        Factories[type] = factory;
    }

    /// <summary>查表创建一个控件；类型未注册时返回 false。</summary>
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

    /// <summary>已注册的类型名，供诊断 / 测试用。</summary>
    public static IReadOnlyCollection<string> RegisteredTypes => Factories.Keys;
}
