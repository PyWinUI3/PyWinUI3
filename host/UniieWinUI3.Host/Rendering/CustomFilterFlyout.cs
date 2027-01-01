using Microsoft.UI.Xaml;
using UniieWinUI3.Host;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace UniieWinUI3.Host.Rendering;

internal static class CustomFilterFlyout
{
    public static Flyout Create(CustomTableView.Column column, CustomTableView owner)
    {
        var search = new TextBox
        {
            PlaceholderText = L.Get("搜索筛选值"),
            Margin = new Thickness(8, 8, 8, 4),
        };

        var selectAll = new CheckBox
        {
            Content = L.Get("全选"),
            Margin = new Thickness(8, 0, 8, 4),
        };

        var list = new StackPanel();
        var scroller = new ScrollViewer
        {
            Content = list,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(8, 0, 8, 4),
        };

        var ok = new Button { Content = L.Get("确定"), Width = 72, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = L.Get("取消"), Width = 72 };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 4, 8, 4),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel();
        panel.Children.Add(search);
        panel.Children.Add(selectAll);
        panel.Children.Add(scroller);
        panel.Children.Add(buttons);

        var flyout = new Flyout
        {
            Content = panel,
            Placement = FlyoutPlacementMode.Bottom,
        };

        flyout.Opening += (_, _) =>
        {
            var windowHeight = owner.XamlRoot?.Size.Height ?? 600;
            scroller.MaxHeight = System.Math.Max(120, windowHeight - 220);

            list.Children.Clear();
            var allowed = owner.GetFilter(column.Key);
            var values = owner.DistinctValues(column.Key);
            foreach (var value in values)
            {
                var box = new CheckBox
                {
                    Content = string.IsNullOrEmpty(value) ? L.Get("(空)") : value,
                    IsChecked = allowed is null || allowed.Contains(value),
                    Tag = value,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                list.Children.Add(box);
            }

            selectAll.IsChecked = allowed is null;
            search.Text = "";
        };

        // 搜索：按输入过滤已填充的复选框
        search.TextChanged += (_, _) =>
        {
            var query = search.Text ?? "";
            foreach (var child in list.Children)
            {
                if (child is CheckBox box)
                {
                    var text = box.Tag as string ?? "";
                    box.Visibility = text.Contains(query, System.StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            }
        };

        // 全选：切换所有可见复选框
        selectAll.Click += (_, _) =>
        {
            var check = selectAll.IsChecked == true;
            foreach (var child in list.Children)
            {
                if (child is CheckBox box)
                {
                    box.IsChecked = check;
                }
            }
        };

        // 确定：收集勾选值，交回表格应用过滤
        ok.Click += (_, _) =>
        {
            var selected = new HashSet<string>();
            var allChecked = true;
            foreach (var child in list.Children)
            {
                if (child is CheckBox box && box.IsChecked == true)
                {
                    selected.Add(box.Tag as string ?? "");
                }
                else if (child is CheckBox)
                {
                    allChecked = false;
                }
            }
            owner.SetFilter(column.Key, allChecked ? null : selected);
            flyout.Hide();
        };

        cancel.Click += (_, _) => flyout.Hide();

        return flyout;
    }
}
