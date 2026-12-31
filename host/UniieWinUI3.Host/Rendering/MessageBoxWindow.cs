using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// WinUI 3 自绘消息框。标题栏沿用主窗口同一套逻辑（配色走 AppTheme、圆角走
/// WindowChromeLook、指针拖动走 EmbeddedWindow），内容区用 Acrylic，
/// 宽高按内容自适应，按钮右对齐。
/// </summary>
internal sealed class MessageBoxWindow : Window
{
    private const double TitleH = 32;          // 与主窗口 WindowChrome.TitleBarHeight 一致
    private const double CloseW = 46;          // 与主窗口窗口按钮同宽
    private const double ContentMinH = 90;
    private const double IconSize = 32;
    private const double IconLeft = 26;
    private const double TextLeft = 64;
    private const double TextWidth = 322;
    private const double ButtonBarH = 64;
    private const double BtnW = 88;
    private const double ButtonH = 32;
    private const double ButtonGap = 10;
    private const double SideMargin = 24;
    private const double MinWidth = 360;

    private readonly string _valueOnClose;
    private readonly string _titleText;
    private readonly string _messageText;
    private readonly string _icon;
    private readonly (string Label, string Value)[] _buttons;
    private bool _answered;
    private bool _dragging;
    private bool _isDark;

    // 随主题变化的元素/brush，运行时切系统主题时统一刷新
    private Border? _frame;
    private Border? _titleBar;
    private TextBlock? _titleTextElement;
    private SolidColorBrush? _closeFgBrush;
    private Grid? _contentArea;
    private Grid? _buttonBar;
    private Windows.UI.ViewManagement.UISettings? _uiSettings;

    public event Action<string>? Answered;

    public MessageBoxWindow(string title, string text, string buttons, string icon, string cancelValue)
    {
        _valueOnClose = cancelValue;
        _titleText = title;
        _messageText = text;
        _icon = icon;
        _buttons = ButtonsFor(buttons, cancelValue);
        Title = title;

        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
                // 消息框是固定大小：禁止缩放/最小化/最大化，只剩自绘的关闭按钮
                presenter.IsResizable = false;
                presenter.IsMinimizable = false;
                presenter.IsMaximizable = false;
            }
            AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        }
        catch { }

        SystemBackdrop = new DesktopAcrylicBackdrop(); // Win10 Acrylic，强制不走 Mica

        _isDark = AppTheme.IsDark;
        var root = BuildBody();
        // 1px 外框：和主窗口同一套边框色 + 圆角，之前重写时丢了
        _frame = new Border
        {
            BorderBrush = new SolidColorBrush(AppTheme.FrameBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(WindowChromeLook.CornerRadius(false)),
            Child = root,
        };
        Content = _frame;
        AppWindow.Resize(new SizeInt32((int)MinWidth, 172));
        CenterOnScreen();
        _frame.Loaded += (_, _) => FitSize(root);

        // 跟随系统主题切换（窗口 Activated 兜底：unpackaged 下事件不一定触发）
        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.GetForCurrentThread()?.TryEnqueue(RefreshTheme);
        }
        catch { }
        Activated += (_, _) => RefreshTheme();
    }

    private Grid BuildBody()
    {
        var isDark = _isDark;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleH) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ContentMinH) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ButtonBarH) });

        // ---- 标题栏：沿用主窗口配色 / 圆角 / 拖动 ----
        var bar = new Border
        {
            Height = TitleH,
            Background = new SolidColorBrush(WindowChromeLook.Opaque(isDark)),
            CornerRadius = new CornerRadius(
                WindowChromeLook.CornerRadius(false), WindowChromeLook.CornerRadius(false), 0, 0),
        };
        _titleBar = bar;
        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleTextElement = new TextBlock
        {
            Text = _titleText,
            FontSize = 13,
            Foreground = new SolidColorBrush(WindowChromeLook.Glyph(isDark)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        inner.Children.Add(_titleTextElement);
        // 关闭按钮：照主窗口用 Border + 指针事件，PointerPressed/Released 里
        // e.Handled=true 阻断冒泡到 bar 的拖动——用 Button+Click 会让点击同时触发拖动。
        var closeGlyph = new FontIcon
        {
            Glyph = "\uE8BB", // 与主窗口一致
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var closeBg = new SolidColorBrush(WindowChromeLook.CloseClear);
        var closeFg = new SolidColorBrush(WindowChromeLook.Glyph(isDark));
        _closeFgBrush = closeFg;
        closeGlyph.Foreground = closeFg;
        var close = new Border
        {
            Width = CloseW,
            Height = TitleH,
            Background = closeBg,
            Child = closeGlyph,
        };
        close.PointerEntered += (_, _) =>
        {
            WindowChromeLook.FadeBrush(closeBg, WindowChromeLook.CloseHover);
            WindowChromeLook.FadeBrush(closeFg, WindowChromeLook.White);
        };
        close.PointerExited += (_, _) =>
        {
            WindowChromeLook.FadeBrush(closeBg, WindowChromeLook.CloseClear);
            WindowChromeLook.FadeBrush(closeFg, WindowChromeLook.Glyph(_isDark));
        };
        close.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            WindowChromeLook.FadeBrush(closeBg, WindowChromeLook.ClosePressed);
        };
        close.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            WindowChromeLook.FadeBrush(closeBg, WindowChromeLook.CloseHover);
            Answer(_valueOnClose);
        };
        Grid.SetColumn(close, 1);
        inner.Children.Add(close);
        bar.Child = inner;

        // 拖动逻辑与主窗口一致：手动指针驱动 + 捕获 + 捕获丢失收尾
        bar.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            _dragging = true;
            bar.CapturePointer(e.Pointer);
            var p = e.GetCurrentPoint(bar).Position;
            EmbeddedWindow.BeginDrag(this, p.X, p.Y);
        };
        bar.PointerMoved += (_, _) => { if (_dragging) EmbeddedWindow.UpdateDrag(this); };
        bar.PointerReleased += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false;
            bar.ReleasePointerCapture(e.Pointer);
            EmbeddedWindow.EndDrag(this);
        };
        bar.PointerCaptureLost += (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            EmbeddedWindow.EndDrag(this);
        };

        Grid.SetRow(bar, 0);
        root.Children.Add(bar);

        // ---- 内容区：BLUR 透出比例 = 亮 1/3、暗 1/8 ----
        // 透明度指「透出多少」，所以叠层不透明度 = 1 - 透出比例。
        // 亮色透 1/3 → 叠 2/3 白；暗色透 1/8 → 叠 7/8 的 #1F1F1F（不是纯黑）。
        var blurShow = isDark ? 1.0 / 8 : 1.0 / 3;
        var coverAlpha = (byte)System.Math.Round(255 * (1.0 - blurShow));
        var contentTint = isDark
            ? Windows.UI.Color.FromArgb(coverAlpha, 0x1F, 0x1F, 0x1F)
            : Windows.UI.Color.FromArgb(coverAlpha, 0xFF, 0xFF, 0xFF);
        var content = new Grid { Background = new SolidColorBrush(contentTint) };
        _contentArea = content;
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TextLeft) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var iconBox = new Border
        {
            Width = IconSize,
            Height = IconSize,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(IconLeft, 0, 0, 0),
        };
        var iconImage = new Image
        {
            Width = IconSize,
            Height = IconSize,
            Stretch = Stretch.Uniform,
        };
        iconBox.Child = iconImage;
        // 从 imageres.dll 取真实系统图标，异步解码后填进去
        _ = LoadIconAsync(iconImage);
        content.Children.Add(iconBox);
        var message = new TextBlock
        {
            Text = _messageText,
            FontSize = 14,
            Width = TextWidth,
            MaxWidth = TextWidth,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(message, 1);
        content.Children.Add(message);
        Grid.SetRow(content, 1);
        root.Children.Add(content);

        // ---- 按钮区：右对齐、垂直居中、等间距、右边距统一 ----
        // 用 StackPanel；间距靠「左边距」实现（第一个为 0），这样最后一个按钮
        // 不会多带一个 gap，右边缘只留 SideMargin。Grid 分列在此处 Measure(inf)
        // 下宽度算不准，会把最后一个按钮挤出窗口，故不用。
        var btnStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, SideMargin, 0),
        };
        for (var i = 0; i < _buttons.Length; i++)
        {
            var (label, value) = _buttons[i];
            var btn = new Button
            {
                Content = label,
                Width = BtnW,
                Height = ButtonH,
                Margin = new Thickness(i > 0 ? ButtonGap : 0, 0, 0, 0),
            };
            var captured = value;
            btn.Click += (_, _) => Answer(captured);
            btnStack.Children.Add(btn);
        }
        // 按钮区不透明纯色：暗色 #141414、亮色 #F1F2F3（不透出 Acrylic）
        var buttonTint = isDark
            ? Windows.UI.Color.FromArgb(255, 0x14, 0x14, 0x14)
            : Windows.UI.Color.FromArgb(255, 0xF1, 0xF2, 0xF3);
        var buttonBar = new Grid
        {
            Background = new SolidColorBrush(buttonTint),
        };
        _buttonBar = buttonBar;
        buttonBar.Children.Add(btnStack);
        Grid.SetRow(buttonBar, 2);
        root.Children.Add(buttonBar);

        return root;
    }

    /// <summary>系统主题变化时重刷所有随主题变的配色。</summary>
    private void RefreshTheme()
    {
        var dark = AppTheme.IsDark;
        if (dark == _isDark)
        {
            return;
        }
        _isDark = dark;

        // 外框
        if (_frame is not null)
        {
            _frame.BorderBrush = new SolidColorBrush(AppTheme.FrameBorder);
        }
        // 标题栏背景 + 标题文字
        if (_titleBar is not null)
        {
            _titleBar.Background = new SolidColorBrush(WindowChromeLook.Opaque(dark));
        }
        if (_titleTextElement is not null)
        {
            _titleTextElement.Foreground = new SolidColorBrush(WindowChromeLook.Glyph(dark));
        }
        // 关闭按钮前景（悬停回调读的是 _isDark，已实时）
        if (_closeFgBrush is not null)
        {
            _closeFgBrush.Color = WindowChromeLook.Glyph(dark);
        }
        // 内容区 blur 叠色
        if (_contentArea is not null)
        {
            var blurShow = dark ? 1.0 / 8 : 1.0 / 3;
            var coverAlpha = (byte)System.Math.Round(255 * (1.0 - blurShow));
            var tint = dark
                ? Windows.UI.Color.FromArgb(coverAlpha, 0x1F, 0x1F, 0x1F)
                : Windows.UI.Color.FromArgb(coverAlpha, 0xFF, 0xFF, 0xFF);
            _contentArea.Background = new SolidColorBrush(tint);
        }
        // 按钮区纯色
        if (_buttonBar is not null)
        {
            var tint = dark
                ? Windows.UI.Color.FromArgb(255, 0x14, 0x14, 0x14)
                : Windows.UI.Color.FromArgb(255, 0xF1, 0xF2, 0xF3);
            _buttonBar.Background = new SolidColorBrush(tint);
        }

        HostLog.Write($"[msgbox] 跟随系统切换 -> {(dark ? "dark" : "light")}");
    }

    private async Task LoadIconAsync(Image target)
    {
        try
        {
            target.Source = await WindowIcon.LoadMessageBoxIconAsync(_icon, (int)IconSize);
        }
        catch (Exception ex)
        {
            HostLog.Write($"[msgbox] 加载系统图标失败: {ex.Message}");
        }
    }

    private static (string Label, string Value)[] ButtonsFor(string buttons, string cancel)
    {
        var ok = ("确定", "ok");
        var cancelBtn = ("取消", cancel);
        return buttons switch
        {
            "okcancel" => new[] { ok, cancelBtn },
            "yesno" => new[] { ("是", "yes"), ("否", "no") },
            "yesnocancel" => new[] { ("是", "yes"), ("否", "no"), cancelBtn },
            _ => new[] { ok },
        };
    }

    /// <summary>宽高按内容自适应：文字决定高度，按钮数量决定最小宽度。</summary>
    private void FitSize(Grid root)
    {
        root.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = root.DesiredSize;
        var needW = Math.Max(MinWidth, Math.Ceiling(desired.Width) + 2);
        var needH = Math.Max(TitleH + ContentMinH + ButtonBarH, Math.Ceiling(desired.Height) + 2);
        AppWindow.Resize(new SizeInt32((int)needW, (int)needH));
        CenterOnScreen();
    }

    private void Answer(string value)
    {
        if (_answered) return;
        _answered = true;
        Answered?.Invoke(value);
        Close();
    }

    private void CenterOnScreen()
    {
        try
        {
            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            var size = AppWindow.Size;
            AppWindow.Move(new PointInt32(
                work.X + (work.Width - size.Width) / 2,
                work.Y + (work.Height - size.Height) / 2));
        }
        catch { }
    }
}
