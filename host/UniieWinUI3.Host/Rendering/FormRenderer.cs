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

/// <summary>
/// 表单渲染器：持有节点表，负责全量建树与增量补丁。
///
/// 节点表的键是协议里的稳定 id。所有 patch 操作都靠它定位控件，
/// 所以 id 的唯一性由 Python 侧保证，这里只做防御性校验。
/// </summary>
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

    /// <summary>
    /// RelativePanel 引用型附加属性的待解析表：子节点 id → {属性名 → 目标节点 id}。
    /// 属性应用时目标节点可能还没创建，整棵树组装完后才解析成 FrameworkElement。
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, string>> _relativeRefs =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _warnedRelativeRefs = new(StringComparer.Ordinal);

    // QSS 状态与上一次落地的样式属性。用于伪状态切换和样式表热更新时清掉旧规则。
    private readonly HashSet<string> _hoveredNodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pressedNodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _styleWatchedNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> _lastStyleProps = new(StringComparer.Ordinal);

    private string? _pendingTheme;

    /// <summary>当前根节点 id。窗口级事件按它识别「这条事件属于窗口」。</summary>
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
        // 系统深色下 XAML 控件是白字，自绘底色也必须变深，
        // 否则白底白字内容全看不见。
        _isDark = AppTheme.IsDark;
        // 系统主题在运行时可切换：订阅变化，跟随系统模式（_pendingTheme 为空）时
        // 重刷自绘外壳，避免控件变深而外壳仍是浅色（白底白字/黑底黑字）。
        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _uiSettings.ColorValuesChanged += OnSystemThemeChanged;
        }
        catch (Exception ex)
        {
            _warn($"订阅系统主题变化失败: {ex.Message}");
        }
        // 兜底：unpackaged 下 ColorValuesChanged 不一定触发，窗口重新激活时也校验一次主题
        window.Activated += (_, _) => RefreshForSystemTheme();
        _applier = new PropertyApplier(warn, emit, CreateItemChild, ResetItemChildren);
        _bridge = new EventBridge(emit, warn, TryGetNodeId, OwnerOrNull);
    }

    public int NodeCount => _nodes.Count;

    /// <summary>
    /// 每个列表（按父节点 id）在上一轮 items 里创建过的子节点 id。
    /// 列表刷新时据此把旧子节点从节点表摘掉，避免只增不减。
    /// </summary>
    private readonly Dictionary<string, List<string>> _itemChildIds = new();

    /// <summary>
    /// 为 <c>items[].children</c> 创建子控件并注册到节点表。
    ///
    /// id 形如 <c>{列表id}#{条目序号}.{子控件序号}</c>：稳定、可预测，
    /// 事件回传时能按元素反查到它。props 里缺省时给空对象，
    /// 让 NodeFactory 走默认值而不是拿到 null。
    /// </summary>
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

    /// <summary>列表重建前，把上一轮该列表创建的子节点从节点表移除。</summary>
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

    /// <summary>某个节点是否真的订阅了某个事件（select_tab 用它避免重复回事件）。</summary>
    public bool IsEventBound(string nodeId, string eventName) =>
        _bridge.IsBound(nodeId, eventName);

    private FrameworkElement? OwnerOrNull(string nodeId) =>
        TryGetOwner(nodeId, out var owner) ? owner : null;

    public bool TryGetElement(string id, [NotNullWhen(true)] out FrameworkElement? element) =>
        _nodes.TryGetValue(id, out element);

    /// <summary>
    /// 取某个节点的直接父元素（协议层的父，不是可视树的父）。
    /// TabViewItem 放在 TabItems 里时 <c>Parent</c> 是 null，未选中的页
    /// 往往还没实体化，沿可视树往上找并不可靠。
    /// </summary>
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

    /// <summary>
    /// 把元素反查成节点 id。事件载荷需要指向「具体某个子元素」时用，
    /// 例如用户关闭的是哪个标签页 —— 只回标题文字的话，同名标签会关错。
    /// </summary>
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

    // ==================================================================
    // 全量渲染
    // ==================================================================

    /// <summary>
    /// 全量渲染。
    /// </summary>
    /// <returns>
    /// 成功返回 true。失败时会把加载圈换成错误提示并返回 false，
    /// 调用方据此决定要不要把窗口装饰（最大化/最小化）交还给用户。
    /// </returns>
    public bool Render(RenderMessage message)
    {
        HostLog.Write($"[render] start nodes={message.Nodes.Count} root={message.Root}");

        Reset();
        HostLog.Write("[render] reset ok");

        _pendingTheme = message.Window.Theme;
        _rootId = message.Root;

        // 注意：这里刻意先不碰窗口尺寸和内容。
        // 建树要几百毫秒，如果先把窗口放大，用户会看到「窗口变大但内容还是加载圈」。
        // 尺寸调整放到最后，和切换 Content 紧挨着，让 WinUI 在同一帧里一起处理。

        // 第一步：把所有节点创建出来。
        // 必须早于任何父子关系操作，因为 children 可以引用后面才定义的节点。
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
        // 放在组装之前，这样 Grid 的行列定义已经就绪，子元素加入时布局才正确。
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
            // 不能 Clear（会把它们冲掉）；子节点只追加，顺序由标签条自己管理。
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

                // 同一个控件不能被挂到两个父容器下（WinUI 会直接抛异常终止进程），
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

        // 第四步：挂事件。放在最后，避免组装过程中的中间状态触发回调。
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
        // 标题栏不跟着控件树重建，否则每次 render 都会把拖动/悬停状态重置掉。
        EnsureShell();
        _contentHost!.Children.Clear();
        _contentHost.Children.Add(content);
        HostLog.Write("[render] window sized + content swapped");

        ApplyTheme(_pendingTheme);
        HostLog.Write("[render] done");
        return true;
    }

    /// <summary>标题栏高度（DIP）。有返回按钮或输入框时加高，给部件留出空间。</summary>
    private const int CompactTitleBarHeight = WindowChrome.TitleBarHeight;
    private const int ExtendedTitleBarHeight = 46;

    private int TitleBarHeight =>
        (_returnButton || _textInputBox || _moreButton)
            ? ExtendedTitleBarHeight
            : CompactTitleBarHeight;

    /// <summary>标题栏输入框的字号与高度。上下 padding 由这两个值算出。</summary>
    private const double TitleInputFontSize = 12;
    private const double TitleInputHeight = 32;

    /// <summary>
    /// 建好窗口外壳（自绘标题栏 + 内容区），只建一次。
    ///
    /// 用常驻外壳而不是每次 render 重新包一层，是因为标题栏要保留状态：
    /// 拖动中、按钮悬停、最大化图标，这些都不该被一次内容刷新打断。
    /// </summary>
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
        //
        // 这里只画 Padding、不画任何底色：那一圈区域没有任何像素，
        // 露出的是 DWM 玻璃层后面的桌面——也就是真正的「透明边框」。
        // 内容区（inner）的尺寸不受影响，只是整体往里挪。
        //
        // 这一层同时把外壳「降」成 Window.Content 的子元素：
        // 要裁剪圆角只能靠 Composition 的 GeometricClip，而 Clip 设在
        // Window.Content 上是无效的（那是框架托管的 island 根 visual，
        // 改动会被框架忽略），所以被裁的 inner 必须是普通元素。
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

        // AppWindow 对**嵌入子窗口**是 null——它已经被 SetParent 改成 WS_CHILD，
        // WinUI 的 AppWindow 随之失效。这里必须判空，否则子窗口一渲染就
        // NullReferenceException。
        var appWindow = _window.AppWindow;
        if (appWindow is not null)
        {
            appWindow.Changed += (_, _) => UpdateChrome();
        }

        // 标题栏这会儿才建好，把之前收到的状态补上
        SetMaximizeRequestable(_maximizeRequestable);
        UpdateInnerBackground();

        // 从窗口属性读实际图标，替换标题栏里的占位字形
        _ = RefreshTitleIconAsync();
    }

    /// <summary>
    /// 从 Win32 窗口属性读实际图标，填进自绘标题栏。
    ///
    /// AppWindow.SetIcon 是异步落地的，设置完立刻读可能还是旧图标；
    /// 所以 ApplyWindowIcon 里也会再调一次来覆盖。
    /// </summary>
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

    /// <summary>
    /// 按当前窗口状态重算外观。
    ///
    /// 两条规则：
    /// - **嵌入的子窗口**：不要外围透明边。
    /// - **最大化**：不要外围透明边，也不要圆角——最大化时窗口就是整块屏幕，
    ///   再留一圈透明边和圆角会露出屏幕边缘的一线，很怪。
    /// </summary>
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
        //
        // 之前靠 Session 在切换最大化时调 SetMaximizedVisual，但**拖动标题栏
        // 还原**走的是 presenter.Restore()，不经过那条路径，图标就不更新了。
        // 子窗口的按钮是「折叠/填满」语义，不受最大化影响。
        if (_maximizeGlyph is not null && !_embedded)
        {
            _maximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        }
    }

    private const int GWL_STYLE = -16;
    private const long WS_MAXIMIZE = 0x01000000L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    /// <summary>从最大化还原成普通窗口。</summary>
    /// <summary>窗口当前是不是最大化状态。</summary>
    private bool IsMaximizedNative()
    {
        var hwnd = WindowNative.GetWindowHandle(_window);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        return (GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_MAXIMIZE) != 0;
    }

    /// <summary>
    /// XAML 内容用的圆角半径（DIP）。
    ///
    /// Win11：DWM 给带边框的窗口画 8px 系统圆角，XAML 这里用 9px——
    /// 比 DWM 大 1px，让 XAML 的直角边缘落在 DWM 圆角遮罩以内，不会露出
    /// 方角。窗口本身无边线（描边交给 DWM）。
    /// Win10：DWM 没有系统圆角，XAML 保持直角，另套 1px 边线勾勒边界。
    /// 最大化：直角铺满工作区，圆角会露出屏幕边缘一条缝。
    /// </summary>
    private int ContentCornerRadius() => WindowChromeLook.CornerRadius(IsMaximizedNative());

    /// <summary>1px 外框线颜色（#707070）。</summary>
    private static Windows.UI.Color FrameColor() => WindowChromeLook.Frame;

    /// <summary>
    /// 当前是否深色主题。自绘标题栏/内容底色都读它。
    ///
    /// 取值优先级：
    /// 1. 窗口显式 theme=dark/light（ApplyWindowSpec / ApplyTheme 设置）；
    /// 2. 没指定 theme 时跟随系统主题——系统深色下 XAML 控件渲染成白字，
    ///    自绘底色若仍是白色就变成白底白字，内容全看不见。
    /// </summary>
    private bool _isDark;

    /// <summary>
    /// 内容区底色。半透明，让底下的 SystemBackdrop（Win11 Mica /
    /// Win10 Acrylic）透出来——刷成不透明纯色会把 Acrylic 完全盖住，
    /// 表现为「backdrop 没降级，只有纯色」。
    /// alpha：深色 1/2（128）、浅色 1/5（51）。
    /// </summary>
    private Windows.UI.Color ContentBackground() => WindowChromeLook.Content(_isDark);

    /// <summary>不透明底色：给 WebView2 等自身不透明的容器用。</summary>
    private Windows.UI.Color OpaqueContentBackground() => WindowChromeLook.Opaque(_isDark);

    /// <summary>标题栏 / 内容里的文字与图标色。</summary>
    private Windows.UI.Color TitleGlyphColor() => WindowChromeLook.Glyph(_isDark);

    /// <summary>标题栏按钮的悬停 / 按下灰（深色下用亮一档的灰）。</summary>
    private Windows.UI.Color TitleHoverColor() => WindowChromeLook.Hover(_isDark);

    private Windows.UI.Color TitlePressedColor() => WindowChromeLook.Pressed(_isDark);

    /// <summary>标题栏：应用图标 + 标题文字 + 最小化 / 最大化 / 关闭。</summary>
    private FrameworkElement BuildTitleBar()
    {
        var glyphColor = TitleGlyphColor();
        var whiteColor = Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        var hoverGray = TitleHoverColor();
        // 透明态必须保留目标灰的 RGB，只把 A 归零。
        // 若用 FromArgb(0,0,0,0)，淡入时会从纯黑插值到灰，中途出现黑色杂色。
        var clearGray = Windows.UI.Color.FromArgb(0, hoverGray.R, hoverGray.G, hoverGray.B);
        var clearRed = Windows.UI.Color.FromArgb(0, 0xC4, 0x2B, 0x1C);
        var pressedGray = TitlePressedColor();
        var hoverRed = Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
        var pressedRed = Windows.UI.Color.FromArgb(255, 0xF1, 0x70, 0x7A);

        // ---- 左侧：返回按钮（可选） + 窗口图标 + 标题 + 输入框（可选） ----
        //
        // 图标从 Win32 窗口属性里读（WM_GETICON / 类默认图标），不是写死的
        // Segoe 字形——那样设了 icon= 也只在任务栏生效，标题栏一个样。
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
        // 右边留 8px，和图标到标题文字的间距一致——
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
        // 否则会叠成两条线、圆角也对不上。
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
            // 不能让 TextBox 自己居中，否则它的可点区域比边框窄一圈。
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        // 图标和普通控件一致：字形 / png / jpg / ico / bmp / svg 都能用。
        // IconSourceElement 把 IconSource 变成可放进 Grid 的 UIElement。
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

        // 输入框里的点击/双击不能被标题栏抢去拖动或最大化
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

        // 「...」按钮：紧贴输入框右侧，位于最小化/最大化/关闭之前。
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
                    // 挂了 Python 回调：交给 Python 决定（它会调 maximize()/restore()）
                    MaximizeButtonPressed?.Invoke();
                }
                else if (!_embedded)
                {
                    // 真实窗口没挂回调：走系统原生最大化/还原，
                    // 按钮不能因为没回调就点不动。子窗口语义不同（折叠/填满），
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
        // 喂进去时机总差一拍。捕获指针是为了拖出标题条后仍能继续收到移动事件。
        bar.PointerPressed += (_, e) =>
        {
            e.Handled = true;

            // 最大化状态下拖标题栏 = 先还原再拖，由 BeginDrag 负责
            // （它还原后会把窗口挪到光标位置，避免拖动时跳一下）。

            _draggingTitleBar = true;
            bar.CapturePointer(e.Pointer);

            // 记下指针在标题栏里的位置。从最大化还原时，要把标题栏上
            // 「按下的那个点」对回鼠标底下，所以这个坐标得留一份。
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

        // 双击标题栏 = 最大化 / 还原，和系统标题栏一致
        bar.DoubleTapped += (_, e) =>
        {
            e.Handled = true;

            if (_maximizeRequestable)
            {
                MaximizeButtonPressed?.Invoke();
            }
            else if (!_embedded)
            {
                // 同按钮：真实窗口未挂回调也走原生切换
                ToggleMaximizeNative();
            }
        };

        _titleBarBorder = bar;

        // 标题栏刚建好，把 render 之前收到的开关补上
        ApplyTitleBarOptions();

        return bar;
    }

    /// <summary>
    /// <summary>
    /// 弹出标题栏「...」菜单。菜单定义来自 window.moreMenu，每次点击重建，
    /// 这样运行期 configure(moreMenu=...) 立刻生效，不需要维护缓存失效。
    /// </summary>
    private void ShowMoreMenu(FrameworkElement anchor)
    {
        if (_moreMenu is not { Count: > 0 })
        {
            return;
        }

        var flyout = new MenuFlyout
        {
            // 从按钮下方展开，并让菜单右缘对齐按钮右缘，避免越过窗口右边。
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

    /// <summary>
    /// 标题栏输入框的图标源：字形走 FontIconSource 并着色，图片走 IconResolver
    /// （和 TabView 等控件同一套）；空串回到默认放大镜。
    /// </summary>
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

    /// 按 window spec 显隐标题栏上的返回按钮和输入框。
    ///
    /// 两者始终建好，只切 Visibility——这样 configure() 改属性时不必重建
    /// 标题栏（重建会打断拖动状态和输入框里的文字）。
    /// </summary>
    private void ApplyTitleBarOptions()
    {
        var returnVisibility = _returnButton ? Visibility.Visible : Visibility.Collapsed;
        if (_returnBox is not null && _returnBox.Visibility != returnVisibility)
        {
            _returnBox.Visibility = returnVisibility;
        }

        // 返回按钮要贴到标题栏最左边——和右侧按钮组一样从边缘起算。
        // 没有返回按钮时，图标仍然保留原来的 12px 缩进。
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

        // hideTitleBar：整条自绘标题栏收起（含三个窗口按钮和扩展部件），
        // 只留内容区。shell 第一行是 Auto，Collapsed 后自然塌成 0 高。
        var barVisibility = _hideTitleBar ? Visibility.Collapsed : Visibility.Visible;
        if (_titleBarBorder is not null && _titleBarBorder.Visibility != barVisibility)
        {
            _titleBarBorder.Visibility = barVisibility;
        }

        // 任一扩展部件打开，标题栏从 32 加高到 46：
        // 返回按钮和输入框都比 32 高，挤在默认高度里会顶到上下边缘。
        // 按钮、标题栏本体一起改，否则按钮会浮在加高后的空白里。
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
        // 否则加高后子窗口还能被拖到标题栏的按钮上。
        var hwnd = WindowNative.GetWindowHandle(_window);
        if (hwnd != IntPtr.Zero)
        {
            EmbeddedWindow.SetTitleBarHeight(hwnd, height);
        }
    }

    /// <summary>把标题栏输入框里的文本发回 Python。</summary>
    private void EmitTitleInput(string name)
    {
        if (_rootId is null)
        {
            return;
        }

        var data = new JsonObject { ["text"] = _titleInput?.Text ?? "" };
        _emit(_rootId, name, data, false);
    }

    /// <summary>标题栏上的普通按钮（最小化 / 最大化同款）：透明底，悬停浅灰。</summary>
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

    /// <summary>
    /// 设置最大化按钮是否走 Python 回调。
    ///
    /// 真实窗口（顶层）永远可点：挂了回调交给 Python，没挂就走系统原生
    /// 最大化/还原。嵌入子窗口语义不同（折叠/填满），未挂回调时保持禁用。
    /// </summary>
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

    /// <summary>系统原生最大化 / 还原切换（真实窗口未挂 Python 回调时走这条）。</summary>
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

    /// <summary>最大化 / 还原状态变化时切图标。</summary>
    public void SetMaximizedVisual(bool maximized)
    {
        if (_maximizeGlyph is not null)
        {
            _maximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        }
    }

    /// <summary>标题文字联动，供 configure(title=...) 之后调用。</summary>
    public void SetTitleVisual(string title)
    {
        if (_titleText is not null)
        {
            _titleText.Text = title;
        }
    }


    /// <summary>
    /// 每个 brush 复用一个 Storyboard。
    ///
    /// 为什么要复用而不是每次新建：
    /// 1. 新建的 Storyboard 只放在局部变量里，方法返回就可能被 GC 回收，
    ///    动画停在半路——看起来就是"淡到一半不动"；
    /// 2. 同一属性上跑着两条 Storyboard 会互相抢写，快速进出时颜色会抖。
    /// 复用一个、每次 Stop 后重设 From/To 再 Begin，两个问题一起没了。
    /// </summary>
    private static readonly Dictionary<SolidColorBrush, Storyboard> BrushAnimations = new();

    /// <summary>
    /// 把 brush 的颜色补间到目标色（默认 200ms，对齐系统标题栏按钮的过渡感）。
    ///
    /// 必须开 <c>EnableDependentAnimation</c>：ColorAnimation 走 UI 线程逐帧计算，
    /// 不开这个开关 WinUI 会静默忽略整条动画——看起来像"没生效"，实际上是被拦掉了。
    ///
    /// <c>From</c> 取 brush 当前颜色：动画没播完就再次触发（悬停没结束就移出），
    /// 会从"此刻屏幕上的颜色"接着补间，而不是跳回起点。
    /// </summary>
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

    /// <summary>
    /// 关闭淡出用的 Storyboard 必须存实例字段：局部变量在方法返回后可能被 GC 回收，
    /// 动画停在半路甚至根本不播——表现就是「淡出动画消失」。
    /// </summary>
    private Storyboard? _closeFadeStoryboard;

    /// <summary>窗口关闭前的淡出时长。</summary>
    private const int CloseFadeMilliseconds = 100;

    /// <summary>关闭时窗口缩小到的比例。</summary>
    private const double CloseFadeScale = 0.9;

    /// <summary>
    /// 让整扇窗口的 XAML 内容一边缩小一边淡出，结束后回调。
    ///
    /// 动画的是外壳根容器的 RenderTransform 和 Opacity——不是改窗口透明度，
    /// 也不是 ShowWindow：内容先缩到 90% 并淡到全透明，100ms 后再真正 Close，
    /// 用户看到的是平滑消失而不是一瞬间没了。
    /// </summary>
    public void FadeOut(Action onDone)
    {
        var root = _outerFrame;
        if (root is null)
        {
            onDone();
            return;
        }

        // 缩放以窗口中心为锚点；从当前值起动画，避免已有变换时跳一下。
        root.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var scale = root.RenderTransform as ScaleTransform;
        if (scale is null)
        {
            scale = new ScaleTransform();
            root.RenderTransform = scale;
        }

        // 用 XAML Storyboard（Opacity + ScaleX + ScaleY），和 FadeBrush 同一套路子：
        // Composition 的 CreateScalarAnimation 在这版 WinAppSDK 元数据里不可用。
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
        _closeFadeStoryboard = storyboard; // 持有引用，防止动画期间被 GC 回收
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

        // 刻意不清空 Content：旧内容（加载圈，或上一版界面）留到新树建好再整体替换。
        // 提前清空的话，建树那几百毫秒里窗口会是一片空白，比割裂感更难受。
    }

    /// <summary>
    /// render 失败时把加载圈换成错误提示。
    ///
    /// 只处理「表单本身有问题」这类失败（根节点缺失、根节点有父节点）。
    /// 协议层的致命错误会直接关掉宿主，那时窗口已经不在了，轮不到这里。
    /// </summary>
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
                // 窗口此刻还是加载态那个小尺寸，所以细节文字要限宽换行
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

            // 标题也一起改，否则标题栏还挂着「正在加载」，和内容自相矛盾
            _window.Title = "加载失败";

            HostLog.Write("[render] error view shown: " + detail);
        }
        catch (Exception ex)
        {
            HostLog.Write("show error view failed: " + ex.Message);
        }
    }

    // ==================================================================
    // 增量补丁
    // ==================================================================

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

        // 新增节点或改了引用属性后，补解析之前悬空的 RelativePanel 引用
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

    /// <summary>
    /// 把一个模板展开成真实节点树，挂到 parent 下。复用 render/insert 的建节点管线
    /// （NodeFactory → 属性 → 父子 → 事件），保证模板实例和普通控件行为一致。
    /// 返回 false 时 error 带原因；调用方负责回 templateInstanceResult。
    /// </summary>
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

        // 模板 root 是列表里 children 不引用任何其它节点的那一个（Python 侧保证唯一）。
        // 通过「谁不作为别人的 child」反推，避免依赖列表顺序。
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

        // 预检：id 不能和现有节点冲突，避免建到一半失败留下半棵树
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

        // 第五步：挂事件（最后，避免组装中间状态触发回调）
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

        // 如果有别的节点引用了被删掉的节点，清掉悬空记录，避免重建后误挂到新节点上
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

    /// <summary>
    /// 找到节点真正能挂子元素的地方。
    ///
    /// 普通容器本身就是 Panel；Scroll 节点是 ScrollViewer，它没有 Children，
    /// 真正装内容的是里面那层 StackPanel。把差异收在这里，
    /// 建树、插入、移动三条路径就不用各自判断一次。
    /// </summary>
    private static Panel? ChildHostOf(FrameworkElement element)
    {
        // WebView2 缺运行时的降级占位也是 Border，但它的 Child 是提示文字，
        // 不能让子节点把「加载失败」冲掉。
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

    /// <summary>能不能挂子节点。TabView 的子节点是标签，不是 Panel.Children。</summary>
    private static bool CanHaveChildren(FrameworkElement element) =>
        element is TabView || ChildHostOf(element) is not null;

    /// <summary>
    /// 统一挂载入口：建树、insert、move 三条路径共用。
    ///
    /// TabView 的两类子元素都是 TabViewItem：
    /// - PinnedTab 插到「固定标签块」的末尾，永远排在普通标签前面；
    /// - TabPage 追加到 TabItems 末尾，受 WinUI 内置拖动重排 / 关闭机制管理。
    ///
    /// 两类标签都忽略协议里的 index：标签条的真实顺序由用户拖动决定，
    /// 用 Python 侧 children 的下标去硬插反而会错位。
    /// </summary>
    private static bool AttachChild(FrameworkElement parent, FrameworkElement child, int index)
    {
        if (parent is TabView tabs)
        {
            if (child is TabViewItem tab)
            {
                if (ExtendedControls.IsPinnedTab(tab))
                {
                    // 固定标签块内部保持添加顺序，整块永远在普通标签之前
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

    /// <summary>
    /// 收集某个节点及其全部子孙的 id。删除时要一起清出节点表。
    ///
    /// 旧实现每出队一个节点就遍历整个 _parentOf，还用 List.Contains 判重，
    /// 删一棵 N 个节点的子树是 O(N²·M)；examples/03_live.py 里逐行 destroy()
    /// 会把这个成本放大成明显的卡顿。先一次性建邻接表再 BFS，整体 O(N+M)。
    /// </summary>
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

    /// <summary>
    /// 供 MicroRuntime 的 set 指令使用：走和普通 patch 完全相同的属性应用链
    /// （含回声抑制），但不需要组装一条 patch 消息。
    /// micro 是显式写入，不和样式表再合并。
    /// </summary>
    public void ApplyMicroProps(string nodeId, JsonObject props)
    {
        if (!_nodes.TryGetValue(nodeId, out var element))
        {
            throw new InvalidOperationException($"micro set 的节点不存在: {nodeId}");
        }

        ApplyPropsSuppressed(nodeId, element, props);
    }

    /// <summary>样式表热更新：重算所有节点的样式，并清掉旧规则留下的属性。</summary>
    public void RefreshStyles()
    {
        foreach (var id in _nodes.Keys.ToList())
        {
            RefreshNodeStyle(id);
        }
    }

    /// <summary>某个节点状态变化后只重刷它自己，避免整棵树抖动。</summary>
    private void RefreshNodeStyle(string nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var element)
            || !_specs.TryGetValue(nodeId, out var spec))
        {
            return;
        }

        // hover / focus 变化只该重算样式。
        // 不能走 ApplyEffectivePropsSuppressed：那里会把 spec.Props 整批重放，
        // 于是 items 被重建、selectedIndex 被打回初始值、autoCollapse 被重新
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

    /// <summary>
    /// 应用显式属性 + C# 样式引擎算出来的默认值。显式属性后写，天然覆盖样式。
    /// </summary>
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

    /// <summary>
    /// 把待解析的 RelativePanel 引用型附加属性落到真实元素上。
    /// 在 render / patch / 模板实例化的整棵树组装完成后调用；解析成功的条目会移除，
    /// 目标尚不存在的留到后续 patch 补上（告警去重，不刷屏）。
    /// </summary>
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

    /// <summary>
    /// 首帧属性应用发生在父子挂载之前，_parentOf 还没填；这时从 NodeSpec.Children 反查。
    /// 挂载之后优先用 _parentOf，避免跨树重复 id 时误判。
    /// </summary>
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

    /// <summary>应用属性，期间把元素标记为「程序在改」，压住回声事件。</summary>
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

    /// <summary>
    /// 分发事件名：根节点上的窗口级事件挂到 Window 上，其余挂到元素本身。
    /// Python 侧统一用 <c>win.bind("closing", ...)</c>，不需要知道宿主把处理器挂在哪。
    /// </summary>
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

    // ==================================================================
    // 窗口
    // ==================================================================

    /// <summary>
    /// true 表示这扇窗已经被嵌成父窗口的 WS_CHILD 子窗口，
    /// 几何由 EmbeddedWindow 用 SetWindowPos 管，渲染层不能再 Resize 或动 presenter。
    /// </summary>
    /// <summary>
    /// 嵌入的子窗口（WS_CHILD）。
    ///
    /// 子窗口不需要外围那圈透明边：它没有 DWM 那一套，边框留着只是白占地方。
    /// </summary>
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

    /// <summary>
    /// 窗口外壳自绘的底色。
    ///
    /// 子窗口也**要**有不透明的底色：它下面就是父窗口的内容，完全透明的话
    /// 父窗口的文字会直接透上来（子窗口是 WS_CHILD，永远画在父窗口之上，
    /// 透明处照样能看见下层）。
    ///
    /// 之前那块「矩形白边」不是这里来的，是 **Window 根 Visual** 自带的默认
    /// 底色——根 Visual 是矩形，不管里面的内容怎么裁都会露出来。
    /// 那个由 TransparentBackdrop 负责置透明，这里这层照旧自绘圆角白底，
    /// 两者不冲突：根 Visual 透明（矩形白边没了）+ 这层圆角白底（挡住下层文字）。
    /// </summary>
    private void UpdateInnerBackground()
    {
        if (_innerFrame is null)
        {
            return;
        }

        _innerFrame.Background = new SolidColorBrush(ContentBackground());
    }

    /// <summary>嵌入子窗口的自绘标题栏点了关闭，由 Session 决定是发事件还是直接关。</summary>
    public Action? CloseButtonPressed { get; set; }

    /// <summary>嵌入子窗口的自绘标题栏点了最小化（折叠到父窗口左下角）。</summary>
    public Action? MinimizeButtonPressed { get; set; }

    /// <summary>标题栏的最大化 / 还原按钮，双击标题栏也走这里。</summary>
    public Action? MaximizeButtonPressed { get; set; }

    /// <summary>标题栏应用图标左边的返回按钮，点了发 returnRequested 给 Python。</summary>
    public Action? ReturnButtonPressed { get; set; }

    /// <summary>标题栏输入框右边、操作按钮左边的「...」按钮。</summary>
    public Action? MoreButtonPressed { get; set; }

    /// <summary>
    /// 嵌入子窗口当前是否折叠。标题栏的最小化按钮图标据此切换：
    /// 折叠后变成「还原」，展开时是「最小化」。
    /// </summary>
    public bool EmbeddedCollapsed { get; set; }

    /// <summary>标题栏上那个会变的图标（最小化 / 还原二合一）。</summary>
    private FontIcon? _minimizeGlyph;

    /// <summary>最大化 / 还原二合一的图标。</summary>
    private FontIcon? _maximizeGlyph;

    /// <summary>标题栏上的标题文字，跟随 Window.Title 更新。</summary>
    private TextBlock? _titleText;

    /// <summary>系统主题监听，跟随系统模式时重刷自绘外壳。</summary>
    private Windows.UI.ViewManagement.UISettings? _uiSettings;

    /// <summary>窗口外壳：第一行标题栏，第二行内容。只建一次，之后只换内容区。</summary>
    private Grid? _shell;

    /// <summary>内容区的宿主。控件树替换的是它，标题栏不受影响。</summary>
    private Grid? _contentHost;

    /// <summary>圆角几何，尺寸变化时同步（Composition 裁剪带抗锯齿）。</summary>

    /// <summary>外围透明边那一层。</summary>
    private Border? _outerFrame;

    /// <summary>真正画内容的容器（白底 + 圆角 + 外框线）。</summary>
    private Border? _innerFrame;

    /// <summary>自绘标题栏。最大化时要取消它的上两角圆角。</summary>
    private Border? _titleBarBorder;

    /// <summary>隐藏整个自绘标题栏（只留内容区）。</summary>
    private bool _hideTitleBar;

    /// <summary>标题栏上的窗口图标。</summary>
    private Microsoft.UI.Xaml.Controls.Image? _titleIcon;

    /// <summary>标题栏上的最大化按钮（可能要禁用）。</summary>
    private Border? _maximizeBox;

    /// <summary>标题栏上的最小化按钮。</summary>
    private Border? _minimizeBox;

    /// <summary>标题栏上的关闭按钮。</summary>
    private Border? _closeBox;

    /// <summary>应用图标左边的返回按钮。</summary>
    private Border? _returnBox;

    /// <summary>输入框右边、操作按钮左边的「...」按钮。</summary>
    private Border? _moreBox;

    /// <summary>标题栏里装左侧部件与右侧按钮的网格：左边距随返回按钮显隐变化。</summary>
    private Grid? _titleBarInner;

    /// <summary>标题右边的带图标输入框（整个格子，控制显隐）。</summary>
    private Grid? _titleInputHost;

    /// <summary>标题栏输入框本体，供运行期读写文本。</summary>
    private TextBox? _titleInput;

    /// <summary>标题栏输入框左侧图标，供运行期换图标。</summary>
    private IconSourceElement? _titleInputIcon;

    /// <summary>标题栏是否显示返回按钮。</summary>
    private bool _returnButton;

    /// <summary>标题栏是否显示输入框。</summary>
    private bool _textInputBox;

    /// <summary>标题栏是否显示「...」按钮。</summary>
    private bool _moreButton;

    /// <summary>「...」按钮的悬浮菜单定义，可嵌套 children。</summary>
    private JsonArray? _moreMenu;

    /// <summary>标题栏输入框左侧图标；缺省用放大镜。字形或图片文件路径。</summary>
    private string _textInputIcon = "\uE721";

    /// <summary>已经应用到图标元素上的值，避免每次 ApplyTitleBarOptions 都重建。</summary>
    private string _appliedInputIcon = "\uE721";

    /// <summary>
    /// 最大化是否交给 Python 回调处理。
    ///
    /// 没挂回调时按钮是禁用的——宿主不自己决定要不要最大化。
    /// </summary>
    private bool _maximizeRequestable;

    private bool _embedded;

    /// <summary>标题栏是否正在被拖动（指针事件驱动，不用系统移动循环）。</summary>
    private bool _draggingTitleBar;

    /// <summary>切换最小化按钮的图标外观。</summary>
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

    /// <param name="contentReady">
    /// 为 true 表示窗口里已经有内容，可以就地调整「要不要滚动」。
    /// 首次 render 传 false——那时新树还没挂上去，包旧内容纯属白做。
    /// </param>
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
                // 这里只要碰 AppWindow.Resize，刚 SetWindowPos 摆好的几何就被打回默认值。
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
                // 再用协议里的显式值覆盖。顺序反了的话上一步会把这里的设置抹掉。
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
            // 系统能力给默认值（Win11 Mica / Win10 Acrylic）。以前只有显式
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

    /// <summary>
    /// 把根节点包进 ScrollViewer。
    ///
    /// 几个参数刻意不取默认值：
    /// - 关掉横向滚动：界面是纵向流式布局，横向滚动只会带来误触
    /// - HorizontalContentAlignment 改成 Stretch：ScrollViewer 默认是 Left，
    ///   会让原本撑满宽度的子元素突然缩到内容宽度，看起来像布局坏了
    /// </summary>
    private static ScrollViewer WrapForScroll(FrameworkElement root) => new()
    {
        Content = root,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Top,
    };

    /// <summary>运行中切换整窗滚动。只在窗口补丁路径调用。</summary>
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
            // 必须先摘下来：同一个控件挂在两个父容器上，WinUI 会直接杀进程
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

    /// <summary>
    /// 设置窗口图标。只接受磁盘上的绝对/相对路径，且文件必须存在——
    /// AppWindow.SetIcon 对不存在的路径是静默忽略，不返回错误，很难排查。
    /// </summary>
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
        // 否则页面加载前/透明页会是一块刺眼的白。
        ApplyThemeToWebViews();
    }

    /// <summary>
    /// 系统深浅色切换：XAML 控件树（ElementTheme.Default）会自动跟随，但自绘标题栏
    /// 和外框底色是在建窗口时按 _isDark 写死的，不跟着变——结果就是白底白字或黑底黑字。
    /// 只在「跟随系统」模式（未显式 configure(theme=)）下重刷外壳。
    /// </summary>
    private void OnSystemThemeChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        // UISettings.ColorValuesChanged 可能从非 UI 线程触发，切回 UI 线程
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        if (dispatcher is null)
        {
            return;
        }
        dispatcher.TryEnqueue(RefreshForSystemTheme);
    }

    /// <summary>
    /// 检查系统主题是否与外壳当前主题一致，不一致就重刷外壳。
    /// 由 ColorValuesChanged 和窗口 Activated 两条路径调用——后者是兜底：
    /// unpackaged 下 ColorValuesChanged 不一定可靠，切回窗口时至少能校正。
    /// </summary>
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
        // 新标题栏的 _titleIcon 是空的 Image，异步重新加载窗口图标，否则图标消失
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

    /// <summary>把当前主题的背景色应用到内容树里的所有 WebView2。</summary>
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

    /// <summary>已应用的 backdrop 类型。patch 改标题栏等属性时会重新走
    /// ApplyWindowSpec → ApplyBackdrop，若效果没变就跳过重设——
    /// 重新给 SystemBackdrop 赋值会让 Acrylic/Mica 重建，表现为「模糊闪一下」。</summary>
    private string? _appliedBackdrop;

    /// <summary>最近一次请求的 backdrop 原文（系统主题切换时要按它重建）。</summary>
    private string? _backdropRequested;

    private void ApplyBackdrop(string requested)
    {
        _backdropRequested = requested;

        // 先把请求解析成这台机器真能做的效果，Win10 上 Mica 会被降级成 Acrylic
        var kind = Capabilities.ResolveBackdrop(requested);

        // 效果没变就不重建，避免重绘标题栏/改其他窗口属性时模糊丢失闪一下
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

    /// <summary>
    /// 协议里的尺寸是逻辑像素（DIP），而 AppWindow 用的是物理像素，
    /// 中间差一个显示器缩放系数。125% 缩放下不换算窗口会小一圈。
    /// </summary>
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
