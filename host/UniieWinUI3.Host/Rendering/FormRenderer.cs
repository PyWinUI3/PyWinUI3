using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using WinRT.Interop;
using UniieWinUI3.Host.Interop;
using UniieWinUI3.Host.Protocol;
using Windows.Graphics;
using Windows.UI;

namespace UniieWinUI3.Host.Rendering;

internal sealed class FormRenderer
{
    private readonly Window _window;
    private readonly StyleEngine _styles;
    private readonly PropertyApplier _applier;
    private readonly EventBridge _bridge;
    private readonly Action<string> _warn;
    private readonly Action<string, string, string?> _error;
    private readonly Action<string, string, JsonObject?, bool> _emit;

    private readonly Dictionary<string, FrameworkElement> _nodes = new();
    private readonly Dictionary<string, NodeSpec> _specs = new();
    private readonly Dictionary<string, string> _parentOf = new();

    private readonly Dictionary<string, Dictionary<string, string>> _relativeRefs =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _warnedRelativeRefs = new(StringComparer.Ordinal);

    // QSS 状态与上一次落地的样式属性。用于伪状态切换和样式表热更新时清掉旧规则。
    private readonly HashSet<string> _hoveredNodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pressedNodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _styleWatchedNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> _lastStyleProps = new(StringComparer.Ordinal);

    private string? _pendingTheme;

    private string? _rootId;

    public FormRenderer(
        Window window,
        StyleEngine styles,
        Action<string, string, JsonObject?, bool> emit,
        Action<string> warn,
        Action<string, string, string?> error)
    {
        _window = window;
        _styles = styles;
        _warn = warn;
        _error = error;
        _emit = emit;
        // 没显式 theme 时跟随系统主题（读注册表，AppTheme.IsDark）。
        _isDark = AppTheme.IsDark;
        // 系统主题在运行时可切换：订阅变化，跟随系统模式（_pendingTheme 为空）时
        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _uiSettings.ColorValuesChanged += OnSystemThemeChanged;
        }
        catch (Exception ex)
        {
            _warn($"订阅系统主题变化失败: {ex.Message}");
        }
        window.Activated += (_, _) => RefreshForSystemTheme();
        _applier = new PropertyApplier(warn, emit, CreateItemChild, ResetItemChildren);
        _bridge = new EventBridge(emit, warn, TryGetNodeId, OwnerOrNull);
    }

    public int NodeCount => _nodes.Count;

    private readonly Dictionary<string, List<string>> _itemChildIds = new();

    private FrameworkElement? CreateItemChild(string parentId, int itemIndex, int childIndex, JsonObject spec)
    {
        var type = ValueParsers.AsString(spec["type"]);
        if (string.IsNullOrWhiteSpace(type))
        {
            _warn($"items[{itemIndex}].children[{childIndex}] 缺少 type");
            return null;
        }

        if (string.IsNullOrEmpty(parentId))
        {
            _warn("items.children 无法定位父节点 id，已跳过");
            return null;
        }

        var id = $"{parentId}#{itemIndex}.{childIndex}";
        var props = spec["props"] as JsonObject ?? new JsonObject();

        FrameworkElement element;
        try
        {
            element = NodeFactory.Create(type, id, props, _warn);
        }
        catch (Exception ex)
        {
            _warn($"items.children 创建 {type} 失败: {ex.Message}");
            return null;
        }

        _nodes[id] = element;

        if (!_itemChildIds.TryGetValue(parentId, out var ids))
        {
            ids = new List<string>();
            _itemChildIds[parentId] = ids;
        }

        ids.Add(id);
        return element;
    }

    private void ResetItemChildren(string parentId)
    {
        if (string.IsNullOrEmpty(parentId) || !_itemChildIds.Remove(parentId, out var ids))
        {
            return;
        }

        foreach (var id in ids)
        {
            _nodes.Remove(id);
            _specs.Remove(id);
            _parentOf.Remove(id);
        }
    }

    public bool IsEventBound(string nodeId, string eventName) =>
        _bridge.IsBound(nodeId, eventName);

    private FrameworkElement? OwnerOrNull(string nodeId) =>
        TryGetOwner(nodeId, out var owner) ? owner : null;

    public bool TryGetElement(string id, [NotNullWhen(true)] out FrameworkElement? element) =>
        _nodes.TryGetValue(id, out element);

    public bool TryGetOwner(string nodeId, out FrameworkElement owner)
    {
        if (_parentOf.TryGetValue(nodeId, out var parentId)
            && _nodes.TryGetValue(parentId, out var element))
        {
            owner = element;
            return true;
        }

        owner = null!;
        return false;
    }

    public string? TryGetNodeId(DependencyObject element)
    {
        foreach (var pair in _nodes)
        {
            if (ReferenceEquals(pair.Value, element))
            {
                return pair.Key;
            }
        }

        return null;
    }

    // 全量渲染

    public bool Render(RenderMessage message)
    {
        HostLog.Write($"[render] start nodes={message.Nodes.Count} root={message.Root}");

        Reset();
        HostLog.Write("[render] reset ok");

        _pendingTheme = message.Window.Theme;
        _rootId = message.Root;

        // 尺寸调整放到最后，和切换 Content 紧挨着，让 WinUI 在同一帧里一起处理。

        // 第一步：把所有节点创建出来。
        foreach (var spec in message.Nodes)
        {
            if (string.IsNullOrEmpty(spec.Id))
            {
                _error("bad-protocol", "节点缺少 id", null);
                continue;
            }

            if (_nodes.ContainsKey(spec.Id))
            {
                _error("bad-protocol", $"节点 id 重复: {spec.Id}", spec.Id);
                continue;
            }

            var created = NodeFactory.Create(spec.Type, spec.Id, spec.Props, _warn);
            _nodes[spec.Id] = created;
            _specs[spec.Id] = spec;
            AttachStyleWatchers(spec.Id, created);
            if (created is WebView2 webNode)
            {
                WebView2Support.Attach(webNode, spec.Id, _emit, _warn);
            }
        }

        HostLog.Write($"[render] created {_nodes.Count} nodes");

        // 第二步：应用属性。
        foreach (var spec in message.Nodes)
        {
            if (!_nodes.TryGetValue(spec.Id, out var element))
            {
                continue;
            }

            ApplyEffectivePropsSuppressed(spec.Id, element, spec.Props);
        }

        HostLog.Write("[render] props ok");

        // 第三步：组装父子关系。
        foreach (var spec in message.Nodes)
        {
            if (spec.Children is null || spec.Children.Count == 0)
            {
                continue;
            }

            if (!_nodes.TryGetValue(spec.Id, out var parentElement))
            {
                continue;
            }

            if (!CanHaveChildren(parentElement))
            {
                _error("bad-protocol", $"节点 {spec.Id}（{spec.Type}）不能包含子节点", spec.Id);
                continue;
            }

            // TabView 特殊：items 生成的普通标签页此时已经在 TabItems 里，
            // 其它容器是全新树，先清空再按 children 顺序挂。
            if (parentElement is not TabView && ChildHostOf(parentElement) is { } panel)
            {
                panel.Children.Clear();
            }

            var position = 0;
            foreach (var childId in spec.Children)
            {
                if (!_nodes.TryGetValue(childId, out var childElement))
                {
                    _error("unknown-node", $"子节点 {childId} 不存在", spec.Id);
                    continue;
                }

                // 这里提前拦下来，退化成一个可报告的协议错误
                if (_parentOf.TryGetValue(childId, out var existingParent))
                {
                    _error(
                        "bad-protocol",
                        $"子节点 {childId} 已挂在 {existingParent} 下，不能重复挂载",
                        childId);
                    continue;
                }

                if (childElement.Parent is not null)
                {
                    _error("bad-protocol", $"子节点 {childId} 已有父容器", childId);
                    continue;
                }

                if (!AttachChild(parentElement, childElement, position++))
                {
                    _error("bad-protocol", $"节点 {childId} 不能作为 {spec.Id} 的子节点", childId);
                    continue;
                }

                _parentOf[childId] = spec.Id;
            }
        }

        HostLog.Write("[render] tree ok");

        // 整棵树已就位，此时才能解析 RelativePanel 的兄弟节点引用
        ResolveRelativeRefs();

        foreach (var spec in message.Nodes)
        {
            if (!_nodes.TryGetValue(spec.Id, out var element))
            {
                continue;
            }

            if (spec.Events is { Count: > 0 })
            {
                BindEvents(spec.Id, element, spec.Events.Keys);
            }
        }

        HostLog.Write("[render] events ok");

        // 第五步：挂到窗口上
        if (!_nodes.TryGetValue(message.Root, out var root))
        {
            _error("unknown-node", $"根节点 {message.Root} 不存在", message.Root);
            ShowErrorView($"根节点 {message.Root} 不存在");
            return false;
        }

        if (_parentOf.ContainsKey(message.Root))
        {
            _error("bad-protocol", $"根节点 {message.Root} 不能有父节点", message.Root);
            ShowErrorView("根节点不能有父节点");
            return false;
        }

        // 最后一步：先调窗口尺寸，紧接着换内容。
        // 两步之间不放任何耗时操作，这样窗口放大和内容出现落在同一帧，
        // 不会出现「先变大再出现控件」的割裂感。
        ApplyWindowSpec(message.Window);

        // 整窗滚动默认开启。包在这一层是刻意的：只有窗口内容区的高度是有界的，
        // 放进 StackPanel 里的 ScrollViewer 会被测量成无限高，永远不滚。
        var content = message.Window.Scroll == false ? root : WrapForScroll(root);

        // 所有窗口共用同一个外壳（自绘标题栏 + 内容区），这里只替换内容区。
        EnsureShell();
        _contentHost!.Children.Clear();
        _contentHost.Children.Add(content);
        HostLog.Write("[render] window sized + content swapped");

        ApplyTheme(_pendingTheme);
        HostLog.Write("[render] done");
        return true;
    }

    private const int CompactTitleBarHeight = WindowChrome.TitleBarHeight;
    private const int ExtendedTitleBarHeight = 46;

    private int TitleBarHeight =>
        (_returnButton || _textInputBox || _moreButton)
            ? ExtendedTitleBarHeight
            : CompactTitleBarHeight;

    private const double TitleInputFontSize = 12;
    private const double TitleInputHeight = 32;

    private void EnsureShell()
    {
        if (_shell is not null)
        {
            return;
        }

        _contentHost = new Grid();
        var bar = BuildTitleBar();

        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(bar, 0);
        Grid.SetRow(_contentHost, 1);
        shell.Children.Add(bar);
        shell.Children.Add(_contentHost);

        // 内容容器：白底 + 圆角 + 1px 外框线。
        var inner = new Border
        {
            Background = new SolidColorBrush(ContentBackground()),

            // 两个系统都画 1px 外框线（#707070），区别只在圆角：
            // - Win11：DWM 画 8px 系统圆角，XAML 线本身走 9px 圆角
            //   （比 DWM 大 1px，直角边缘藏在圆角遮罩内）。
            // - Win10：DWM 没有系统圆角，XAML 保持直角。
            BorderBrush = new SolidColorBrush(FrameColor()),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(ContentCornerRadius()),
            Child = shell,
        };

        // 外围一圈**完全透明**的边。
        // 这里只画 Padding、不画任何底色：那一圈区域没有任何像素，
        // 露出的是 DWM 玻璃层后面的桌面——也就是真正的「透明边框」。
        // 内容区（inner）的尺寸不受影响，只是整体往里挪。
        // 这一层同时把外壳「降」成 Window.Content 的子元素：
        // Window.Content 上是无效的（那是框架托管的 island 根 visual，
        var root = new Border
        {
            Background = null,
            Padding = new Thickness(0),
            Child = inner,
        };

        _shell = shell;
        _outerFrame = root;
        _innerFrame = inner;

        // 边缘 resize 交给系统原生边框，不再铺自绘命中条；
        // 内容直接铺满窗口。
        _window.Content = root;

        // 窗口状态（最大化 / 嵌入）变了就要重算外观
        UpdateChrome();

        // NullReferenceException。
        var appWindow = _window.AppWindow;
        if (appWindow is not null)
        {
            appWindow.Changed += (_, _) => UpdateChrome();
        }

        SetMaximizeRequestable(_maximizeRequestable);
        UpdateInnerBackground();

        // 从窗口属性读实际图标，替换标题栏里的占位字形
        _ = RefreshTitleIconAsync();
    }

    private async Task RefreshTitleIconAsync()
    {
        if (_titleIcon is null)
        {
            return;
        }

        var hwnd = WindowNative.GetWindowHandle(_window);
        var source = await WindowIcon.LoadAsync(hwnd, size: 16);
        if (source is null)
        {
            return;
        }

        var icon = _titleIcon;
        icon.Source = source;
    }

    private void UpdateChrome()
    {
        if (_outerFrame is null || _innerFrame is null)
        {
            return;
        }

        var maximized = IsMaximizedNative();

        // 圆角随最大化切换：最大化时归 0（铺满屏幕，留圆角会露出屏幕边缘
        // 一条缝），还原后回到系统对应的值（Win11 9px / Win10 0）。
        var radius = ContentCornerRadius();
        _innerFrame.CornerRadius = new CornerRadius(radius);
        if (_titleBarBorder is not null)
        {
            _titleBarBorder.CornerRadius = new CornerRadius(radius, radius, 0, 0);
        }

        // 最大化按钮的图标也在这里统一管。
        // 还原**走的是 presenter.Restore()，不经过那条路径，图标就不更新了。
        if (_maximizeGlyph is not null && !_embedded)
        {
            _maximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        }
    }

    private const int GWL_STYLE = -16;
    private const long WS_MAXIMIZE = 0x01000000L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    private bool IsMaximizedNative()
    {
        var hwnd = WindowNative.GetWindowHandle(_window);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        return (GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_MAXIMIZE) != 0;
    }

    private int ContentCornerRadius() => WindowChromeLook.CornerRadius(IsMaximizedNative());

    private static Windows.UI.Color FrameColor() => WindowChromeLook.Frame;

    private bool _isDark;

    private Windows.UI.Color ContentBackground() => WindowChromeLook.Content(_isDark);

    private Windows.UI.Color OpaqueContentBackground() => WindowChromeLook.Opaque(_isDark);

    private Windows.UI.Color TitleGlyphColor() => WindowChromeLook.Glyph(_isDark);

    private Windows.UI.Color TitleHoverColor() => WindowChromeLook.Hover(_isDark);

    private Windows.UI.Color TitlePressedColor() => WindowChromeLook.Pressed(_isDark);

    private FrameworkElement BuildTitleBar()
    {
        var glyphColor = TitleGlyphColor();
        var whiteColor = Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        var hoverGray = TitleHoverColor();
        // 若用 FromArgb(0,0,0,0)，淡入时会从纯黑插值到灰，中途出现黑色杂色。
        var clearGray = Windows.UI.Color.FromArgb(0, hoverGray.R, hoverGray.G, hoverGray.B);
        var clearRed = Windows.UI.Color.FromArgb(0, 0xC4, 0x2B, 0x1C);
        var pressedGray = TitlePressedColor();
        var hoverRed = Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
        var pressedRed = Windows.UI.Color.FromArgb(255, 0xF1, 0x70, 0x7A);

        // ---- 左侧：返回按钮（可选） + 窗口图标 + 标题 + 输入框（可选） ----
        // 图标从 Win32 窗口属性里读（WM_GETICON / 类默认图标），不是写死的
        // WindowIcon.LoadAsync 是异步的，先放占位字形，拿到图标再替换。

        // 返回按钮在图标**左边**。和最大化按钮一样，点击不自己改窗口，
        // 只发事件给 Python，由回调决定是返回上一页还是关窗。
        var returnGlyph = new FontIcon
        {
            Glyph = "\uE72B",
            FontSize = 12,
            Foreground = new SolidColorBrush(glyphColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var returnBox = CreateBarButton(
            returnGlyph, clearGray, hoverGray, pressedGray,
            () => ReturnButtonPressed?.Invoke());
        // 和右侧按钮同宽：返回按钮贴到标题栏最左边时，左右视觉重量对称。
        returnBox.Width = 46;
        // 不加的话按钮直接贴着图标，看着挤在一起。
        returnBox.Margin = new Thickness(0, 0, 8, 0);
        returnBox.DoubleTapped += (_, e) => e.Handled = true;
        _returnBox = returnBox;

        var icon = new Microsoft.UI.Xaml.Controls.Image
        {
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
        };
        _titleIcon = icon;

        _titleText = new TextBlock
        {
            Text = _window.Title,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(glyphColor),
        };

        // 标题右边的输入框：放大镜字形浮在 TextBox 左侧内边距里。
        // 边框画在 Host 的 Border 上，TextBox 自己那圈边框去掉，
        var inputBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE0, 0xE0, 0xE0)),
            Background = new SolidColorBrush(OpaqueContentBackground()),
        };
        // 文字实际占的是**行高**，不是字号：pt → px 约 ×1.334，
        // 12 号字就是 16px。内容区按这个留，剩余高度平分给上下。
        // 只按字号扣的话内容区不够高，文字会被裁/贴边。
        const double ptToPx = 1.334;
        var inputVPadding = Math.Max(
            0, (TitleInputHeight - TitleInputFontSize * ptToPx) / 2.0);

        var inputBox = new TextBox
        {
            FontSize = TitleInputFontSize,
            Height = TitleInputHeight,
            MinHeight = 0,
            Margin = new Thickness(0),
            // 左边 30px 留给放大镜图标；上下按字号算，别写死。
            Padding = new Thickness(30, inputVPadding, 8, inputVPadding),
            Background = null,
            BorderThickness = new Thickness(0),

            // 文字显式左对齐、垂直居中。
            // TextBox 默认样式的对齐方式会让文字/光标落在它自己的内容区里，
            // 和外面的 Border 差一截——表现就是「在框里点，光标却跑到别处」。
            TextAlignment = TextAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,

            // 填满 inputHost：边框、TextBox、放大镜三层占据同一格，
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var inputIcon = new IconSourceElement
        {
            IconSource = CreateTitleInputIconSource(),
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0),
            IsHitTestVisible = false,
        };
        _titleInputIcon = inputIcon;

        // 宽度不写死：放在 Star 列里，随标题栏剩下的空间伸缩。
        // 高度固定 32，在 46 的加高标题栏里垂直居中。
        var inputHost = new Grid
        {
            Height = TitleInputHeight,
            MinWidth = 120,
            Margin = new Thickness(12, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        inputHost.Children.Add(inputBorder);
        inputHost.Children.Add(inputBox);
        inputHost.Children.Add(inputIcon);

        inputHost.PointerPressed += (_, e) => e.Handled = true;
        inputHost.DoubleTapped += (_, e) => e.Handled = true;

        inputBox.TextChanged += (_, _) => EmitTitleInput("textInputChanged");
        inputBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                EmitTitleInput("textInputSubmitted");
            }
        };
        _titleInputHost = inputHost;
        _titleInput = inputBox;

        // 左侧部件用 Grid 而不是 StackPanel：最后一列是 Star，
        // 输入框才能吃掉标题文字与右侧按钮之间的剩余宽度。
        var left = new Grid
        {
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Grid.SetColumn(returnBox, 0);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(_titleText, 2);
        Grid.SetColumn(inputHost, 3);
        left.Children.Add(returnBox);
        left.Children.Add(icon);
        left.Children.Add(_titleText);
        left.Children.Add(inputHost);

        // 和返回按钮一样只发事件，菜单内容完全交给 Python。
        var moreGlyph = new FontIcon
        {
            Glyph = "\uE712",
            FontSize = 12,
            Foreground = new SolidColorBrush(glyphColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Border? moreBox = null;
        moreBox = CreateBarButton(
            moreGlyph, clearGray, hoverGray, pressedGray,
            () =>
            {
                MoreButtonPressed?.Invoke();
                if (moreBox is not null)
                {
                    ShowMoreMenu(moreBox);
                }
            });
        moreBox.DoubleTapped += (_, e) => e.Handled = true;
        _moreBox = moreBox;

        // ---- 右侧按钮 ----
        // 最小化图标随折叠状态切换：子窗口折叠后显示「还原」
        var minimizeGlyph = new FontIcon
        {
            Glyph = Embedded && EmbeddedCollapsed ? "\uE923" : "\uE921",
            FontSize = 10,
            Foreground = new SolidColorBrush(glyphColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _minimizeGlyph = minimizeGlyph;
        var minimizeBox = CreateBarButton(
            minimizeGlyph, clearGray, hoverGray, pressedGray,
            () => MinimizeButtonPressed?.Invoke());
        _minimizeBox = minimizeBox;

        var maximizeGlyph = new FontIcon
        {
            Glyph = "\uE922",
            FontSize = 10,
            Foreground = new SolidColorBrush(glyphColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _maximizeGlyph = maximizeGlyph;
        var maximizeBox = CreateBarButton(
            maximizeGlyph, clearGray, hoverGray, pressedGray,
            () =>
            {
                if (_maximizeRequestable)
                {
                    MaximizeButtonPressed?.Invoke();
                }
                else if (!_embedded)
                {
                    // 未挂回调时保持禁用。
                    ToggleMaximizeNative();
                }
            });
        _maximizeBox = maximizeBox;

        // 关闭是唯一会变红的：悬停红底白叉
        var closeGlyph = new FontIcon
        {
            Glyph = "\uE8BB",
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var closeBackground = new SolidColorBrush(clearRed);
        var closeGlyphBrush = new SolidColorBrush(glyphColor);
        closeGlyph.Foreground = closeGlyphBrush;

        var closeBox = new Border
        {
            Width = 46,
            Height = TitleBarHeight,
            Background = closeBackground,
            Child = closeGlyph,
        };
        _closeBox = closeBox;
        closeBox.PointerEntered += (_, _) =>
        {
            FadeBrush(closeBackground, hoverRed);
            FadeBrush(closeGlyphBrush, whiteColor);
        };
        closeBox.PointerExited += (_, _) =>
        {
            FadeBrush(closeBackground, clearRed);
            FadeBrush(closeGlyphBrush, glyphColor);
        };
        closeBox.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            FadeBrush(closeBackground, pressedRed);
        };
        closeBox.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            FadeBrush(closeBackground, hoverRed);
            CloseButtonPressed?.Invoke();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        buttons.Children.Add(moreBox);
        buttons.Children.Add(minimizeBox);
        buttons.Children.Add(maximizeBox);
        buttons.Children.Add(closeBox);

        // 左边距不写死在这里：有返回按钮时它要贴到标题栏最左边（和右侧
        // 按钮组一样），没返回按钮时图标才保留 12px 缩进。
        // 具体由 ApplyTitleBarOptions 按 _returnButton 决定。
        var inner = new Grid();
        _titleBarInner = inner;
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(buttons, 1);
        inner.Children.Add(left);
        inner.Children.Add(buttons);

        var bar = new Border
        {
            Height = TitleBarHeight,
            // 标题栏保持不透明：文字/按钮压在上面，透出 Acrylic 会糊。
            Background = new SolidColorBrush(OpaqueContentBackground()),
            // 上两角跟内容区同一个圆角：Win11 是 9px（配合 DWM 的 8px），
            // Win10 是 0（直角 + 1px 边线）。标题栏白底不裁圆角的话，
            // 会把内容区的圆角盖成方角。
            CornerRadius = new CornerRadius(
                ContentCornerRadius(), ContentCornerRadius(), 0, 0),
            Child = inner,
        };

        // ---- 拖动 ----
        // 手动指针驱动：系统移动循环要求调用时左键已按下，从 PointerPressed 里
        bar.PointerPressed += (_, e) =>
        {
            e.Handled = true;

            // 最大化状态下拖标题栏 = 先还原再拖，由 BeginDrag 负责

            _draggingTitleBar = true;
            bar.CapturePointer(e.Pointer);

            // 记下指针在标题栏里的位置。从最大化还原时，要把标题栏上
            var point = e.GetCurrentPoint(bar).Position;
            EmbeddedWindow.BeginDrag(_window, point.X, point.Y);
        };
        bar.PointerMoved += (_, _) =>
        {
            if (_draggingTitleBar)
            {
                EmbeddedWindow.UpdateDrag(_window);
            }
        };
        bar.PointerReleased += (_, e) =>
        {
            if (!_draggingTitleBar)
            {
                return;
            }

            _draggingTitleBar = false;
            bar.ReleasePointerCapture(e.Pointer);
            EmbeddedWindow.EndDrag(_window);
        };
        bar.PointerCaptureLost += (_, _) =>
        {
            _draggingTitleBar = false;
            EmbeddedWindow.EndDrag(_window);
        };

        bar.DoubleTapped += (_, e) =>
        {
            e.Handled = true;

            if (_maximizeRequestable)
            {
                MaximizeButtonPressed?.Invoke();
            }
            else if (!_embedded)
            {
                ToggleMaximizeNative();
            }
        };

        _titleBarBorder = bar;

        ApplyTitleBarOptions();

        return bar;
    }

    private void ShowMoreMenu(FrameworkElement anchor)
    {
        if (_moreMenu is not { Count: > 0 })
        {
            return;
        }

        var flyout = new MenuFlyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        FillMoreMenu(flyout.Items, _moreMenu, new List<int>());
        flyout.ShowAt(anchor);
    }

    private void FillMoreMenu(
        IList<MenuFlyoutItemBase> target,
        JsonArray items,
        List<int> parentPath)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not JsonObject item)
            {
                var plain = new MenuFlyoutItem
                {
                    Text = ValueParsers.AsString(items[i]) ?? "",
                };
                var plainPath = new List<int>(parentPath) { i };
                plain.Click += (_, _) => EmitMoreMenuClick(plainPath, null);
                target.Add(plain);
                continue;
            }

            if (ValueParsers.AsBool(item["separator"]) == true)
            {
                target.Add(new MenuFlyoutSeparator());
                continue;
            }

            var path = new List<int>(parentPath) { i };
            var label = ValueParsers.AsString(item["label"])
                ?? ValueParsers.AsString(item["text"])
                ?? ValueParsers.AsString(item["key"])
                ?? "";
            var enabled = ValueParsers.AsBool(item["disabled"]) != true
                && ValueParsers.AsBool(item["enabled"]) != false;

            if (item["children"] is JsonArray children && children.Count > 0)
            {
                var subItem = new MenuFlyoutSubItem { Text = label, IsEnabled = enabled };
                if (ValueParsers.AsString(item["icon"]) is { Length: > 0 } subIcon)
                {
                    subItem.Icon = IconResolver.ResolveElement(subIcon, _warn);
                }
                FillMoreMenu(subItem.Items, children, path);
                target.Add(subItem);
                continue;
            }

            var menuItem = new MenuFlyoutItem { Text = label, IsEnabled = enabled };
            if (ValueParsers.AsString(item["icon"]) is { Length: > 0 } icon)
            {
                menuItem.Icon = IconResolver.ResolveElement(icon, _warn);
            }
            menuItem.Click += (_, _) => EmitMoreMenuClick(path, item);
            target.Add(menuItem);
        }
    }

    private void EmitMoreMenuClick(List<int> path, JsonObject? item)
    {
        var pathArray = new JsonArray();
        foreach (var index in path)
        {
            pathArray.Add(index);
        }

        var data = new JsonObject
        {
            ["path"] = pathArray,
            ["index"] = path.Count == 0 ? -1 : path[^1],
            ["label"] = item is null
                ? ""
                : ValueParsers.AsString(item["label"])
                    ?? ValueParsers.AsString(item["text"])
                    ?? "",
            ["key"] = item is null ? "" : ValueParsers.AsString(item["key"]) ?? "",
            ["value"] = item is null ? "" : ValueParsers.AsString(item["value"]) ?? "",
        };
        _emit(_rootId!, "moreMenuClick", data, false);
    }

    private IconSource? CreateTitleInputIconSource()
    {
        var icon = string.IsNullOrWhiteSpace(_textInputIcon) ? "\uE721" : _textInputIcon;
        var source = IconResolver.ResolveSource(icon, _warn);
        if (source is FontIconSource glyph)
        {
            glyph.FontSize = 12;
            glyph.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8A, 0x8A, 0x8A));
        }
        return source;
    }

    private void ApplyTitleBarOptions()
    {
        var returnVisibility = _returnButton ? Visibility.Visible : Visibility.Collapsed;
        if (_returnBox is not null && _returnBox.Visibility != returnVisibility)
        {
            _returnBox.Visibility = returnVisibility;
        }

        // 返回按钮要贴到标题栏最左边——和右侧按钮组一样从边缘起算。
        if (_titleBarInner is not null)
        {
            _titleBarInner.Padding = new Thickness(_returnButton ? 0 : 12, 0, 0, 0);
        }

        var inputVisibility = _textInputBox ? Visibility.Visible : Visibility.Collapsed;
        if (_titleInputHost is not null && _titleInputHost.Visibility != inputVisibility)
        {
            _titleInputHost.Visibility = inputVisibility;
        }

        var moreVisibility = _moreButton ? Visibility.Visible : Visibility.Collapsed;
        if (_moreBox is not null && _moreBox.Visibility != moreVisibility)
        {
            _moreBox.Visibility = moreVisibility;
        }

        // 输入框图标可自定义（字形 / 图片）；空串回到默认放大镜。
        if (_titleInputIcon is not null && _appliedInputIcon != _textInputIcon)
        {
            _appliedInputIcon = _textInputIcon;
            _titleInputIcon.IconSource = CreateTitleInputIconSource();
        }

        // 只留内容区。shell 第一行是 Auto，Collapsed 后自然塌成 0 高。
        var barVisibility = _hideTitleBar ? Visibility.Collapsed : Visibility.Visible;
        if (_titleBarBorder is not null && _titleBarBorder.Visibility != barVisibility)
        {
            _titleBarBorder.Visibility = barVisibility;
        }

        // 任一扩展部件打开，标题栏从 32 加高到 46：
        // 返回按钮和输入框都比 32 高，挤在默认高度里会顶到上下边缘。
        var height = TitleBarHeight;
        if (_titleBarBorder is not null)
        {
            _titleBarBorder.Height = height;
        }

        foreach (var box in new[]
                 { _returnBox, _moreBox, _minimizeBox, _maximizeBox, _closeBox })
        {
            if (box is not null)
            {
                box.Height = height;
            }
        }

        // 子窗口的拖动禁区按父窗口标题栏高度算，得跟着一起更新，
        var hwnd = WindowNative.GetWindowHandle(_window);
        if (hwnd != IntPtr.Zero)
        {
            EmbeddedWindow.SetTitleBarHeight(hwnd, height);
        }
    }

    private void EmitTitleInput(string name)
    {
        if (_rootId is null)
        {
            return;
        }

        var data = new JsonObject { ["text"] = _titleInput?.Text ?? "" };
        _emit(_rootId, name, data, false);
    }

    private Border CreateBarButton(
        FontIcon glyph,
        Windows.UI.Color clear,
        Windows.UI.Color hover,
        Windows.UI.Color pressed,
        Action onClick)
    {
        var background = new SolidColorBrush(clear);
        var box = new Border
        {
            Width = 46,
            Height = TitleBarHeight,
            Background = background,
            Child = glyph,
        };

        box.PointerEntered += (_, _) => FadeBrush(background, hover);
        box.PointerExited += (_, _) => FadeBrush(background, clear);
        box.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            FadeBrush(background, pressed);
        };
        box.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            FadeBrush(background, clear);
            onClick();
        };

        return box;
    }

    public void SetMaximizeRequestable(bool requestable)
    {
        _maximizeRequestable = requestable;

        if (_maximizeBox is null)
        {
            return;
        }

        var usable = requestable || !_embedded;
        _maximizeBox.Opacity = usable ? 1.0 : 0.3;
        _maximizeBox.IsHitTestVisible = usable;
    }

    private void ToggleMaximizeNative()
    {
        if (_embedded || _window.AppWindow?.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        if (presenter.State == OverlappedPresenterState.Maximized)
        {
            presenter.Restore();
        }
        else
        {
            presenter.Maximize();
        }
        // 图标在 appWindow.Changed 回调里的 UpdateChrome 统一更新。
    }

    public void SetMaximizedVisual(bool maximized)
    {
        if (_maximizeGlyph is not null)
        {
            _maximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        }
    }

    public void SetTitleVisual(string title)
    {
        if (_titleText is not null)
        {
            _titleText.Text = title;
        }
    }

    private static readonly Dictionary<SolidColorBrush, Storyboard> BrushAnimations = new();

    private static void FadeBrush(SolidColorBrush brush, Windows.UI.Color to, int milliseconds = 200)
    {
        if (!BrushAnimations.TryGetValue(brush, out var storyboard))
        {
            var created = new ColorAnimation { EnableDependentAnimation = true };
            Storyboard.SetTarget(created, brush);
            Storyboard.SetTargetProperty(created, "Color");

            storyboard = new Storyboard();
            storyboard.Children.Add(created);
            BrushAnimations[brush] = storyboard;
        }

        var animation = (ColorAnimation)storyboard.Children[0];

        // 同一帧内停掉再重设，回弹不可见
        storyboard.Stop();
        animation.From = brush.Color;
        animation.To = to;
        animation.Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds));
        storyboard.Begin();
    }

    private Storyboard? _closeFadeStoryboard;

    private const int CloseFadeMilliseconds = 100;

    private const double CloseFadeScale = 0.9;

    public void FadeOut(Action onDone)
    {
        var root = _outerFrame;
        if (root is null)
        {
            onDone();
            return;
        }

        root.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var scale = root.RenderTransform as ScaleTransform;
        if (scale is null)
        {
            scale = new ScaleTransform();
            root.RenderTransform = scale;
        }

        var duration = new Duration(TimeSpan.FromMilliseconds(CloseFadeMilliseconds));
        var opacity = new DoubleAnimation
        {
            From = root.Opacity,
            To = 0,
            Duration = duration,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(opacity, root);
        Storyboard.SetTargetProperty(opacity, nameof(root.Opacity));

        var scaleX = new DoubleAnimation
        {
            From = scale.ScaleX,
            To = CloseFadeScale,
            Duration = duration,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(scaleX, scale);
        Storyboard.SetTargetProperty(scaleX, nameof(scale.ScaleX));

        var scaleY = new DoubleAnimation
        {
            From = scale.ScaleY,
            To = CloseFadeScale,
            Duration = duration,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(scaleY, scale);
        Storyboard.SetTargetProperty(scaleY, nameof(scale.ScaleY));

        _closeFadeStoryboard?.Stop();
        var storyboard = new Storyboard { Children = { opacity, scaleX, scaleY } };
        _closeFadeStoryboard = storyboard;
        storyboard.Completed += (_, _) => onDone();
        storyboard.Begin();
    }

    private void Reset()
    {
        _nodes.Clear();
        _specs.Clear();
        _parentOf.Clear();
        _hoveredNodes.Clear();
        _pressedNodes.Clear();
        _styleWatchedNodes.Clear();
        _lastStyleProps.Clear();
        _relativeRefs.Clear();
        _warnedRelativeRefs.Clear();

        // 提前清空的话，建树那几百毫秒里窗口会是一片空白，比割裂感更难受。
    }

    private void ShowErrorView(string detail)
    {
        try
        {
            var icon = new FontIcon
            {
                Glyph = "\uE783",
                FontSize = 44,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28)),
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var title = new TextBlock
            {
                Text = "加载失败",
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 12,
            };
            stack.Children.Add(icon);
            stack.Children.Add(title);

            if (!string.IsNullOrWhiteSpace(detail))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = 12,
                    Opacity = 0.6,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 220,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            _window.Content = stack;

            _window.Title = "加载失败";

            HostLog.Write("[render] error view shown: " + detail);
        }
        catch (Exception ex)
        {
            HostLog.Write("show error view failed: " + ex.Message);
        }
    }

    // 增量补丁

    public void Apply(PatchMessage message)
    {
        foreach (var op in message.Ops)
        {
            try
            {
                switch (op.Kind)
                {
                    case PatchOpKind.Set:
                        ApplySet(op);
                        break;
                    case PatchOpKind.Insert:
                        ApplyInsert(op);
                        break;
                    case PatchOpKind.Remove:
                        ApplyRemove(op);
                        break;
                    case PatchOpKind.Move:
                        ApplyMove(op);
                        break;
                    case PatchOpKind.Window:
                        ApplyWindowProps(op.Props);
                        break;
                }
            }
            catch (Exception ex)
            {
                _error("internal", $"patch 操作 {op.Kind} 失败: {ex.Message}", op.Id);
            }
        }

        ResolveRelativeRefs();
    }

    private void ApplySet(PatchOp op)
    {
        if (op.Id is null || !_nodes.TryGetValue(op.Id, out var element))
        {
            _error("unknown-node", $"set 的目标节点不存在: {op.Id}", op.Id);
            return;
        }

        if (_specs.TryGetValue(op.Id, out var spec))
        {
            MergeInto(spec.Props, op.Props);
            ApplyEffectivePropsSuppressed(op.Id, element, spec.Props);

            if (op.Events is not null)
            {
                spec.Events = op.Events;
                BindEvents(op.Id, element, op.Events.Keys);
            }
            return;
        }

        ApplyEffectivePropsSuppressed(op.Id, element, op.Props);
    }

    private void ApplyInsert(PatchOp op)
    {
        if (op.Node is null || op.Parent is null)
        {
            _error("bad-op", "insert 缺少 node 或 parent", null);
            return;
        }

        var spec = op.Node;
        if (_nodes.ContainsKey(spec.Id))
        {
            _error("bad-protocol", $"insert 的节点 id 已存在: {spec.Id}", spec.Id);
            return;
        }

        if (!_nodes.TryGetValue(op.Parent, out var parentElement))
        {
            _error("unknown-node", $"insert 的父节点不存在: {op.Parent}", op.Parent);
            return;
        }

        if (!CanHaveChildren(parentElement))
        {
            _error("bad-protocol", $"节点 {op.Parent} 不是容器，无法插入子节点", op.Parent);
            return;
        }

        var element = NodeFactory.Create(spec.Type, spec.Id, spec.Props, _warn);
        _nodes[spec.Id] = element;
        _specs[spec.Id] = spec;
        AttachStyleWatchers(spec.Id, element);
        if (element is WebView2 insertedWeb)
        {
            WebView2Support.Attach(insertedWeb, spec.Id, _emit, _warn);
        }

        ApplyEffectivePropsSuppressed(spec.Id, element, spec.Props);

        if (!AttachChild(parentElement, element, op.Index))
        {
            _nodes.Remove(spec.Id);
            _specs.Remove(spec.Id);
            _error("bad-protocol", $"节点 {spec.Id} 不能作为 {op.Parent} 的子节点", spec.Id);
            return;
        }
        _parentOf[spec.Id] = op.Parent;

        if (spec.Events is { Count: > 0 })
        {
            _bridge.Bind(element, spec.Id, spec.Events.Keys);
        }
    }

    public bool InstantiateTemplate(
        Protocol.TemplateInstanceMessage message, out string? error)
    {
        error = null;

        List<NodeSpec> specs;
        try
        {
            specs = TemplateRegistry.Expand(message.Name, message.IdMap, message.PropsOverride);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        if (!_nodes.TryGetValue(message.Parent, out var parentElement))
        {
            error = $"父节点 {message.Parent} 不存在";
            return false;
        }
        if (!CanHaveChildren(parentElement))
        {
            error = $"节点 {message.Parent} 不是容器，无法插入模板实例";
            return false;
        }
        if (specs.Count == 0)
        {
            error = $"模板 \"{message.Name}\" 没有节点";
            return false;
        }

        var childIds = new HashSet<string>(
            specs.Where(s => s.Children is not null).SelectMany(s => s.Children!),
            StringComparer.Ordinal);
        var roots = specs.Where(s => !childIds.Contains(s.Id)).ToList();
        if (roots.Count != 1)
        {
            error = $"模板 \"{message.Name}\" 的根节点不唯一（{roots.Count} 个）";
            return false;
        }
        var rootId = roots[0].Id;

        foreach (var spec in specs)
        {
            if (_nodes.ContainsKey(spec.Id))
            {
                error = $"模板实例节点 id 已存在: {spec.Id}";
                return false;
            }
        }

        // 第一步：建所有节点
        foreach (var spec in specs)
        {
            var created = NodeFactory.Create(spec.Type, spec.Id, spec.Props, _warn);
            _nodes[spec.Id] = created;
            _specs[spec.Id] = spec;
            AttachStyleWatchers(spec.Id, created);
            if (created is WebView2 webNode)
            {
                WebView2Support.Attach(webNode, spec.Id, _emit, _warn);
            }
        }

        // 第二步：应用属性
        foreach (var spec in specs)
        {
            ApplyEffectivePropsSuppressed(spec.Id, _nodes[spec.Id], spec.Props);
        }

        // 第三步：组装父子（模板内部）
        foreach (var spec in specs)
        {
            if (spec.Children is null || spec.Children.Count == 0)
            {
                continue;
            }
            if (!_nodes.TryGetValue(spec.Id, out var parent))
            {
                continue;
            }
            if (!CanHaveChildren(parent))
            {
                _warn($"模板节点 {spec.Id}（{spec.Type}）不能包含子节点");
                continue;
            }
            if (parent is not TabView && ChildHostOf(parent) is { } panel)
            {
                panel.Children.Clear();
            }

            var position = 0;
            foreach (var childId in spec.Children)
            {
                if (!_nodes.TryGetValue(childId, out var child))
                {
                    _warn($"模板节点 {spec.Id} 的子节点 {childId} 不存在");
                    continue;
                }
                if (!AttachChild(parent, child, position++))
                {
                    _warn($"模板节点 {childId} 不能作为 {spec.Id} 的子节点");
                    continue;
                }
                _parentOf[childId] = spec.Id;
            }
        }

        // 第四步：把根挂到调用方指定的父容器
        if (!AttachChild(parentElement, _nodes[rootId], message.Index))
        {
            // 回滚：挂父失败则整棵树不保留
            foreach (var spec in specs)
            {
                _nodes.Remove(spec.Id);
                _specs.Remove(spec.Id);
            }
            error = $"模板根节点 {rootId} 不能作为 {message.Parent} 的子节点";
            return false;
        }
        _parentOf[rootId] = message.Parent;

        foreach (var spec in specs)
        {
            if (spec.Events is { Count: > 0 })
            {
                BindEvents(spec.Id, _nodes[spec.Id], spec.Events.Keys);
            }
        }

        ResolveRelativeRefs();
        return true;
    }

    private void ApplyRemove(PatchOp op)
    {
        if (op.Id is null || !_nodes.TryGetValue(op.Id, out var element))
        {
            _error("unknown-node", $"remove 的目标节点不存在: {op.Id}", op.Id);
            return;
        }

        var doomed = CollectSubtree(op.Id);

        TabView? ownerTabs = null;
        if (_parentOf.TryGetValue(op.Id, out var parentId)
            && _nodes.TryGetValue(parentId, out var owner))
        {
            ownerTabs = owner as TabView;
        }

        if (ownerTabs is not null && element is TabViewItem tab)
        {
            // 标签页 / 固定选项卡不在 Panel.Children 里，得从 TabItems 摘
            ownerTabs.TabItems.Remove(tab);
            ExtendedControls.UnregisterPinned(ownerTabs, tab);
        }
        else if (element.Parent is Panel parent)
        {
            parent.Children.Remove(element);
        }
        else if (ReferenceEquals(_window.Content, element))
        {
            _window.Content = null;
        }

        foreach (var id in doomed)
        {
            _nodes.Remove(id);
            _specs.Remove(id);
            _parentOf.Remove(id);
            _relativeRefs.Remove(id);
        }

        foreach (var refs in _relativeRefs.Values)
        {
            foreach (var key in refs.Where(kv => doomed.Contains(kv.Value))
                         .Select(kv => kv.Key).ToList())
            {
                refs.Remove(key);
            }
        }
    }

    private void ApplyMove(PatchOp op)
    {
        if (op.Id is null || op.Parent is null)
        {
            _error("bad-op", "move 缺少 id 或 parent", null);
            return;
        }

        if (!_nodes.TryGetValue(op.Id, out var element))
        {
            _error("unknown-node", $"move 的目标节点不存在: {op.Id}", op.Id);
            return;
        }

        if (!_nodes.TryGetValue(op.Parent, out var newParentElement))
        {
            _error("unknown-node", $"move 的新父节点不存在: {op.Parent}", op.Parent);
            return;
        }

        if (!CanHaveChildren(newParentElement))
        {
            _error("bad-protocol", $"节点 {op.Parent} 不是容器", op.Parent);
            return;
        }

        TabView? oldTabs = null;
        if (_parentOf.TryGetValue(op.Id, out var oldParentId)
            && _nodes.TryGetValue(oldParentId, out var oldOwner))
        {
            oldTabs = oldOwner as TabView;
        }

        if (oldTabs is not null && element is TabViewItem oldTab)
        {
            oldTabs.TabItems.Remove(oldTab);
            ExtendedControls.UnregisterPinned(oldTabs, oldTab);
        }
        else if (element.Parent is Panel oldPanel)
        {
            oldPanel.Children.Remove(element);
        }

        if (!AttachChild(newParentElement, element, op.Index))
        {
            _error("bad-protocol", $"节点 {op.Id} 不能移到 {op.Parent} 下", op.Id);
            return;
        }
        _parentOf[op.Id] = op.Parent;
    }

    private static Panel? ChildHostOf(FrameworkElement element)
    {
        // WebView2 缺运行时的降级占位也是 Border，但它的 Child 是提示文字，
        if (element.Tag is "webview2-fallback")
        {
            return null;
        }

        return element switch
        {
            Panel panel => panel,
            ScrollViewer { Content: Panel inner } => inner,
            // 扩展容器在创建时都预置了一个内层 StackPanel，
            // 于是这里依旧只返回 Panel，建树/插入/移动三条路径完全不用改。
            Border { Child: Panel borderInner } => borderInner,
            Viewbox { Child: Panel viewInner } => viewInner,
            Expander { Content: Panel expanderInner } => expanderInner,
            NavigationView { Content: Panel navInner } => navInner,
            RefreshContainer { Content: Panel refreshInner } => refreshInner,
            TwoPaneView { Pane1: Panel pane1 } => pane1,
            // TabPage：TabViewItem.Content 里预置的 StackPanel，
            // 于是标签页也能像 Column 一样直接放子控件。
            TabViewItem { Content: Panel tabInner } => tabInner,
            _ => null,
        };
    }

    private static bool CanHaveChildren(FrameworkElement element) =>
        element is TabView || ChildHostOf(element) is not null;

    private static bool AttachChild(FrameworkElement parent, FrameworkElement child, int index)
    {
        if (parent is TabView tabs)
        {
            if (child is TabViewItem tab)
            {
                if (ExtendedControls.IsPinnedTab(tab))
                {
                    var insertAt = 0;
                    while (insertAt < tabs.TabItems.Count
                           && ExtendedControls.IsPinnedTab(tabs.TabItems[insertAt]))
                    {
                        insertAt++;
                    }

                    tabs.TabItems.Insert(insertAt, tab);
                    ExtendedControls.RegisterPinned(tabs, tab);
                }
                else
                {
                    tabs.TabItems.Add(tab);
                }

                return true;
            }

            return false;
        }

        if (ChildHostOf(parent) is not { } panel)
        {
            return false;
        }

        panel.Children.Insert(Math.Clamp(index, 0, panel.Children.Count), child);
        return true;
    }

    private List<string> CollectSubtree(string rootId)
    {
        var childrenOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var pair in _parentOf)
        {
            if (!childrenOf.TryGetValue(pair.Value, out var list))
            {
                list = new List<string>();
                childrenOf[pair.Value] = list;
            }
            list.Add(pair.Key);
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { rootId };
        var queue = new Queue<string>();
        queue.Enqueue(rootId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            result.Add(current);
            if (!childrenOf.TryGetValue(current, out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                if (seen.Add(child))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return result;
    }

    public void ApplyMicroProps(string nodeId, JsonObject props)
    {
        if (!_nodes.TryGetValue(nodeId, out var element))
        {
            throw new InvalidOperationException($"micro set 的节点不存在: {nodeId}");
        }

        ApplyPropsSuppressed(nodeId, element, props);
    }

    public void RefreshStyles()
    {
        foreach (var id in _nodes.Keys.ToList())
        {
            RefreshNodeStyle(id);
        }
    }

    private void RefreshNodeStyle(string nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var element)
            || !_specs.TryGetValue(nodeId, out var spec))
        {
            return;
        }

        // hover / focus 变化只该重算样式。
        // Attach 拉回，指针/focus 再触发一轮，侧栏就抽搐。
        var styleProps = ComputeStyleProps(nodeId);
        var previous = _lastStyleProps.TryGetValue(nodeId, out var old) ? old : null;

        _bridge.BeginSuppress(element);
        try
        {
            if (previous is not null)
            {
                _applier.ResetStyleProps(element, previous, styleProps, spec.Props);
            }
            _applier.Apply(nodeId, element, styleProps);
        }
        finally
        {
            _bridge.EndSuppress(element);
        }

        _lastStyleProps[nodeId] = styleProps;
    }

    private void ApplyEffectivePropsSuppressed(
        string nodeId,
        FrameworkElement element,
        JsonObject? explicitProps)
    {
        var styleProps = ComputeStyleProps(nodeId);
        var previous = _lastStyleProps.TryGetValue(nodeId, out var old) ? old : null;

        _bridge.BeginSuppress(element);
        try
        {
            if (previous is not null)
            {
                _applier.ResetStyleProps(
                    element,
                    previous,
                    styleProps,
                    explicitProps);
            }

            var effective = new JsonObject();
            foreach (var pair in styleProps)
            {
                effective[pair.Key] = pair.Value?.DeepClone();
            }
            if (explicitProps is not null)
            {
                foreach (var pair in explicitProps)
                {
                    effective[pair.Key] = pair.Value?.DeepClone();
                }
            }

            _applier.Apply(nodeId, element, effective);

            // RelativePanel 的 16 个附加属性：布尔型立即落地；引用型登记到
            // _relativeRefs，等整棵树组装完后统一解析（目标可能还没创建）。
            foreach (var pair in effective)
            {
                if (!RelativePanelSupport.IsKey(pair.Key))
                {
                    continue;
                }

                if (RelativePanelSupport.IsRefKey(pair.Key))
                {
                    var targetId = ValueParsers.AsString(pair.Value);
                    if (string.IsNullOrEmpty(targetId))
                    {
                        RelativePanelSupport.ResetOne(element, pair.Key);
                        if (_relativeRefs.TryGetValue(nodeId, out var oldRefs))
                        {
                            oldRefs.Remove(pair.Key);
                        }
                    }
                    else
                    {
                        if (!_relativeRefs.TryGetValue(nodeId, out var refs))
                        {
                            refs = new Dictionary<string, string>(StringComparer.Ordinal);
                            _relativeRefs[nodeId] = refs;
                        }
                        refs[pair.Key] = targetId;
                    }
                }
                else
                {
                    RelativePanelSupport.ApplyBool(element, pair.Key, pair.Value, _warn);
                }
            }
        }
        finally
        {
            _bridge.EndSuppress(element);
        }

        _lastStyleProps[nodeId] = styleProps;
    }

    private void ResolveRelativeRefs()
    {
        if (_relativeRefs.Count == 0)
        {
            return;
        }

        foreach (var (nodeId, refs) in _relativeRefs.ToList())
        {
            if (!_nodes.TryGetValue(nodeId, out var element))
            {
                continue;
            }

            foreach (var (key, targetId) in refs.ToList())
            {
                if (!_nodes.TryGetValue(targetId, out var target))
                {
                    var warnKey = $"{nodeId}|{key}|{targetId}";
                    if (_warnedRelativeRefs.Add(warnKey))
                    {
                        _warn($"RelativePanel 属性 \"{key}\" 引用的节点 {targetId} 不存在");
                    }
                    continue;
                }

                if (!_parentOf.TryGetValue(nodeId, out var parentId)
                    || !_parentOf.TryGetValue(targetId, out var targetParentId)
                    || parentId != targetParentId
                    || !_nodes.TryGetValue(parentId, out var parentElement)
                    || parentElement is not RelativePanel)
                {
                    var warnKey = $"{nodeId}|{key}|{targetId}";
                    if (_warnedRelativeRefs.Add(warnKey))
                    {
                        _warn($"RelativePanel 属性 \"{key}\" 的目标必须和当前节点同属一个 RelativePanel");
                    }
                    continue;
                }

                RelativePanelSupport.ApplyRef(element, key, target);
                _warnedRelativeRefs.Remove($"{nodeId}|{key}|{targetId}");
                refs.Remove(key);
                _warnedRelativeRefs.Remove($"{nodeId}|{key}|{targetId}");
            }

            if (refs.Count == 0)
            {
                _relativeRefs.Remove(nodeId);
            }
        }
    }

    private JsonObject ComputeStyleProps(string nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var element)
            || !_specs.TryGetValue(nodeId, out var spec))
        {
            return new JsonObject();
        }

        var ancestors = BuildAncestorNodes(nodeId);
        return _styles.Compute(BuildStyleNode(nodeId, spec, element), ancestors);
    }

    private StyleNodeInfo BuildStyleNode(string nodeId, NodeSpec spec, FrameworkElement element)
    {
        var states = BuildStyleStates(nodeId, element);
        return new StyleNodeInfo(
            nodeId,
            spec.Type,
            element.GetType().Name,
            spec.Props,
            states);
    }

    private List<StyleNodeInfo> BuildAncestorNodes(string nodeId)
    {
        var chain = new List<StyleNodeInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = FindProtocolParent(nodeId);
        while (current is not null && seen.Add(current)
               && _nodes.TryGetValue(current, out var element)
               && _specs.TryGetValue(current, out var spec))
        {
            chain.Add(BuildStyleNode(current, spec, element));
            current = FindProtocolParent(current);
        }
        chain.Reverse();
        return chain;
    }

    private string? FindProtocolParent(string nodeId)
    {
        if (_parentOf.TryGetValue(nodeId, out var parent))
        {
            return parent;
        }
        foreach (var spec in _specs.Values)
        {
            if (spec.Children is not null && spec.Children.Contains(nodeId))
            {
                return spec.Id;
            }
        }
        return null;
    }

    private HashSet<string> BuildStyleStates(string nodeId, FrameworkElement element)
    {
        var states = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        states.Add(GetBoolProperty(element, "IsEnabled") != false ? "enabled" : "disabled");

        if (HasFocus(element))
        {
            states.Add("focus");
            states.Add("focused");
        }
        if (_hoveredNodes.Contains(nodeId))
        {
            states.Add("hover");
        }
        if (_pressedNodes.Contains(nodeId))
        {
            states.Add("pressed");
        }

        if (element is ToggleButton toggle)
        {
            states.Add(toggle.IsChecked switch
            {
                true => "checked",
                false => "unchecked",
                _ => "indeterminate",
            });
        }

        if (GetBoolProperty(element, "IsSelected") is true)
        {
            states.Add("selected");
        }
        if (GetBoolProperty(element, "IsReadOnly") is true)
        {
            states.Add("read-only");
        }

        var parent = FindProtocolParent(nodeId);
        if (parent is not null
            && _specs.TryGetValue(parent, out var parentSpec)
            && parentSpec.Children is { Count: > 0 } siblings)
        {
            var index = siblings.IndexOf(nodeId);
            if (index >= 0)
            {
                var nth = index + 1;
                var count = siblings.Count;
                if (nth == 1) states.Add("first-child");
                if (nth == count) states.Add("last-child");
                if (count == 1) states.Add("only-child");
                states.Add(nth % 2 == 0 ? "nth-child-even" : "nth-child-odd");
                states.Add("nth-child-index:" + nth.ToString(CultureInfo.InvariantCulture));
                states.Add("nth-last-child-index:" + (count - nth + 1).ToString(CultureInfo.InvariantCulture));
            }
        }

        return states;
    }

    private static bool HasFocus(FrameworkElement element)
    {
        try
        {
            var property = element.GetType().GetProperty("FocusState");
            var value = property?.GetValue(element)?.ToString();
            return !string.IsNullOrEmpty(value) && value != "Unfocused";
        }
        catch
        {
            return false;
        }
    }

    private static bool? GetBoolProperty(object target, string name)
    {
        try
        {
            var property = target.GetType().GetProperty(name);
            if (property?.GetValue(target) is bool value)
            {
                return value;
            }
        }
        catch
        {
        }
        return null;
    }

    private static void MergeInto(JsonObject target, JsonObject? patch)
    {
        if (patch is null)
        {
            return;
        }
        foreach (var pair in patch)
        {
            target[pair.Key] = pair.Value?.DeepClone();
        }
    }

    private void AttachStyleWatchers(string nodeId, FrameworkElement element)
    {
        if (!_styleWatchedNodes.Add(nodeId))
        {
            return;
        }

        element.PointerEntered += (_, _) => SetHover(nodeId, true);
        element.PointerExited += (_, _) => SetHover(nodeId, false);
        element.PointerCanceled += (_, _) =>
        {
            SetHover(nodeId, false);
            SetPressed(nodeId, false);
        };
        element.PointerPressed += (_, _) => SetPressed(nodeId, true);
        element.PointerReleased += (_, _) => SetPressed(nodeId, false);
        element.GotFocus += (_, _) => RefreshNodeStyle(nodeId);
        element.LostFocus += (_, _) => RefreshNodeStyle(nodeId);
        if (element is Control watchedControl)
        {
            watchedControl.IsEnabledChanged += (_, _) => RefreshNodeStyle(nodeId);
        }

        if (element is ToggleButton toggle)
        {
            toggle.Checked += (_, _) => RefreshNodeStyle(nodeId);
            toggle.Unchecked += (_, _) => RefreshNodeStyle(nodeId);
            toggle.Indeterminate += (_, _) => RefreshNodeStyle(nodeId);
        }
    }

    private void SetHover(string nodeId, bool value)
    {
        if (value)
        {
            _hoveredNodes.Add(nodeId);
        }
        else
        {
            _hoveredNodes.Remove(nodeId);
        }
        RefreshNodeStyle(nodeId);
    }

    private void SetPressed(string nodeId, bool value)
    {
        if (value)
        {
            _pressedNodes.Add(nodeId);
        }
        else
        {
            _pressedNodes.Remove(nodeId);
        }
        RefreshNodeStyle(nodeId);
    }

    private void ApplyPropsSuppressed(string nodeId, FrameworkElement element, JsonObject? props)
    {
        _bridge.BeginSuppress(element);
        try
        {
            _applier.Apply(nodeId, element, props);
        }
        finally
        {
            _bridge.EndSuppress(element);
        }
    }

    private void BindEvents(string nodeId, FrameworkElement element, IEnumerable<string> names)
    {
        List<string>? windowEvents = null;
        List<string>? elementEvents = null;

        foreach (var name in names)
        {
            if (nodeId == _rootId && name is
                "closing" or "sizeChanged" or "windowActivated" or "windowStateChanged")
            {
                (windowEvents ??= new List<string>()).Add(name);
            }
            else
            {
                (elementEvents ??= new List<string>()).Add(name);
            }
        }

        if (windowEvents is not null)
        {
            foreach (var name in windowEvents)
            {
                _bridge.BindWindow(_window, nodeId, name);
            }
        }

        if (elementEvents is not null)
        {
            _bridge.Bind(element, nodeId, elementEvents);
        }
    }

    // 窗口

    public bool Embedded
    {
        get => _embedded;
        set
        {
            _embedded = value;
            UpdateChrome();
            UpdateInnerBackground();
        }
    }

    private void UpdateInnerBackground()
    {
        if (_innerFrame is null)
        {
            return;
        }

        _innerFrame.Background = new SolidColorBrush(ContentBackground());
    }

    public Action? CloseButtonPressed { get; set; }

    public Action? MinimizeButtonPressed { get; set; }

    public Action? MaximizeButtonPressed { get; set; }

    public Action? ReturnButtonPressed { get; set; }

    public Action? MoreButtonPressed { get; set; }

    public bool EmbeddedCollapsed { get; set; }

    private FontIcon? _minimizeGlyph;

    private FontIcon? _maximizeGlyph;

    private TextBlock? _titleText;

    private Windows.UI.ViewManagement.UISettings? _uiSettings;

    private Grid? _shell;

    private Grid? _contentHost;

    private Border? _outerFrame;

    private Border? _innerFrame;

    private Border? _titleBarBorder;

    private bool _hideTitleBar;

    private Microsoft.UI.Xaml.Controls.Image? _titleIcon;

    private Border? _maximizeBox;

    private Border? _minimizeBox;

    private Border? _closeBox;

    private Border? _returnBox;

    private Border? _moreBox;

    private Grid? _titleBarInner;

    private Grid? _titleInputHost;

    private TextBox? _titleInput;

    private IconSourceElement? _titleInputIcon;

    private bool _returnButton;

    private bool _textInputBox;

    private bool _moreButton;

    private JsonArray? _moreMenu;

    private string _textInputIcon = "\uE721";

    private string _appliedInputIcon = "\uE721";

    private bool _maximizeRequestable;

    private bool _embedded;

    private bool _draggingTitleBar;

    public void SetCollapsedVisual(bool collapsed)
    {
        EmbeddedCollapsed = collapsed;
        if (_minimizeGlyph is not null)
        {
            _minimizeGlyph.Glyph = collapsed ? "\uE923" : "\uE921";
        }
    }

    private void ApplyWindowProps(JsonObject? props)
    {
        if (props is null)
        {
            return;
        }

        var spec = new WindowSpec
        {
            Title = ValueParsers.AsString(props["title"]),
            Width = ValueParsers.AsDouble(props["width"]),
            Height = ValueParsers.AsDouble(props["height"]),
            MinWidth = ValueParsers.AsDouble(props["minWidth"]),
            MinHeight = ValueParsers.AsDouble(props["minHeight"]),
            Resizable = ValueParsers.AsBool(props["resizable"]),
            Center = ValueParsers.AsBool(props["center"]),
            X = ValueParsers.AsDouble(props["x"]),
            Y = ValueParsers.AsDouble(props["y"]),
            Icon = ValueParsers.AsString(props["icon"]),
            AlwaysOnTop = ValueParsers.AsBool(props["alwaysOnTop"]),
            MaximizeRequestable = ValueParsers.AsBool(props["maximizeRequestable"]),
            ReturnButton = ValueParsers.AsBool(props["returnButton"])
                ?? ValueParsers.AsBool(props["RetrunButtom"]),
            TextInputBox = ValueParsers.AsBool(props["textInputBox"])
                ?? ValueParsers.AsBool(props["TextInputBox"]),
            MoreButton = ValueParsers.AsBool(props["moreButton"])
                ?? ValueParsers.AsBool(props["MoreButton"]),
            MoreMenu = props["moreMenu"] as JsonArray,
            TextInputIcon = ValueParsers.AsString(props["textInputIcon"]),
            HideTitleBar = ValueParsers.AsBool(props["hideTitleBar"]),
            Minimizable = ValueParsers.AsBool(props["minimizable"]),
            Maximizable = ValueParsers.AsBool(props["maximizable"]),
            Maximized = ValueParsers.AsBool(props["maximized"]),
            Theme = ValueParsers.AsString(props["theme"]),
            Backdrop = ValueParsers.AsString(props["backdrop"]),
            Scroll = ValueParsers.AsBool(props["scroll"]),
        };

        // 补丁路径下内容已经在窗口上，可以就地换包裹层
        ApplyWindowSpec(spec, contentReady: true);
    }

    private void ApplyWindowSpec(WindowSpec spec, bool contentReady = false)
    {
        try
        {
            if (!string.IsNullOrEmpty(spec.Title))
            {
                _window.Title = spec.Title;
            }

            // 主题要早于 EnsureShell 定下来：标题栏在那时建，颜色读 _isDark。
            // 后面 ApplyTheme 设置元素级 RequestedTheme，但那步在标题栏之后，
            // 光靠它来不及让自绘部分吃到正确主题。
            if (spec.Theme is { Length: > 0 } specTheme)
            {
                _isDark = specTheme.Equals("dark", StringComparison.OrdinalIgnoreCase);
            }

            // 最大化是否交给 Python 回调——没挂回调就把按钮禁用。
            if (spec.MaximizeRequestable is { } requestable)
            {
                SetMaximizeRequestable(requestable);
            }

            // 标题栏上的可选部件：返回按钮 / 带图标输入框。
            // 首次 render 时标题栏还没建，这里先把状态存下来，EnsureShell 会补上。
            if (spec.ReturnButton is { } returnButton)
            {
                _returnButton = returnButton;
            }

            if (spec.TextInputBox is { } textInputBox)
            {
                _textInputBox = textInputBox;
            }

            if (spec.MoreButton is { } moreButton)
            {
                _moreButton = moreButton;
            }

            if (spec.MoreMenu is not null)
            {
                _moreMenu = spec.MoreMenu;
            }

            if (spec.TextInputIcon is { } textInputIcon)
            {
                // 空串恢复默认放大镜（CreateTitleInputIconSource 里兜底）
                _textInputIcon = textInputIcon;
            }

            if (spec.HideTitleBar is { } hideTitleBar)
            {
                _hideTitleBar = hideTitleBar;
            }

            ApplyTitleBarOptions();

            if (Embedded)
            {
                // 子窗口的尺寸/位置/presenter 全归 EmbeddedWindow 管。
                if (spec.Theme is { Length: > 0 } embeddedTheme)
                {
                    _pendingTheme = embeddedTheme;
                    ApplyTheme(embeddedTheme);
                }

                return;
            }

            HostLog.Write("[window] title ok");

            var appWindow = _window.AppWindow;
            var scale = GetDpiScale();
            HostLog.Write($"[window] appWindow ok scale={scale}");

            if (spec.Width is { } width || spec.Height is { } height)
            {
                // 系统原生窗口：声明尺寸直接就是 HWND 尺寸，没有透明边要补偿。
                var current = appWindow.Size;
                var pixelWidth = spec.Width is { } w
                    ? (int)Math.Round(w * scale)
                    : current.Width;
                var pixelHeight = spec.Height is { } h
                    ? (int)Math.Round(h * scale)
                    : current.Height;

                appWindow.Resize(new SizeInt32(pixelWidth, pixelHeight));
                HostLog.Write($"[window] resized to {pixelWidth}x{pixelHeight}");
            }

            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                // 走到这里说明内容已经渲染成功，先把加载态收走的窗口能力还给用户，
                presenter.IsMinimizable = true;
                presenter.IsMaximizable = true;
                presenter.IsResizable = true;

                if (spec.Resizable is { } resizable)
                {
                    presenter.IsResizable = resizable;
                }

                if (spec.Minimizable is { } minimizable)
                {
                    presenter.IsMinimizable = minimizable;
                }

                if (spec.Maximizable is { } maximizable)
                {
                    presenter.IsMaximizable = maximizable;
                }

                if (spec.AlwaysOnTop is { } alwaysOnTop)
                {
                    presenter.IsAlwaysOnTop = alwaysOnTop;
                }

                if (spec.MinWidth is { } minWidth)
                {
                    presenter.PreferredMinimumWidth = (int)Math.Round(minWidth * scale);
                }

                if (spec.MinHeight is { } minHeight)
                {
                    presenter.PreferredMinimumHeight = (int)Math.Round(minHeight * scale);
                }

                HostLog.Write("[window] presenter ok");
            }

            if (spec.Center == true)
            {
                CenterOnScreen(appWindow);
                HostLog.Write("[window] centered");
            }

            // 显式坐标优先于居中：两者同时给时按坐标落地
            if (spec.X is { } posX || spec.Y is { } posY)
            {
                var current = appWindow.Position;
                appWindow.Move(new PointInt32(
                    spec.X is { } x ? (int)Math.Round(x * scale) : current.X,
                    spec.Y is { } y ? (int)Math.Round(y * scale) : current.Y));
                HostLog.Write("[window] moved");
            }

            ApplyWindowIcon(appWindow, spec.Icon);

            if (spec.Maximized is { } maximized
                && appWindow.Presenter is OverlappedPresenter windowPresenter)
            {
                if (maximized)
                {
                    windowPresenter.Maximize();
                }
                else
                {
                    windowPresenter.Restore();
                }

                HostLog.Write($"[window] maximized={maximized}");
            }

            if (spec.Theme is { Length: > 0 } theme)
            {
                _pendingTheme = theme;
                ApplyTheme(theme);
                HostLog.Write("[window] theme ok");
            }

            // 没显式传 backdrop 时也要设背景：ResolveBackdrop(null) 会按
            // 传了才设，导致 Win10 上默认窗口是纯色而非 Acrylic。
            var backdrop = spec.Backdrop;
            HostLog.Write($"[window] applying backdrop \"{backdrop ?? "(default)"}\"");
            ApplyBackdrop(backdrop ?? "");
            HostLog.Write("[window] backdrop ok");

            if (contentReady && spec.Scroll is { } scroll)
            {
                ApplyScrollMode(scroll);
            }
        }
        catch (Exception ex)
        {
            _warn($"窗口属性应用失败: {ex.Message}");
        }
    }

    private static ScrollViewer WrapForScroll(FrameworkElement root) => new()
    {
        Content = root,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Top,
    };

    private void ApplyScrollMode(bool enabled)
    {
        if (_rootId is not { } id || !_nodes.TryGetValue(id, out var root))
        {
            return;
        }

        if (_contentHost is null)
        {
            return;
        }

        var current = _contentHost.Children.Count > 0 ? _contentHost.Children[0] : null;

        if (enabled && current is not ScrollViewer)
        {
            _contentHost.Children.Clear();
            _contentHost.Children.Add(WrapForScroll(root));
            HostLog.Write("[window] scroll on");
        }
        else if (!enabled && current is ScrollViewer scroller)
        {
            scroller.Content = null;
            _contentHost.Children.Clear();
            _contentHost.Children.Add(root);
            HostLog.Write("[window] scroll off");
        }
    }

    private void ApplyWindowIcon(AppWindow appWindow, string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath))
        {
            return;
        }

        try
        {
            var full = Path.IsPathRooted(iconPath) ? iconPath : Path.GetFullPath(iconPath);
            if (!File.Exists(full))
            {
                _warn($"窗口图标不存在: {full}");
                return;
            }

            appWindow.SetIcon(full);
            HostLog.Write($"[window] icon \"{full}\"");

            // 系统图标换了，标题栏那颗也跟着换（从窗口属性重新读一次）
            _ = RefreshTitleIconAsync();
        }
        catch (Exception ex)
        {
            _warn($"窗口图标设置失败: {ex.Message}");
        }
    }

    private void ApplyTheme(string? theme)
    {
        if (_window.Content is not FrameworkElement root)
        {
            return;
        }

        if (!string.IsNullOrEmpty(theme))
        {
            _isDark = theme.Equals("dark", StringComparison.OrdinalIgnoreCase);
        }

        root.RequestedTheme = theme?.ToLowerInvariant() switch
        {
            "dark" => ElementTheme.Dark,
            "light" => ElementTheme.Light,
            _ => ElementTheme.Default,
        };

        // 内容区底色跟着主题走（标题栏在 EnsureShell 时已按 _isDark 建好）。
        if (_innerFrame is not null)
        {
            _innerFrame.Background = new SolidColorBrush(ContentBackground());
        }

        // WebView2 的内容默认是白底，深色主题下要显式设背景色，
        ApplyThemeToWebViews();
    }

    private void OnSystemThemeChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        if (dispatcher is null)
        {
            return;
        }
        dispatcher.TryEnqueue(RefreshForSystemTheme);
    }

    private void RefreshForSystemTheme()
    {
        if (!string.IsNullOrEmpty(_pendingTheme))
        {
            return; // 显式指定了主题，不跟随系统
        }
        if (_shell is null)
        {
            return;
        }

        var dark = AppTheme.IsDark;
        if (dark == _isDark)
        {
            return;
        }
        _isDark = dark;

        // 重建标题栏：里面 glyph/hover/pressed/背景色都按 _isDark 写的，
        // 重建一次全部按新主题重算（标题栏按钮回调每次新建时会重新绑定）。
        var newBar = BuildTitleBar();
        Grid.SetRow(newBar, 0);
        for (var i = _shell.Children.Count - 1; i >= 0; i--)
        {
            if (_shell.Children[i] is FrameworkElement fe && Grid.GetRow(fe) == 0)
            {
                _shell.Children.RemoveAt(i);
            }
        }
        _shell.Children.Insert(0, newBar);
        ApplyTitleBarOptions();
        _ = RefreshTitleIconAsync();

        // 内容区底色 + 外框线
        if (_innerFrame is not null)
        {
            _innerFrame.Background = new SolidColorBrush(ContentBackground());
            _innerFrame.BorderBrush = new SolidColorBrush(FrameColor());
        }

        // Acrylic/Mica 的色调跟随系统主题，清缓存强制重建
        _appliedBackdrop = null;
        ApplyBackdrop(_backdropRequested ?? "");

        ApplyThemeToWebViews();
        HostLog.Write($"[theme] 跟随系统切换 -> {(_isDark ? "dark" : "light")}");
    }

    private void ApplyThemeToWebViews()
    {
        if (_contentHost is null)
        {
            return;
        }
        var color = OpaqueContentBackground();
        var count = VisualTreeHelper.GetChildrenCount(_contentHost);
        for (var i = 0; i < count; i++)
        {
            foreach (var web in FindWebViews(VisualTreeHelper.GetChild(_contentHost, i)))
            {
                web.DefaultBackgroundColor = color;
            }
        }
    }

    private static IEnumerable<Microsoft.UI.Xaml.Controls.WebView2> FindWebViews(DependencyObject node)
    {
        if (node is Microsoft.UI.Xaml.Controls.WebView2 web)
        {
            yield return web;
        }
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            foreach (var w in FindWebViews(VisualTreeHelper.GetChild(node, i)))
            {
                yield return w;
            }
        }
    }

    private string? _appliedBackdrop;

    private string? _backdropRequested;

    private void ApplyBackdrop(string requested)
    {
        _backdropRequested = requested;

        // 先把请求解析成这台机器真能做的效果，Win10 上 Mica 会被降级成 Acrylic
        var kind = Capabilities.ResolveBackdrop(requested);

        if (_appliedBackdrop == kind) return;

        try
        {
            _window.SystemBackdrop = kind switch
            {
                "mica" => new MicaBackdrop(),
                "acrylic" => new DesktopAcrylicBackdrop(),
                _ => null,
            };
            _appliedBackdrop = kind;
        }
        catch (Exception ex)
        {
            _warn($"backdrop \"{kind}\" 应用失败: {ex.Message}");
        }
    }

    private void CenterOnScreen(AppWindow appWindow)
    {
        var display = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        var size = appWindow.Size;

        appWindow.Move(new PointInt32(
            work.X + (work.Width - size.Width) / 2,
            work.Y + (work.Height - size.Height) / 2));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private double GetDpiScale()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
            var dpi = GetDpiForWindow(hwnd);
            return dpi == 0 ? 1.0 : dpi / 96.0;
        }
        catch
        {
            return 1.0;
        }
    }
}
