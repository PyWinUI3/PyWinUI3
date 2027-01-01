using System.Diagnostics;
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
            warn($"autoCollapse 的展开宽度 {expanded} 必须大于收起宽度 {collapsed}");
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
                    // ListViewItem 模板会把指针事件标成已处理，AddHandler 才能收到；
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
                    // 从子项 A 移到子项 B 时会收到父级的 exited，但指针还在侧栏里，
                    if (IsPointerInside(element, e))
                    {
                        return;
                    }
                    state.PointerOver = false;
                    ScheduleCollapse(element, state);
                }),
                handledEventsToo: true);

            // 不再订阅 LostFocus。
            // 窗口激活/失焦时，焦点会在 ListView 与内部项之间来回跳；SetCompactItems
            // 焦点再动 -> 展开/收起互相打断，表现就是点击或激活窗口时侧栏抽搐。
            // 选中项由 SelectionChanged 钉住，点内容区由应用的 release() 收起。

            if (element is ListView list)
            {
                list.SelectionChanged += (_, _) =>
                {
                    if (state.PinOnSelect)
                    {
                        state.Pinned = true;
                    }
                };

                // 40 宽，item 仍按 88 画选中背景，右侧圆角落在可视区外，
                // 看起来就成了「左边圆角、右边直边」。
                // 的模板，选中指示条和圆角都会消失。只在容器生成后改 MinWidth，
                // 其它选中/悬停视觉全部保持系统默认。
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
        // GotFocus -> SetOpen(true)；不在这里挡住的话，动画代次被反复推进，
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
            // 收起时等宽度走完再藏文字：立刻藏会让文字先消失、宽度后收，看着很跳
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

    // 宽度动画：原公式闭式解 + CompositionTarget.Rendering 驱动

    private static void AnimateWidth(
        FrameworkElement element,
        State state,
        double target,
        bool compactAtEnd = false)
    {
        // 新一代开始：摘掉上一代的渲染回调，代次自增让任何漏网的旧回调立即失效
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
                // 新一代已经 detach 过旧回调并挂上自己的；这里只退出，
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
