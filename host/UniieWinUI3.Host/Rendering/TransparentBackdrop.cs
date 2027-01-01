using Windows.UI.Composition;

namespace UniieWinUI3.Host.Rendering;

internal sealed class TransparentBackdrop : WinUIEx.CompositionBrushBackdrop
{
    protected override CompositionBrush CreateBrush(Compositor compositor)
    {
        return compositor.CreateColorBrush(
            Windows.UI.Color.FromArgb(0, 255, 255, 255));
    }
}
