using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// <see cref="RelativePanel"/> 的 16 个附加属性：WinUI 相对定位的完整协议面。
///
/// 分两类：
/// - 6 个「与面板对齐」布尔开关（Align*WithPanel），应用属性时即可直接设置；
/// - 10 个「相对兄弟节点」引用（Above / Below / LeftOf / RightOf / Align*With），
///   值是另一个节点的 id。它们必须在父子关系组装完成后才能解析：
///   一方面目标节点可能还没创建，另一方面 WinUI 要求引用对象和自己同属一个
///   RelativePanel，在挂载中途设置会炸。所以由 FormRenderer 收集待解析引用，
///   在树组装完成后统一 <c>ResolveRelativeRefs</c>。
///
/// 属性名是 camelCase，与 protocol.md 第 3.5 节一一对应。
/// </summary>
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

    /// <summary>设置 6 个布尔型附加属性。值非布尔时告警并跳过。</summary>
    public static void ApplyBool(
        FrameworkElement element, string key, JsonNode? value, Action<string> warn)
    {
        var b = ValueParsers.AsBool(value);
        if (b is null)
        {
            warn($"RelativePanel 属性 \"{key}\" 需要布尔值");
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

    /// <summary>
    /// 设置 10 个引用型附加属性。同父校验由 FormRenderer 按协议父子表完成——
    /// WinUI 在元素尚未加载进 VisualTree 时 FrameworkElement.Parent 可能为 null，
    /// 不能拿它判断亲缘关系。
    /// </summary>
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

    /// <summary>样式表热更新时清回默认值，不猜默认值。</summary>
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
