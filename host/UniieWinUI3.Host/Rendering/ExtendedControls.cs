using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace UniieWinUI3.Host.Rendering;

internal static class ExtendedControls
{
    public static void RegisterBuiltins(Action<string, ControlRegistry.Factory> register)
    {
        // ---------------- 表单输入 ----------------
        // NumberBox 会被量成 0 宽，反而什么都不显示。
        register("NumberBox", (_, _, _) => new NumberBox
        {
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            MinWidth = 160,
        });

        register("PasswordBox", (_, _, _) => new PasswordBox());
        register("RichTextBlock", (_, _, _) => new RichTextBlock { TextWrapping = TextWrapping.Wrap });

        // ---------------- 画布与图元 ----------------
        // 同名双逻辑：按有没有 shapes 分两条渲染路径。
        // - 没有 shapes：XAML Panel，子图元用 left/top 定位、能逐个绑事件
        ControlRegistry.Factory canvasFactory = (_, props, _) =>
            props?["shapes"] is JsonArray
                ? Canvas2DSupport.Create()
                : new Canvas { Clip = null };
        register("Canvas", canvasFactory);
        register("Canvas2D", canvasFactory);

        register("VMPlace", (_, _, _) => new VmPlacePanel());

        register("Svg", (_, _, _) => SvgSupport.Create());

        // D3D11 三维视口：真 GPU 管线，有深度缓冲与着色器
        register("Viewport3D", (_, _, _) => Viewport3DSupport.Create());

        register("Rect", (_, _, _) => new Rectangle { StrokeThickness = 1 });
        register("Ellipse", (_, _, _) => new Ellipse { StrokeThickness = 1 });
        register("Line", (_, _, _) => new Line { StrokeThickness = 1 });
        register("Path", (_, _, _) => new XamlPath { StrokeThickness = 1 });
        register("Polygon", (_, _, _) => new Polygon { StrokeThickness = 1 });
        register("Polyline", (_, _, _) => new Polyline { StrokeThickness = 1 });

        register("RichEditBox", (_, _, _) => new RichEditBox());
        register("Icon", (_, _, _) => new FontIcon { FontSize = 16 });

        register("AutoSuggestBox", (_, _, _) => new AutoSuggestBox());
        register("DatePicker", (_, _, _) => new DatePicker());
        register("TimePicker", (_, _, _) => new TimePicker());
        register("CalendarDatePicker", (_, _, _) => new CalendarDatePicker());
        register("CalendarView", (_, _, _) => new CalendarView { SelectionMode = CalendarViewSelectionMode.Single });
        register("RatingControl", (_, _, _) => new RatingControl());
        // 自绘调色框：原生 ColorPicker 窄宽度会挤成一条线、外观随主题/DPI 漂移
        register("ColorPicker", (_, _, _) => new CustomColorPicker());
        register("DropDownButton", (_, _, _) => new DropDownButton { Content = "选择" });
        register("ToggleSplitButton", (_, _, _) => new ToggleSplitButton { Content = "选项" });
        register("PersonPicture", (_, _, _) => new PersonPicture { Width = 64, Height = 64 });

        // ---------------- 数据 / 导航 ----------------
        // 自绘表格：列头排序 / 拖拽调宽 / 自绘过滤菜单（高度随窗口）
        register("DataGrid", (_, _, _) => new CustomTableView());
        register("GridView", (_, _, _) => new GridView
        {
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.Single,
        });
        register("FlipView", (_, _, _) => new FlipView());
        register("Pivot", (_, _, _) => new Pivot());

        // 两类子元素都是真正的 TabViewItem，区别只在关闭与拖动：
        // - PinnedTab：不可关、拖动取消、每次拖完把固定的挪回最前
        // - TabPage：可关闭、可拖动重排
        register("TabView", (_, _, _) =>
        {
            var tabs = new TabView
            {
                IsAddTabButtonVisible = false,
                CanReorderTabs = true,
            };
            tabs.TabDragStarting += (_, e) =>
            {
                if (IsPinnedTab(e.Tab))
                {
                    e.Cancel = true;
                }
            };
            tabs.TabDragCompleted += (_, _) => NormalizePinnedTabs(tabs);
            // 标签条内部重排走模板里的 ListView，上面两个事件只在「拖出标签条」时触发
            tabs.Loaded += (_, _) => HookReorder(tabs);
            return tabs;
        });

        register("PinnedTab", (_, _, _) =>
        {
            var pinned = new TabViewItem
            {
                IsClosable = false,
                CanDrag = false,
                Tag = PinnedTabTag,
                Content = new StackPanel { Orientation = Orientation.Vertical },
            };
            // 条内重排没有可 Cancel 的事件；按下时临时关掉 CanReorderTabs
            pinned.PointerPressed += (_, _) =>
            {
                if (FindAncestor<TabView>(pinned) is { } owner)
                {
                    owner.CanReorderTabs = false;
                }
                ScheduleReorderRestore(pinned);
            };
            pinned.PointerReleased += (_, _) => RestoreReorder(pinned);
            pinned.PointerCaptureLost += (_, _) => RestoreReorder(pinned);
            pinned.PointerCanceled += (_, _) => RestoreReorder(pinned);
            return pinned;
        });

        // 内层 StackPanel 让 TabPage 能像 Column 一样直接放子控件
        register("TabPage", (_, _, _) => new TabViewItem
        {
            IsClosable = true,
            Tag = "tab-page",
            Content = new StackPanel { Orientation = Orientation.Vertical },
        });

        register("TreeView", (_, _, _) => new TreeView());
        register("NavigationView", (_, _, _) => new NavigationView
        {
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            Content = new StackPanel { Orientation = Orientation.Vertical },
        });
        register("MenuBar", (_, _, _) => new MenuBar());
        register("CommandBar", (_, _, _) => new CommandBar());
        register("ToolBar", (_, _, _) => ToolBarSupport.Create());
        register("BreadcrumbBar", (_, _, _) => new BreadcrumbBar());
        register("ItemsView", (_, _, _) => new ItemsView());
        register("RadioButtons", (_, _, _) => new RadioButtons());
        register("SelectorBar", (_, _, _) => new SelectorBar());

        // ---------------- 信息 / 容器 ----------------
        register("InfoBar", (_, _, _) => new InfoBar { IsOpen = true, IsClosable = false });
        register("Expander", (_, _, _) => new Expander
        {
            Content = new StackPanel { Orientation = Orientation.Vertical },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
        register("BorderBox", (_, _, _) => new Border
        {
            Child = new StackPanel { Orientation = Orientation.Vertical },
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
        register("Viewbox", (_, _, _) => new Viewbox
        {
            Child = new StackPanel { Orientation = Orientation.Vertical },
            Stretch = Stretch.Uniform,
        });
        register("RelativePanel", (_, _, _) => new RelativePanel());
        register("TwoPaneView", (_, _, _) => new TwoPaneView
        {
            Pane1 = new StackPanel { Orientation = Orientation.Vertical },
        });
        register("RefreshContainer", (_, _, _) => new RefreshContainer
        {
            Content = new StackPanel { Orientation = Orientation.Vertical },
        });
    }

    public static bool IsContainerType(string type) => type is
        "BorderBox" or "Viewbox" or "RelativePanel" or "Expander" or
        "TwoPaneView" or "RefreshContainer" or "NavigationView";

    public const string PinnedTabTag = "pinned-tab";

    private const string ReorderHookedTag = "tab-reorder-hooked";

    private sealed class PinnedState
    {
        public readonly List<TabViewItem> Order = new();
    }

    private static readonly ConditionalWeakTable<TabView, PinnedState> PinnedStates = new();

    public static void RegisterPinned(TabView tabs, TabViewItem tab)
    {
        var state = PinnedStates.GetOrCreateValue(tabs);
        if (!state.Order.Contains(tab))
        {
            state.Order.Add(tab);
        }
    }

    public static void UnregisterPinned(TabView tabs, TabViewItem tab)
    {
        if (PinnedStates.TryGetValue(tabs, out var state))
        {
            state.Order.Remove(tab);
        }
    }

    private static void HookReorder(TabView tabs)
    {
        if (tabs.Tag as string == ReorderHookedTag)
        {
            return;
        }

        if (FindDescendant<ListView>(tabs) is not { } list)
        {
            return;
        }

        tabs.Tag = ReorderHookedTag;
        HostLog.Write("[tabs] reorder hooked on internal ListView");

        // TabView 会在容器准备阶段把 TabViewItem.CanDrag 置回 true，
        list.ContainerContentChanging += (_, e) =>
        {
            if (e.InRecycleQueue)
            {
                return;
            }

            if (e.Item is TabViewItem tab && IsPinnedTab(tab)
                && e.ItemContainer is UIElement container)
            {
                container.CanDrag = false;
            }
        };

        void LockPinnedContainers()
        {
            foreach (var item in tabs.TabItems)
            {
                if (IsPinnedTab(item) && list.ContainerFromItem(item) is UIElement container)
                {
                    container.CanDrag = false;
                }
            }
        }

        LockPinnedContainers();
        _ = tabs.DispatcherQueue.TryEnqueue(LockPinnedContainers);

        list.DragItemsStarting += (_, e) =>
        {
            foreach (var item in e.Items)
            {
                if (IsPinnedTab(item))
                {
                    e.Cancel = true;
                    return;
                }
            }
        };

        list.DragItemsCompleted += (_, _) =>
        {
            _ = tabs.DispatcherQueue.TryEnqueue(() => NormalizePinnedTabs(tabs));
        };

        // 兜底：不管顺序是被拖动、键盘还是别的途径改的，只要 TabItems 变了
        // 就归位一次。Normalize 是幂等的（位置对了就不动），不会自激循环。
        tabs.TabItemsChanged += (_, _) =>
        {
            _ = tabs.DispatcherQueue.TryEnqueue(() => NormalizePinnedTabs(tabs));
        };
    }

    private static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(node);
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private static void ScheduleReorderRestore(TabViewItem pinned)
    {
        // 松手事件偶尔会丢（拖到别的窗口、指针取消），加个短定时兜底，
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RestoreReorder(pinned);
        };
        timer.Start();
    }

    private static void RestoreReorder(TabViewItem pinned)
    {
        if (FindAncestor<TabView>(pinned) is { } owner && !owner.CanReorderTabs)
        {
            owner.DispatcherQueue.TryEnqueue(() => owner.CanReorderTabs = true);
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is T match)
                {
                    return match;
                }

                queue.Enqueue(child);
            }
        }

        return null;
    }

    public static void SetTabHeader(TabViewItem tab, string text)
    {
        if (tab.Header is TextBlock existing)
        {
            existing.Text = text;
            return;
        }

        tab.Header = new TextBlock
        {
            Text = text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static string TabHeaderText(TabViewItem tab) =>
        tab.Header is TextBlock block ? block.Text : tab.Header?.ToString() ?? "";

    public static bool IsPinnedTab(object? item) =>
        item is TabViewItem tab && (tab.Tag as string) == PinnedTabTag;

    private static void NormalizePinnedTabs(TabView tabs)
    {
        var pinned = new List<TabViewItem>();
        foreach (var item in tabs.TabItems)
        {
            if (IsPinnedTab(item))
            {
                pinned.Add((TabViewItem)item);
            }
        }

        if (pinned.Count == 0)
        {
            return;
        }

        List<TabViewItem> desired;
        if (PinnedStates.TryGetValue(tabs, out var state))
        {
            desired = state.Order.Where(pinned.Contains).ToList();
            desired.AddRange(pinned.Where(item => !desired.Contains(item)));
        }
        else
        {
            desired = pinned;
        }

        for (var target = 0; target < desired.Count; target++)
        {
            var current = tabs.TabItems.IndexOf(desired[target]);
            if (current < 0 || current == target)
            {
                continue;
            }

            tabs.TabItems.RemoveAt(current);
            tabs.TabItems.Insert(target, desired[target]);
        }
    }
}
