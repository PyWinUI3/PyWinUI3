using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 自绘过滤菜单，替代 WinUI.TableView 那个写死 250×300 的过滤弹出层。
///
/// 弹出时按窗口可用高度动态设置列表 MaxHeight：窗口矮，菜单跟着缩，
/// 列表自身滚动——解决菜单顶出屏幕又没法滚的问题。
/// </summary>
internal static class CustomFilterFlyout
{
    public static Flyout Create(CustomTableView.Column column, CustomTableView owner)
    {
        var search = new TextBox
        {
            PlaceholderText = "搜索筛选值",
            Margin = new Thickness(8, 8, 8, 4),
        };

        var selectAll = new CheckBox
        {
            Content = "全选",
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

        var ok = new Button { Content = "确定", Width = 72, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", Width = 72 };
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

        // 每次弹出：按当前窗口高度重算列表上限，并把该列所有值填进列表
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
                    Content = string.IsNullOrEmpty(value) ? "(空)" : value,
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
