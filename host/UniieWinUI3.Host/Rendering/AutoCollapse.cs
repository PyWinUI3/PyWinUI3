using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 「悬停展开 / 选中保持 / 失焦收起」的单一实现。
///
/// 这项能力原先有两份：宿主这里一份完整的，Python 侧一份手搓动画。
/// Python 那份因为构造参数没写进 props 而成为唯一真正生效的，同时它带着
/// 「收起后延时清字」的竞态。现在统一到这里：
///
/// - 宽度动画按用户指定的公式走，100 步、每步 <c>w += (end - w) / 15</c>、
///   最后一步直接取目标值（(2/3)^20 还剩 0.03% 的零头，不 snap 永远差一点）。
/// - 收起只切文字 <c>Visibility</c>，不动 <c>ItemsSource</c>，避免换源清掉选中项。
/// - 指针事件用 <c>AddHandler(handledEventsToo: true)</c>：ListViewItem 的模板
///   会把指针事件标记为已处理，普通 <c>+=</c> 收不到。
/// - 每次动画都有代次，旧 timer 一律停掉，快速反复悬停不会抖动。
/// </summary>
internal static class AutoCollapse
{
    /// <summary>320ms：和原来的 100 步 × 3.2ms 总时长一致。</summary>
    private const double AnimDurationMs = 320.0;
    private const int AnimSteps = 100;

    /// <summary>
    /// 每步走剩余距离的 1/15，走 n 步后精确宽度是
    /// <c>target - (target-start) * (14/15)^n</c>。
    ///
    /// 不用内置 ExponentialEase：它的公式是 <c>(e^(E*t)-1)/(e^E-1)</c>，
    /// 和上面这条不是同一族，任何 Exponent 都只能逼近、不能严格相等。
    /// 这里在 CompositionTarget.Rendering 里直接算闭式解：逐帧都是原公式
    /// 的精确值，0 误差，而且由屏幕刷新驱动，不靠 Task.Delay 挤帧。
    /// </summary>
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

        /// <summary>事件回传需要节点 id 与 emit；Attach 时注入一次。</summary>
        public string NodeId = "";
        public Action<string, string, JsonObject?, bool>? Emit;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, State> States = new();

    // ==================================================================
    // 挂载
    // ==================================================================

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
                    // 但同一份事件也可能从子项冒上来，必须按真实坐标再确认一次，
                    // 否则动画改宽度时子项重排会反复触发 enter/exit，看起来像抽搐。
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
                    // 这种情况不能启动收起。
                    if (IsPointerInside(element, e))
                    {
                        return;
                    }
                    state.PointerOver = false;
                    ScheduleCollapse(element, state);
                }),
                handledEventsToo: true);

            // 不再订阅 LostFocus。
            //
            // 窗口激活/失焦时，焦点会在 ListView 与内部项之间来回跳；SetCompactItems
            // 改 Visibility 又会让焦点跟着抖。于是 LostFocus -> 收起 -> 布局变化 ->
            // 焦点再动 -> 展开/收起互相打断，表现就是点击或激活窗口时侧栏抽搐。
            // 现在只认指针位置和显式 release()：点侧栏由 PointerEntered 展开，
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

                // WinUI 默认 ListViewItem.MinWidth = 88。侧栏收起时 ListView 只有
                // 40 宽，item 仍按 88 画选中背景，右侧圆角落在可视区外，
                // 看起来就成了「左边圆角、右边直边」。
                //
                // 不能替换 ItemContainerStyle：那会丢掉 ListViewItemRevealStyle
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

    // ==================================================================
    // 外部命令
    // ==================================================================

    /// <summary>显式展开/收起。供 Python 的 toggle() / set_open() 使用。</summary>
    public static bool SetOpen(FrameworkElement element, bool open)
    {
        if (!States.TryGetValue(element, out var state))
        {
            return false;
        }

        SetOpen(element, state, open, notify: true);
        return true;
    }

    /// <summary>取消「选中保持」并收起。对应 Python 的 release()。</summary>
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

    /// <summary>
    /// items 被替换后重新应用一次文字显隐。
    /// 换 ItemsSource 会重建列表项，新项默认是「文字可见」的。
    /// </summary>
    public static void Refresh(FrameworkElement element)
    {
        if (States.TryGetValue(element, out var state))
        {
            SetCompactItems(element, !state.Open);
        }
    }

    public static bool IsPinned(FrameworkElement element) =>
        States.TryGetValue(element, out var state) && state.Pinned;

    // ==================================================================
    // 状态机
    // ==================================================================

    private static void SetOpen(
        FrameworkElement element,
        State state,
        bool open,
        bool notify)
    {
        // 状态没变就别重启动画。
        // SetCompactItems 改 Visibility 会让 ListView 重新布局，焦点抖动又会触发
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

    /// <summary>
    /// 用指针相对 ListView 的坐标判断它是否真的还在控件里。
    /// 子项之间移动会发出父级 PointerExited/Entered，但坐标仍在边界内，必须忽略。
    /// </summary>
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

    /// <summary>
    /// 收起前再确认一次：指针已移开、焦点也不在里面、没有被选中钉住。
    ///
    /// 判断延到下一轮事件循环，是因为焦点从 A 移到 B 会「先 LostFocus 再 GotFocus」，
    /// 当场判断会把刚点进去的面板又收起来。
    /// </summary>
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

    // ==================================================================
    // 宽度动画：原公式闭式解 + CompositionTarget.Rendering 驱动
    // ==================================================================

    /// <summary>
    /// 每帧按真实经过时间算 n，直接取 <c>target - (target-start)*(14/15)^n</c>。
    ///
    /// 这就是最初那条 100 步指数缓出的精确闭式解：不是关键帧采样，也不是
    /// 内置 easing 的近似，每个渲染帧的值都由公式本身算出，所以 0 误差。
    /// 用 CompositionTarget.Rendering 而不是 Task.Delay(16)：前者跟着屏幕
    /// 刷新走、不挤 UI 线程定时器，不会卡。
    /// </summary>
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
                // 不能再调 DetachRendering，否则会把新一代的回调摘掉。
                return;
            }

            var elapsed = clock.Elapsed.TotalMilliseconds;
            // 按真实时间补步；到 100 步后 n 钳住，最后一帧钉死目标值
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

    /// <summary>摘掉当前挂在 CompositionTarget.Rendering 上的回调。</summary>
    private static void DetachRendering(State state)
    {
        if (state.RenderingHandler is { } handler)
        {
            CompositionTarget.Rendering -= handler;
            state.RenderingHandler = null;
        }
    }

    /// <summary>
    /// 收起时把列表项的说明文字藏掉，只留图标。
    ///
    /// 只对富列表项生效（宿主把 {"text","glyph"} 构造成 StackPanel{Icon, TextBlock}）；
    /// 纯字符串项没有可藏的部分，会按宽度被裁掉。
    /// </summary>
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
