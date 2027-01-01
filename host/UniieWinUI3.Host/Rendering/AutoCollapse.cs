using System.Diagnostics;
using UniieWinUI3.Host;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace UniieWinUI3.Host.Rendering;

internal static class AutoCollapse
{
    private const double AnimDurationMs = 320.0;
    private const int AnimSteps = 100;

    private const double AnimDivisor = 15.0;

    private sealed class State
    {
        public double Collapsed = 40;
        public double Expanded;
        public bool Hooked;
        public bool PointerOver;
        public bool Pinned;
        public bool Open;
        public bool HoverExpand = true;
        public bool PinOnSelect = true;

        public int Generation;
        public EventHandler<object>? RenderingHandler;

        public string NodeId = "";
        public Action<string, string, JsonObject?, bool>? Emit;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, State> States = new();

    // 挂载

    public static void Attach(
        FrameworkElement element,
        JsonObject props,
        string nodeId,
        Action<string> warn,
        Action<string, string, JsonObject?, bool> emit)
    {
        var collapsed = ValueParsers.AsDouble(props["collapsedWidth"]) ?? 40;
        var expanded = ValueParsers.AsDouble(props["expandedWidth"])
                       ?? (double.IsNaN(element.Width) ? element.ActualWidth : element.Width);

        if (expanded <= collapsed)
        {
            warn(L.Fmt("autoCollapse 的展开宽度 {0} 必须大于收起宽度 {1}", expanded, collapsed));
            return;
        }

        if (!States.TryGetValue(element, out var state))
        {
            state = new State();
            States.Add(element, state);
        }

        state.Collapsed = collapsed;
        state.Expanded = expanded;
        state.NodeId = nodeId;
        state.Emit = emit;
        state.HoverExpand = ValueParsers.AsBool(props["hoverExpand"]) ?? true;
        state.PinOnSelect = ValueParsers.AsBool(props["pinOnSelect"]) ?? true;

        if (!state.Hooked)
        {
            state.Hooked = true;

            element.AddHandler(
                UIElement.PointerEnteredEvent,
                new PointerEventHandler((_, e) =>
                {
                    if (!IsPointerInside(element, e))
                    {
                        return;
                    }
                    state.PointerOver = true;
                    if (state.HoverExpand)
                    {
                        SetOpen(element, state, true, notify: true);
                    }
                }),
                handledEventsToo: true);

            element.AddHandler(
                UIElement.PointerExitedEvent,
                new PointerEventHandler((_, e) =>
                {
                    if (IsPointerInside(element, e))
                    {
                        return;
                    }
                    state.PointerOver = false;
                    ScheduleCollapse(element, state);
                }),
                handledEventsToo: true);

            // 不再订阅 LostFocus。

            if (element is ListView list)
            {
                list.SelectionChanged += (_, _) =>
                {
                    if (state.PinOnSelect)
                    {
                        state.Pinned = true;
                    }
                };

                // 看起来就成了「左边圆角、右边直边」。
                list.ContainerContentChanging += (_, e) =>
                {
                    if (e.ItemContainer is ListViewItem item)
                    {
                        item.MinWidth = 0;
                    }
                };
                for (var i = 0; i < list.Items.Count; i++)
                {
                    if (list.ContainerFromIndex(i) is ListViewItem item)
                    {
                        item.MinWidth = 0;
                    }
                }
            }
        }

        // 初始状态：open 缺省为「收起」
        var open = ValueParsers.AsBool(props["open"]) ?? false;
        state.Open = open;
        state.Pinned = false;
        element.Width = open ? expanded : collapsed;
        SetCompactItems(element, !open);

        HostLog.Write($"[props] autoCollapse {nodeId}: {collapsed} / {expanded} open={open}");
    }

    // 外部命令

    public static bool SetOpen(FrameworkElement element, bool open)
    {
        if (!States.TryGetValue(element, out var state))
        {
            return false;
        }

        SetOpen(element, state, open, notify: true);
        return true;
    }

    public static bool Release(FrameworkElement element)
    {
        if (!States.TryGetValue(element, out var state))
        {
            return false;
        }

        state.Pinned = false;
        SetOpen(element, state, false, notify: true);
        return true;
    }

    public static bool? IsOpen(FrameworkElement element) =>
        States.TryGetValue(element, out var state) ? state.Open : null;

    public static void Refresh(FrameworkElement element)
    {
        if (States.TryGetValue(element, out var state))
        {
            SetCompactItems(element, !state.Open);
        }
    }

    public static bool IsPinned(FrameworkElement element) =>
        States.TryGetValue(element, out var state) && state.Pinned;

    // 状态机

    private static void SetOpen(
        FrameworkElement element,
        State state,
        bool open,
        bool notify)
    {
        // 状态没变就别重启动画。
        // 动画永远走不完，宽度停在中间。
        if (state.Open == open)
        {
            return;
        }

        state.Open = open;

        if (open)
        {
            // 展开时先放文字，动画过程中标题就是完整的
            SetCompactItems(element, false);
            AnimateWidth(element, state, state.Expanded);
        }
        else
        {
            AnimateWidth(element, state, state.Collapsed, compactAtEnd: true);
        }

        if (notify)
        {
            state.Emit?.Invoke(state.NodeId, "openChanged", new JsonObject
            {
                ["open"] = open,
                ["pinned"] = state.Pinned,
            }, false);
        }
    }

    private static bool IsPointerInside(FrameworkElement element, PointerRoutedEventArgs e)
    {
        try
        {
            var point = e.GetCurrentPoint(element).Position;
            return point.X >= 0
                && point.Y >= 0
                && point.X <= element.ActualWidth
                && point.Y <= element.ActualHeight;
        }
        catch
        {
            return false;
        }
    }

    private static void ScheduleCollapse(FrameworkElement element, State state)
    {
        element.DispatcherQueue.TryEnqueue(() =>
        {
            if (state.PointerOver || state.Pinned || HasFocusWithin(element))
            {
                return;
            }

            SetOpen(element, state, false, notify: true);
        });
    }

    private static bool HasFocusWithin(FrameworkElement element)
    {
        if (element.XamlRoot is null
            || FocusManager.GetFocusedElement(element.XamlRoot) is not DependencyObject focused)
        {
            return false;
        }

        for (var node = focused; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, element))
            {
                return true;
            }
        }

        return false;
    }

    private static void AnimateWidth(
        FrameworkElement element,
        State state,
        double target,
        bool compactAtEnd = false)
    {
        state.Generation++;
        var generation = state.Generation;
        DetachRendering(state);

        var start = double.IsNaN(element.Width) ? element.ActualWidth : element.Width;

        if (Math.Abs(target - start) < 0.5)
        {
            element.Width = target;
            if (compactAtEnd)
            {
                SetCompactItems(element, true);
            }

            return;
        }

        var stepMs = AnimDurationMs / AnimSteps;
        var clock = Stopwatch.StartNew();

        EventHandler<object> handler = (_, _) =>
        {
            if (generation != state.Generation)
            {
                return;
            }

            var elapsed = clock.Elapsed.TotalMilliseconds;
            var n = Math.Min(AnimSteps, elapsed / stepMs);
            var value = n >= AnimSteps
                ? target
                : target - (target - start) * Math.Pow(1.0 - 1.0 / AnimDivisor, n);
            element.Width = Math.Round(value, 1);

            if (n >= AnimSteps)
            {
                element.Width = target;
                if (compactAtEnd)
                {
                    SetCompactItems(element, true);
                }
                DetachRendering(state);
            }
        };

        state.RenderingHandler = handler;
        CompositionTarget.Rendering += handler;
    }

    private static void DetachRendering(State state)
    {
        if (state.RenderingHandler is { } handler)
        {
            CompositionTarget.Rendering -= handler;
            state.RenderingHandler = null;
        }
    }

    private static void SetCompactItems(FrameworkElement element, bool compact)
    {
        if (element is not ListView list)
        {
            return;
        }

        foreach (var item in list.Items)
        {
            if (item is not Panel panel)
            {
                continue;
            }

            foreach (var child in panel.Children)
            {
                if (child is TextBlock block)
                {
                    block.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                }
            }
        }
    }
}
