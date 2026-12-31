using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 控件类型名 → WinUI 控件的映射。
///
/// 需要看属性才能决定类型的少数情况（例如带 <c>password</c> 的 Entry
/// 要造 PasswordBox 而不是 TextBox），所以这里接受 props。
///
/// 未知类型不抛异常：渲染成醒目的占位块并回一条 error，
/// 这样用户能立刻看出是哪一块写错了，而不是整个窗口白屏。
/// </summary>
internal static class NodeFactory
{
    /// <summary>
    /// 把所有内置基础控件注册进 <see cref="ControlRegistry"/>。
    /// 由注册表静态构造调用一次；原来这里是一个大 switch，改成注册表后
    /// 每个类型就是一个工厂委托，行为与顺序不变。
    /// </summary>
    public static void RegisterBuiltins(Action<string, ControlRegistry.Factory> register)
    {
        register("Column", (_, _, _) => new StackPanel { Orientation = Orientation.Vertical });
        register("Row", (_, _, _) => new StackPanel { Orientation = Orientation.Horizontal });
        register("Grid", (_, _, _) => new Grid());
        register("Scroll", (_, _, _) => CreateScroll());
        register("Label", (_, _, _) => new TextBlock());
        register("Button", (_, _, _) => new Button());
        register("HyperlinkButton", (_, _, _) => new HyperlinkButton());

        // ButtonBase 家族：ToggleButton 保持按下，SplitButton 左右两段，RepeatButton 按住连发
        register("ToggleButton", (_, _, _) => new ToggleButton());
        register("SplitButton", (_, _, _) => new SplitButton());
        register("RepeatButton", (_, _, _) => new RepeatButton());

        // PasswordBox 不是 TextBox 的子类，按 password 属性分叉
        register("Entry", (_, props, _) =>
            IsTrue(props?["password"]) ? new PasswordBox() : new TextBox());

        register("Checkbox", (_, _, _) => new CheckBox());
        register("Radio", (_, _, _) => new RadioButton());
        register("Switch", (_, _, _) => new ToggleSwitch());
        register("Slider", (_, _, _) => new Slider());
        // 独立滚动条：能单独布局、读写 value、订阅 change 的正式控件
        register("ScrollBar", (_, _, _) => new ScrollBar());
        register("ProgressBar", (_, _, _) => new ProgressBar());
        register("ProgressRing", (_, _, _) => new ProgressRing
        {
            IsActive = true,
            Width = 40,
            Height = 40,
        });
        register("Media", (_, _, _) => new MediaPlayerElement
        {
            AreTransportControlsEnabled = true,
            AutoPlay = false,
        });
        register("ComboBox", (_, _, _) => new ComboBox());
        // ListView 而非 ListBox：WinUI 现代列表控件，自带虚拟化与 Fluent 样式
        register("ListBox", (_, _, _) => new ListView());
        register("WebView2", (nodeId, _, warn) => CreateWebView2(nodeId, warn));
        register("Image", (_, _, _) => new Image());
        register("Separator", (_, _, _) => CreateSeparator());
    }

    /// <summary>
    /// 统一创建入口：先查注册表，未注册的类型回占位块 + 告警。
    /// 职责：注册表只管「有没有、怎么造」，这里管「没有时怎么办」。
    /// </summary>
    public static FrameworkElement Create(
        string type,
        string nodeId,
        JsonObject? props,
        Action<string> warn)
    {
        if (ControlRegistry.TryCreate(type, nodeId, props, warn, out var element))
        {
            return element;
        }

        warn($"节点 {nodeId}: 未知控件类型 \"{type}\"");
        return CreatePlaceholder(type);
    }

    private static bool IsTrue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    /// <summary>
    /// WebView2：运行时缺失时换成灰色降级占位，绝不把控件交去初始化。
    ///
    /// 探测结果在 <see cref="WebView2Runtime"/> 里缓存，多个 WebView2 节点只查一次。
    /// </summary>
    private static FrameworkElement CreateWebView2(string nodeId, Action<string> warn)
    {
        if (!WebView2Runtime.IsAvailable)
        {
            warn($"节点 {nodeId}: 未找到 WebView2 Runtime，已显示降级占位");
            return CreateWebView2Fallback();
        }

        return new WebView2
        {
            // 不给默认 Source：没指定就保持空白，由 Python 侧随后 set / navigate 决定
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

    /// <summary>
    /// 缺运行时的灰色矩形：中间是居中的「加载失败」小页面，下方是具体原因。
    ///
    /// 外层刻意用 Border 而不是 Panel：FormRenderer 的 ChildHostOf 只认
    /// Panel / ScrollViewer，这样即使协议给这个节点带了 children，也不会把
    /// 子节点插进降级页把提示冲掉，而是老老实实回一条「不是容器」的协议错误。
    /// </summary>
    private static FrameworkElement CreateWebView2Fallback()
    {
        var white = new SolidColorBrush(Colors.White);
        var softWhite = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

        var icon = new FontIcon
        {
            Glyph = "\uE783",
            FontSize = 40,
            Foreground = white,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        var title = new TextBlock
        {
            Text = "加载失败",
            FontSize = 16,
            Foreground = white,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        var detail = new TextBlock
        {
            Text = "该控件无法正常加载：Webview2 Runtime未找到。",
            FontSize = 12,
            Foreground = softWhite,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 320,
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
        };
        stack.Children.Add(icon);
        stack.Children.Add(title);
        stack.Children.Add(detail);

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 0x76, 0x76, 0x76)),
            Child = stack,
            MinWidth = 260,
            MinHeight = 160,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Tag = "webview2-fallback",
        };
    }

    /// <summary>分隔线：1 像素高的横条，随容器拉伸。</summary>
    private static FrameworkElement CreateSeparator() => new Border
    {
        Height = 1,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Background = new SolidColorBrush(Color.FromArgb(48, 128, 128, 128)),
    };

    /// <summary>
    /// 可滚动区域：ScrollViewer 里再套一层 StackPanel。
    ///
    /// ScrollViewer 的 Content 只能放一个元素，而我们的节点模型是「一个节点多个子节点」，
    /// 所以里面这层 StackPanel 是必要的：它才是 FormRenderer 眼里的子节点宿主。
    /// </summary>
    private static FrameworkElement CreateScroll() => new ScrollViewer
    {
        Content = new StackPanel { Orientation = Orientation.Vertical },
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Top,
    };

    private static FrameworkElement CreatePlaceholder(string type) => new TextBlock
    {
        Text = $"[未知控件: {type}]",
        Foreground = new SolidColorBrush(Colors.OrangeRed),
        FontStyle = Windows.UI.Text.FontStyle.Italic,
    };
}
