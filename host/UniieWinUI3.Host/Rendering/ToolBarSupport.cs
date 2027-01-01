using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace UniieWinUI3.Host.Rendering;

internal sealed class ToolBarStrip : CommandBar
{
    public event Action<string, JsonObject>? ItemInvoked;

    internal void Raise(string eventName, JsonObject data) => ItemInvoked?.Invoke(eventName, data);
}

internal static class ToolBarSupport
{
    public static ToolBarStrip Create() => new()
    {
        DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
    };

    public static void ApplyItems(
        ToolBarStrip bar,
        JsonArray array,
        Action<string> warn)
    {
        bar.PrimaryCommands.Clear();

        for (var index = 0; index < array.Count; index++)
        {
            var node = array[index];
            if (node is not JsonObject item)
            {
                AddButton(bar, index, ValueParsers.AsString(node) ?? "", null, null,
                    false, false, false, warn);
                continue;
            }

            if (ValueParsers.AsBool(item["separator"]) == true)
            {
                bar.PrimaryCommands.Add(new AppBarSeparator());
                continue;
            }

            var label = ValueParsers.AsString(item["label"])
                ?? ValueParsers.AsString(item["text"])
                ?? "";
            var key = ValueParsers.AsString(item["key"]);
            var icon = ValueParsers.AsString(item["glyph"])
                ?? ValueParsers.AsString(item["icon"]);
            var toggle = ValueParsers.AsBool(item["toggle"]) == true;
            var isChecked = ValueParsers.AsBool(item["checked"]) == true;
            var disabled = ValueParsers.AsBool(item["disabled"]) == true
                || ValueParsers.AsBool(item["enabled"]) == false;

            AddButton(bar, index, label, key, icon, toggle, isChecked, disabled, warn);
        }
    }

    private static void AddButton(
        ToolBarStrip bar,
        int index,
        string label,
        string? key,
        string? icon,
        bool toggle,
        bool isChecked,
        bool disabled,
        Action<string> warn)
    {
        AppBarButton button;
        if (toggle)
        {
            var toggleButton = new AppBarToggleButton
            {
                Label = label,
                IsChecked = isChecked,
                IsEnabled = !disabled,
            };
            if (!string.IsNullOrWhiteSpace(icon))
            {
                toggleButton.Icon = IconResolver.ResolveElement(icon, warn);
            }

            toggleButton.Checked += (_, _) => Invoke(bar, index, label, key, true, "change");
            toggleButton.Unchecked += (_, _) => Invoke(bar, index, label, key, false, "change");
            toggleButton.Click += (_, _) => Invoke(bar, index, label, key, toggleButton.IsChecked, "click");
            bar.PrimaryCommands.Add(toggleButton);
            return;
        }

        button = new AppBarButton
        {
            Label = label,
            IsEnabled = !disabled,
        };
        if (!string.IsNullOrWhiteSpace(icon))
        {
            button.Icon = IconResolver.ResolveElement(icon, warn);
        }
        button.Click += (_, _) => Invoke(bar, index, label, key, null, "click");
        bar.PrimaryCommands.Add(button);
    }

    private static void Invoke(
        ToolBarStrip bar,
        int index,
        string label,
        string? key,
        bool? isChecked,
        string eventName)
    {
        var data = new JsonObject
        {
            ["index"] = index,
            ["label"] = label,
        };
        if (key is not null)
        {
            data["key"] = key;
        }
        if (isChecked is not null)
        {
            data["checked"] = isChecked.Value;
        }
        bar.Raise(eventName, data);
    }
}
