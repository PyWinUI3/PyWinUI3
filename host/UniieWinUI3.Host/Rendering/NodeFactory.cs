using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace UniieWinUI3.Host.Rendering;

internal static class NodeFactory
{
    public static void RegisterBuiltins(Action<string, ControlRegistry.Factory> register)
    {
        register("Column", (_, _, _) => new StackPanel { Orientation = Orientation.Vertical });
        register("Row", (_, _, _) => new StackPanel { Orientation = Orientation.Horizontal });
        register("Grid", (_, _, _) => new Grid());
        register("Scroll", (_, _, _) => CreateScroll());
        register("Label", (_, _, _) => new TextBlock());
        register("Button", (_, _, _) => new Button());
        register("HyperlinkButton", (_, _, _) => new HyperlinkButton());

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
        register("ListBox", (_, _, _) => new ListView());
        register("WebView2", (nodeId, _, warn) => CreateWebView2(nodeId, warn));
        register("Image", (_, _, _) => new Image());
        register("Separator", (_, _, _) => CreateSeparator());
    }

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

    private static FrameworkElement CreateWebView2(string nodeId, Action<string> warn)
    {
        if (!WebView2Runtime.IsAvailable)
        {
            warn($"节点 {nodeId}: 未找到 WebView2 Runtime，已显示降级占位");
            return CreateWebView2Fallback();
        }

        return new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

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

    private static FrameworkElement CreateSeparator() => new Border
    {
        Height = 1,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Background = new SolidColorBrush(Color.FromArgb(48, 128, 128, 128)),
    };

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
