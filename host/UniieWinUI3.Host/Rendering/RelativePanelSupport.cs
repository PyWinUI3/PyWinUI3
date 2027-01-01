using System.Text.Json.Nodes;
using UniieWinUI3.Host;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace UniieWinUI3.Host.Rendering;

internal static class RelativePanelSupport
{
    public static bool IsKey(string key) => key is
        "alignLeftWithPanel" or "alignRightWithPanel" or
        "alignTopWithPanel" or "alignBottomWithPanel" or
        "alignHorizontalCenterWithPanel" or "alignVerticalCenterWithPanel" or
        "alignLeftWith" or "alignRightWith" or
        "alignTopWith" or "alignBottomWith" or
        "alignHorizontalCenterWith" or "alignVerticalCenterWith" or
        "above" or "below" or "leftOf" or "rightOf";

    public static bool IsRefKey(string key) => key is
        "alignLeftWith" or "alignRightWith" or
        "alignTopWith" or "alignBottomWith" or
        "alignHorizontalCenterWith" or "alignVerticalCenterWith" or
        "above" or "below" or "leftOf" or "rightOf";

    public static void ApplyBool(
        FrameworkElement element, string key, JsonNode? value, Action<string> warn)
    {
        var b = ValueParsers.AsBool(value);
        if (b is null)
        {
            warn(L.Fmt("RelativePanel 属性 \"{0}\" 需要布尔值", key));
            return;
        }

        switch (key)
        {
            case "alignLeftWithPanel":
                RelativePanel.SetAlignLeftWithPanel(element, b.Value);
                break;
            case "alignRightWithPanel":
                RelativePanel.SetAlignRightWithPanel(element, b.Value);
                break;
            case "alignTopWithPanel":
                RelativePanel.SetAlignTopWithPanel(element, b.Value);
                break;
            case "alignBottomWithPanel":
                RelativePanel.SetAlignBottomWithPanel(element, b.Value);
                break;
            case "alignHorizontalCenterWithPanel":
                RelativePanel.SetAlignHorizontalCenterWithPanel(element, b.Value);
                break;
            case "alignVerticalCenterWithPanel":
                RelativePanel.SetAlignVerticalCenterWithPanel(element, b.Value);
                break;
        }
    }

    public static void ApplyRef(
        FrameworkElement element, string key, FrameworkElement target)
    {
        switch (key)
        {
            case "alignLeftWith":
                RelativePanel.SetAlignLeftWith(element, target);
                break;
            case "alignRightWith":
                RelativePanel.SetAlignRightWith(element, target);
                break;
            case "alignTopWith":
                RelativePanel.SetAlignTopWith(element, target);
                break;
            case "alignBottomWith":
                RelativePanel.SetAlignBottomWith(element, target);
                break;
            case "alignHorizontalCenterWith":
                RelativePanel.SetAlignHorizontalCenterWith(element, target);
                break;
            case "alignVerticalCenterWith":
                RelativePanel.SetAlignVerticalCenterWith(element, target);
                break;
            case "above":
                RelativePanel.SetAbove(element, target);
                break;
            case "below":
                RelativePanel.SetBelow(element, target);
                break;
            case "leftOf":
                RelativePanel.SetLeftOf(element, target);
                break;
            case "rightOf":
                RelativePanel.SetRightOf(element, target);
                break;
        }
    }

    public static void ResetOne(FrameworkElement element, string key)
    {
        var property = key switch
        {
            "alignLeftWithPanel" => RelativePanel.AlignLeftWithPanelProperty,
            "alignRightWithPanel" => RelativePanel.AlignRightWithPanelProperty,
            "alignTopWithPanel" => RelativePanel.AlignTopWithPanelProperty,
            "alignBottomWithPanel" => RelativePanel.AlignBottomWithPanelProperty,
            "alignHorizontalCenterWithPanel" => RelativePanel.AlignHorizontalCenterWithPanelProperty,
            "alignVerticalCenterWithPanel" => RelativePanel.AlignVerticalCenterWithPanelProperty,
            "alignLeftWith" => RelativePanel.AlignLeftWithProperty,
            "alignRightWith" => RelativePanel.AlignRightWithProperty,
            "alignTopWith" => RelativePanel.AlignTopWithProperty,
            "alignBottomWith" => RelativePanel.AlignBottomWithProperty,
            "alignHorizontalCenterWith" => RelativePanel.AlignHorizontalCenterWithProperty,
            "alignVerticalCenterWith" => RelativePanel.AlignVerticalCenterWithProperty,
            "above" => RelativePanel.AboveProperty,
            "below" => RelativePanel.BelowProperty,
            "leftOf" => RelativePanel.LeftOfProperty,
            "rightOf" => RelativePanel.RightOfProperty,
            _ => null,
        };

        if (property is not null)
        {
            try { element.ClearValue(property); }
            catch { }
        }
    }
}
