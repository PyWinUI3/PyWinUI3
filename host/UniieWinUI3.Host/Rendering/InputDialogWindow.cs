using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// WinUI 3 自绘输入对话框。骨架与 <see cref="MessageBoxWindow"/> 完全一致
/// （标题栏配色/圆角/拖动、Acrylic 内容区、右对齐按钮区、主题跟随），
/// 只把「图标 + 文字」换成输入框：内容区是单个 TextBox，初始值由调用方给出。
/// </summary>
internal sealed class InputDialogWindow : Window
{
    private const double TitleH = 32;
    private const double CloseW = 46;
    private const double ContentH = 90;
    private const double ButtonBarH = 64;
    private const double BtnW = 88;
    private const double ButtonH = 32;
    private const double ButtonGap = 10;
    private const double SideMargin = 24;
    private const double InputHeight = 34;
    private const double MinWidth = 360;

    private readonly string _valueOnClose;
    private readonly string _titleText;
    private readonly string _initialText;
    private readonly (string Label, string Value)[] _buttons;
    private readonly TextBox _input;
    private bool _answered;
    private bool _dragging;
    private bool _isDark;

    private Border? _frame;
    private Border? _titleBar;
    private TextBlock? _titleTextElement;
    private SolidColorBrush? _closeFgBrush;
    private Grid? _contentArea;
    private Grid? _buttonBar;
    private Windows.UI.ViewManagement.UISettings? _uiSettings;

    public event Action<bool, string>? Answered;

    public InputDialogWindow(string title, string text, string buttons, string cancelValue)
    {
        _valueOnClose = cancelValue;
        _titleText = title;
        _initialText = text;
        _buttons = ButtonsFor(buttons, cancelValue);
        Title = title;
        _input = new TextBox
        {
            Text = _initialText,
            Height = InputHeight,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(SideMargin, 0, SideMargin, 0),
        };

        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
                presenter.IsResizable = false;
                presenter.IsMinimizable = false;
                presenter.IsMaximizable = false;
            }
            AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        }
        catch { }

        SystemBackdrop = new DesktopAcrylicBackdrop();

        _isDark = AppTheme.IsDark;
        var root = BuildBody();
        _frame = new Border
        {
            BorderBrush = new SolidColorBrush(AppTheme.FrameBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(WindowChromeLook.CornerRadius(false)),
            Child = root,
        };
        Content = _frame;
        AppWindow.Resize(new SizeInt32((int)MinWidth, (int)(TitleH + ContentH + ButtonBarH)));
        CenterOnScreen();

        _input.Loaded += (_, _) =>
        {
            _input.Focus(FocusState.Programmatic);
            _input.SelectAll();
        };
        // 回车 = 确定，Esc = 取消；与系统输入框习惯一致
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                Answer(true, _input.Text);
                e.Handled = true;
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                Answer(false, "");
                e.Handled = true;
            }
        };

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
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ContentH) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ButtonBarH) });

        // ---- 标题栏：与消息框同款 ----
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
        var closeGlyph = new FontIcon
        {
            Glyph = "\uE8BB",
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
            Answer(false, "");
        };
        Grid.SetColumn(close, 1);
        inner.Children.Add(close);
        bar.Child = inner;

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

        // ---- 内容区：只有输入框 ----
        var blurShow = isDark ? 1.0 / 8 : 1.0 / 3;
        var coverAlpha = (byte)System.Math.Round(255 * (1.0 - blurShow));
        var contentTint = isDark
            ? Windows.UI.Color.FromArgb(coverAlpha, 0x1F, 0x1F, 0x1F)
            : Windows.UI.Color.FromArgb(coverAlpha, 0xFF, 0xFF, 0xFF);
        var content = new Grid { Background = new SolidColorBrush(contentTint) };
        _contentArea = content;
        content.Children.Add(_input);
        Grid.SetRow(content, 1);
        root.Children.Add(content);

        // ---- 按钮区：与消息框同款 ----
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
            btn.Click += (_, _) =>
                Answer(captured == "ok", captured == "ok" ? _input.Text : "");
            btnStack.Children.Add(btn);
        }
        var buttonTint = isDark
            ? Windows.UI.Color.FromArgb(255, 0x14, 0x14, 0x14)
            : Windows.UI.Color.FromArgb(255, 0xF1, 0xF2, 0xF3);
        var buttonBar = new Grid { Background = new SolidColorBrush(buttonTint) };
        _buttonBar = buttonBar;
        buttonBar.Children.Add(btnStack);
        Grid.SetRow(buttonBar, 2);
        root.Children.Add(buttonBar);

        return root;
    }

    private void RefreshTheme()
    {
        var dark = AppTheme.IsDark;
        if (dark == _isDark) return;
        _isDark = dark;

        if (_frame is not null)
            _frame.BorderBrush = new SolidColorBrush(AppTheme.FrameBorder);
        if (_titleBar is not null)
            _titleBar.Background = new SolidColorBrush(WindowChromeLook.Opaque(dark));
        if (_titleTextElement is not null)
            _titleTextElement.Foreground = new SolidColorBrush(WindowChromeLook.Glyph(dark));
        if (_closeFgBrush is not null)
            _closeFgBrush.Color = WindowChromeLook.Glyph(dark);
        if (_contentArea is not null)
        {
            var blurShow = dark ? 1.0 / 8 : 1.0 / 3;
            var coverAlpha = (byte)System.Math.Round(255 * (1.0 - blurShow));
            var tint = dark
                ? Windows.UI.Color.FromArgb(coverAlpha, 0x1F, 0x1F, 0x1F)
                : Windows.UI.Color.FromArgb(coverAlpha, 0xFF, 0xFF, 0xFF);
            _contentArea.Background = new SolidColorBrush(tint);
        }
        if (_buttonBar is not null)
        {
            var tint = dark
                ? Windows.UI.Color.FromArgb(255, 0x14, 0x14, 0x14)
                : Windows.UI.Color.FromArgb(255, 0xF1, 0xF2, 0xF3);
            _buttonBar.Background = new SolidColorBrush(tint);
        }
    }

    private static (string Label, string Value)[] ButtonsFor(string buttons, string cancel)
    {
        var ok = ("确定", "ok");
        return buttons switch
        {
            "okcancel" => new[] { ok, ("取消", cancel) },
            _ => new[] { ok },
        };
    }

    private void Answer(bool ok, string value)
    {
        if (_answered) return;
        _answered = true;
        Answered?.Invoke(ok, value);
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
