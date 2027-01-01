using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace UniieWinUI3.Host.Rendering;

internal sealed class CustomColorPicker : UserControl
{
    private readonly Border _swatch;
    private readonly TextBlock _label;
    private Color _color = Colors.White;
    private ColorDialogWindow? _dialog;

    public CustomColorPicker()
    {
        _swatch = new Border
        {
            Width = 64,
            Height = 32,
            CornerRadius = new CornerRadius(3),
            BorderBrush = new SolidColorBrush(Colors.Gray),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(_color),
        };

        _label = new TextBlock
        {
            Text = "#FFFFFFFF",
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Consolas"),
            Margin = new Thickness(8, 0, 0, 0),
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_swatch);
        row.Children.Add(_label);

        Content = row;
        // 整个控件可点，点哪里都弹窗，扩大命中区域
        IsTabStop = true;
        PointerPressed += OnSwatchPressed;
        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter
                || e.Key == Windows.System.VirtualKey.Space)
            {
                OpenDialog();
            }
        };
    }

    public delegate void ColorChangedHandler(Color color);

    public event ColorChangedHandler? ColorChanged;

    public Color Color
    {
        get => _color;
        set
        {
            if (_color.A == value.A && _color.R == value.R
                && _color.G == value.G && _color.B == value.B)
            {
                return;
            }

            _color = value;
            RefreshVisual();
        }
    }

    private void OnSwatchPressed(object sender, PointerRoutedEventArgs e) => OpenDialog();

    private void OpenDialog()
    {
        // 同一时刻只开一个编辑窗
        if (_dialog is not null)
        {
            return;
        }

        var dialog = new ColorDialogWindow(_color, ApplyPickedColor);
        // 无论确定、取消还是点 ×，窗口关闭后都要清掉引用，
        dialog.Closed += () => _dialog = null;
        _dialog = dialog;
        dialog.Show();
    }

    private void ApplyPickedColor(Color color)
    {
        _dialog = null;
        if (_color.A == color.A && _color.R == color.R
            && _color.G == color.G && _color.B == color.B)
        {
            return;
        }

        _color = color;
        RefreshVisual();
        ColorChanged?.Invoke(color);
    }

    private void RefreshVisual()
    {
        _swatch.Background = new SolidColorBrush(_color);
        _label.Text = $"#{_color.A:X2}{_color.R:X2}{_color.G:X2}{_color.B:X2}";
    }
}
