using Windows.UI.Composition;

namespace UniieWinUI3.Host.Rendering;

internal sealed class TransparentBackdrop : WinUIEx.CompositionBrushBackdrop
{
    protected override CompositionBrush CreateBrush(Compositor compositor)
    {
        // RGB 取白、alpha 取 0：alpha=0 才是「不画」。
        return compositor.CreateColorBrush(
            Windows.UI.Color.FromArgb(0, 255, 255, 255));
    }
}
