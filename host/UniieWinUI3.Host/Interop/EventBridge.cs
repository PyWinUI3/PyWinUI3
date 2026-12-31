using System.Text.Json.Nodes;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using UniieWinUI3.Host.Protocol;
using UniieWinUI3.Host.Rendering;
using Windows.Media.Playback;
using Windows.System;

namespace UniieWinUI3.Host.Interop;

/// <summary>
/// 把 WinUI 控件事件翻译成协议事件回传给 Python。
///
/// 两个设计要点：
///
/// 1. **事件不带 handler id**。协议里 <c>event</c> 消息只有 nodeId 和事件名，
///    handler 的映射由 Python 侧维护。这样 Python 改绑回调不需要通知宿主，
///    少一次往返，也避免了「宿主里存着一份可能过期的映射」这种状态同步问题。
///
/// 2. **回声抑制**。程序设置 <c>entry.text = "x"</c> 时，宿主给 TextBox 赋值
///    同样会触发 TextChanged，Python 侧无法区分「用户敲的」和「自己设的」。
///    做法是赋值期间给元素打标记，期间产生的事件带 <c>echo: true</c>。
/// </summary>
internal sealed class EventBridge
{
    private readonly Action<string, string, JsonObject?, bool> _emit;
    private readonly Action<string> _warn;
    private readonly Func<DependencyObject, string?>? _resolveId;
    private readonly Func<string, FrameworkElement?>? _resolveOwner;
    private readonly HashSet<FrameworkElement> _suppressed = new();

    /// <summary>已经挂过处理器的 (节点, 事件) 组合，避免重复订阅。</summary>
    private readonly HashSet<(string NodeId, string EventName)> _bound = new();

    /// <summary>窗口级事件单独记一份：它们挂在 Window 上，不挂在根元素上。</summary>
    private readonly HashSet<(string NodeId, string EventName)> _boundWindow = new();

    /// <summary>
    /// 每个节点上一次发出 pointerMoved 的时间戳（TickCount64）。
    ///
    /// 鼠标移动事件能到 120Hz 以上，而一次「改路径 + 重绘」在宿主侧要几毫秒
    /// （40 段路径实测约 7ms）。全量转发时 125 × 7ms ≈ 875ms/s，UI 线程直接打满。
    /// 这里按 16ms 节流对齐 60fps 刷新节奏：62 × 7ms ≈ 44%，留出余量给其他绘制。
    /// 拖动结束的最终位置由 pointerReleased 补上，不受节流影响。
    /// </summary>
    private readonly Dictionary<string, long> _lastPointerMoveTick = new();

    private const int PointerMoveThrottleMs = 16;

    /// <param name="emit">参数依次为 nodeId、事件名、数据、是否回声。</param>
    /// <param name="resolveId">把子元素反查成节点 id，用于标签关闭这类「事件属于子节点」的场景。</param>
    /// <param name="resolveOwner">按节点 id 取协议层的父元素，用于标签选中这类需要父容器事件的场景。</param>
    public EventBridge(
        Action<string, string, JsonObject?, bool> emit,
        Action<string> warn,
        Func<DependencyObject, string?>? resolveId = null,
        Func<string, FrameworkElement?>? resolveOwner = null)
    {
        _emit = emit;
        _warn = warn;
        _resolveId = resolveId;
        _resolveOwner = resolveOwner;
    }

    // ------------------------------------------------------------------
    // 回声抑制
    // ------------------------------------------------------------------

    public void BeginSuppress(FrameworkElement element) => _suppressed.Add(element);

    public void EndSuppress(FrameworkElement element) => _suppressed.Remove(element);

    /// <summary>这个 (节点, 事件) 是否已经订阅过。</summary>
    public bool IsBound(string nodeId, string eventName) =>
        _bound.Contains((nodeId, eventName));

    // ------------------------------------------------------------------
    // 绑定
    // ------------------------------------------------------------------

    public void Bind(FrameworkElement element, string nodeId, IEnumerable<string> eventNames)
    {
        foreach (var eventName in eventNames)
        {
            if (!_bound.Add((nodeId, eventName)))
            {
                // 已经挂过了。WinUI 无法移除匿名委托，重复订阅会导致一次点击发多条事件，
                // 所以这里必须跳过。
                continue;
            }

            try
            {
                BindOne(element, nodeId, eventName);
            }
            catch (Exception ex)
            {
                _warn($"节点 {nodeId}: 事件 \"{eventName}\" 绑定失败: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 绑定窗口级事件。
    ///
    /// 窗口事件挂在 <see cref="Window"/> 上而不是根元素上，但协议里它们同样以
    /// 根节点的 <c>events</c> 形式传下来，所以这里单独开一条路径。
    /// </summary>
    public void BindWindow(Window window, string nodeId, string eventName)
    {
        if (!_boundWindow.Add((nodeId, eventName)))
        {
            return;
        }

        try
        {
            switch (eventName)
            {
                case "closing":
                    // AppWindow.Closing 在窗口真正消失前触发。
                    // 首版不支持取消：不碰 args.Cancel，事件只用来通知 Python。
                    window.AppWindow.Closing += (_, _) =>
                        _emit(nodeId, "closing", new JsonObject(), false);
                    break;

                case "sizeChanged":
                    window.SizeChanged += (_, e) =>
                        _emit(nodeId, "sizeChanged", new JsonObject
                        {
                            ["width"] = e.Size.Width,
                            ["height"] = e.Size.Height,
                        }, false);
                    break;

                case "windowActivated":
                    window.Activated += (_, e) =>
                        _emit(nodeId, "windowActivated", new JsonObject
                        {
                            ["active"] = e.WindowActivationState != WindowActivationState.Deactivated,
                        }, false);
                    break;

                case "windowStateChanged":
                    // OverlappedPresenter 没有 StateChanged 事件。最大化/最小化
                    // 一定伴随尺寸变化，所以在 SizeChanged 里比较 presenter 状态，
                    // 只在状态真的改变时发一条，拖拽窗口不会刷屏。
                    var lastState = WindowStateOf(window);
                    window.SizeChanged += (_, _) =>
                    {
                        var current = WindowStateOf(window);
                        if (current == lastState)
                        {
                            return;
                        }

                        lastState = current;
                        _emit(nodeId, "windowStateChanged", new JsonObject
                        {
                            ["state"] = current,
                        }, false);
                    };
                    break;

                default:
                    _warn($"节点 {nodeId}: 窗口没有事件 \"{eventName}\"");
                    break;
            }
        }
        catch (Exception ex)
        {
            _warn($"节点 {nodeId}: 窗口事件 \"{eventName}\" 绑定失败: {ex.Message}");
        }
    }

    private static string WindowStateOf(Window window) =>
        window.AppWindow.Presenter is OverlappedPresenter presenter
            ? presenter.State switch
            {
                OverlappedPresenterState.Maximized => "maximized",
                OverlappedPresenterState.Minimized => "minimized",
                _ => "normal",
            }
            : "normal";

    private void BindOne(FrameworkElement element, string nodeId, string eventName)
    {
        void Raise(string name, JsonObject? data) =>
            _emit(nodeId, name, data, _suppressed.Contains(element));

        switch (eventName)
        {
            case "click":
                switch (element)
                {
                    case Button button:
                        button.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    case HyperlinkButton link:
                        link.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    case CheckBox check:
                        check.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    // ToggleButton 家族都有 Click；RadioButton 也走这一条
                    case ToggleButton toggleButton:
                        toggleButton.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    case RepeatButton repeat:
                        repeat.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    // SplitButton 只把左半边的点击当 click，右半边是 Flyout
                    case SplitButton split:
                        split.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    case ToolBarStrip toolBar:
                        toolBar.ItemInvoked += (name, data) =>
                        {
                            if (name == "click") Raise(name, data);
                        };
                        break;
                    default:
                        if (!ExtendedEvents.TryBindClick(element, Raise))
                        {
                            _warn($"节点 {nodeId}: {element.GetType().Name} 没有 click 事件");
                        }
                        break;
                }

                break;

            case "change":
                BindChange(element, nodeId, Raise);
                break;

            case "submit":
                // Enter 提交：TextBox 和 PasswordBox 是两套完全无关的类型，
                // 以前只认 TextBox，导致 Entry(password=True) 的 submit 永远不触发。
                switch (element)
                {
                    case TextBox submitBox:
                        submitBox.KeyDown += (_, e) =>
                        {
                            if (e.Key == VirtualKey.Enter)
                            {
                                Raise("submit", new JsonObject { ["text"] = submitBox.Text });
                            }
                        };
                        break;

                    case PasswordBox submitPassword:
                        submitPassword.KeyDown += (_, e) =>
                        {
                            if (e.Key == VirtualKey.Enter)
                            {
                                Raise("submit", new JsonObject { ["text"] = submitPassword.Password });
                            }
                        };
                        break;

                    case AutoSuggestBox submitSuggest:
                        submitSuggest.QuerySubmitted += (_, e) => Raise("submit", new JsonObject
                        {
                            ["text"] = e.QueryText,
                        });
                        break;

                    default:
                        _warn($"节点 {nodeId}: {element.GetType().Name} 没有 submit 事件");
                        break;
                }

                break;

            case "focus":
            case "blur":
                // GotFocus / LostFocus 在 UIElement 上就有，不限于 Control。
                // 用 FrameworkElement 兜住 Border、TextBlock 这类也能拿到焦点的元素。
                if (eventName == "focus")
                {
                    element.GotFocus += (_, _) => Raise("focus", new JsonObject());
                }
                else
                {
                    element.LostFocus += (_, _) => Raise("blur", new JsonObject());
                }

                break;

            case "selectionChanged":
                BindSelectionChanged(element, nodeId, Raise);
                break;

            case "mediaOpened":
            case "mediaEnded":
            case "mediaFailed":
                BindMediaEvent(element, nodeId, eventName, Raise);
                break;

            // 指针事件：悬停展开侧栏、点内容区收起这类交互都靠它
            case "pointerEntered":
            case "pointerExited":
            case "pointerPressed":
            case "pointerMoved":
            case "pointerReleased":
            case "pointerCanceled":
            case "pointerCaptureLost":
                BindPointer(element, nodeId, eventName, Raise);
                break;

            // WebView2 导航事件：协议没有「读回」通道，真实地址只能靠事件主动推给 Python。
            // 只在真的订阅了这些事件时才挂，不为读地址白拉起 CoreWebView2。
            case "navigationStarting":
            case "navigationCompleted":
            case "sourceChanged":
                BindWebView2Navigation(element, nodeId, eventName, Raise);
                break;

            // 这些挂在 CoreWebView2 上，由 WebView2Support 统一挂一次；
            // 这里只登记「Python 订阅了」，没订阅就不往管道推。
            case "webMessage":
            case "contentLoading":
            case "domContentLoaded":
            case "processFailed":
            case "newWindowRequested":
            case "downloadStarting":
            case "downloadProgress":
            case "downloadStateChanged":
            case "permissionRequested":
            case "webResourceRequested":
            case "certificateError":
                // 必须在这里登记订阅：WebView2Support 的 Emit 只往「已订阅」的
                // 事件名推数据。少登记一个，对应能力（含证书错误告警）就静默失效。
                if (element is WebView2 coreEventWeb)
                {
                    WebView2Support.Subscribe(coreEventWeb, eventName);
                }

                break;

            // 这几个事件的订阅时机不在绑定阶段：menu 由 contextMenu 的菜单项自行回传，
            // imageFailed 跟着 BitmapImage 的加载走，scriptResult 是脚本 invoke 的异步回执。
            // 这里认下名字，免得刷「未知事件」。
            case "menu":
            case "imageFailed":
            case "scriptResult":
            // AutoCollapse 自己回传展开状态，不需要在这里订阅
            case "openChanged":
                break;

            // 标题栏事件由 Session / FormRenderer 直接发给根节点，不经过这里的订阅。
            // on_more_menu_click() 等方法会把事件名写进根节点 events，认下名字，
            // 免得刷一条误导性的「未知事件」告警。
            case "closeRequested":
            case "maximizeRequested":
            case "returnRequested":
            case "moreRequested":
            case "moreMenuClick":
            case "textInputChanged":
            case "textInputSubmitted":
                break;

            default:
                if (!ExtendedEvents.TryBind(element, nodeId, eventName, Raise, _resolveId, _resolveOwner))
                {
                    _warn($"节点 {nodeId}: 未知事件 \"{eventName}\"");
                }
                break;
        }
    }

    private void BindChange(
        FrameworkElement element,
        string nodeId,
        Action<string, JsonObject?> raise)
    {
        switch (element)
        {
            case TextBox box:
                box.TextChanged += (_, _) =>
                    raise("change", new JsonObject { ["text"] = box.Text });
                break;

            // 密码框不是 TextBox 的子类。事件负载仍用 "text" 字段，
            // 这样 Python 侧 Entry 的 _var_field 不用为密码框开特例，
            // entry.get() / 变量绑定能照常工作。
            case PasswordBox password:
                password.PasswordChanged += (_, _) =>
                    raise("change", new JsonObject { ["text"] = password.Password });
                break;

            case CheckBox check:
                void OnCheckChanged(object sender, RoutedEventArgs e) =>
                    raise("change", new JsonObject { ["checked"] = check.IsChecked ?? false });

                check.Checked += OnCheckChanged;
                check.Unchecked += OnCheckChanged;
                break;

            case RadioButton radio:
                radio.Checked += (_, _) => raise("change", new JsonObject
                {
                    ["checked"] = true,
                    ["value"] = radio.Content as string,
                });
                break;

            case ToggleSwitch toggle:
                toggle.Toggled += (_, _) =>
                    raise("change", new JsonObject { ["checked"] = toggle.IsOn });
                break;

            // CheckBox / RadioButton 已在上面的分支里处理掉了，这里轮到 ToggleButton
            case ToggleButton toggleButton:
                void OnToggle(object sender, RoutedEventArgs e) =>
                    raise("change", new JsonObject { ["checked"] = toggleButton.IsChecked ?? false });

                toggleButton.Checked += OnToggle;
                toggleButton.Unchecked += OnToggle;
                break;

            case Slider slider:
                slider.ValueChanged += (_, e) =>
                    raise("change", new JsonObject { ["value"] = e.NewValue });
                break;

            case ScrollBar scrollBar:
                scrollBar.ValueChanged += (_, e) =>
                    raise("change", new JsonObject { ["value"] = e.NewValue });
                break;

            case ToolBarStrip toolBar:
                toolBar.ItemInvoked += (name, data) =>
                {
                    if (name == "change") raise(name, data);
                };
                break;

            case ComboBox combo:
                combo.SelectionChanged += (_, _) => raise("change", SelectionPayload(combo));
                break;

            case ListView list:
                list.SelectionChanged += (_, _) => raise("change", SelectionPayload(list));
                break;

            default:
                if (!ExtendedEvents.TryBindChange(element, raise))
                {
                    _warn($"节点 {nodeId}: {element.GetType().Name} 没有 change 事件");
                }
                break;
        }
    }

    private void BindSelectionChanged(
        FrameworkElement element,
        string nodeId,
        Action<string, JsonObject?> raise)
    {
        switch (element)
        {
            case ComboBox combo:
                combo.SelectionChanged += (_, _) => raise("selectionChanged", SelectionPayload(combo));
                break;

            case ListView list:
                list.SelectionChanged += (_, _) => raise("selectionChanged", SelectionPayload(list));
                break;

            default:
                if (!ExtendedEvents.TryBindSelectionChanged(element, raise))
                {
                    _warn($"节点 {nodeId}: {element.GetType().Name} 没有 selectionChanged 事件");
                }
                break;
        }
    }

    private void BindPointer(
        FrameworkElement element,
        string nodeId,
        string eventName,
        Action<string, JsonObject?> raise)
    {
        switch (eventName)
        {
            case "pointerEntered":
                element.PointerEntered += (_, e) => raise("pointerEntered", PointerPayload(e, element));
                break;

            case "pointerExited":
                element.PointerExited += (_, e) => raise("pointerExited", PointerPayload(e, element));
                break;

            case "pointerPressed":
                element.PointerPressed += (_, e) =>
                {
                    // 同时绑了 pointerMoved 说明这是一个拖动手势：
                    // 按下时捕获指针，否则鼠标一移出图元事件就断了。
                    if (IsBound(nodeId, "pointerMoved"))
                    {
                        element.CapturePointer(e.Pointer);
                    }

                    raise("pointerPressed", PointerPayload(e, element));
                };
                break;

            // 拖动三件套：只有 pressed 没法做画布拖拽，必须有 moved / released
            case "pointerMoved":
                element.PointerMoved += (_, e) =>
                {
                    var now = Environment.TickCount64;
                    if (_lastPointerMoveTick.TryGetValue(nodeId, out var last)
                        && now - last < PointerMoveThrottleMs)
                    {
                        return;
                    }

                    _lastPointerMoveTick[nodeId] = now;
                    raise("pointerMoved", PointerPayload(e, element));
                };
                break;

            case "pointerReleased":
                element.PointerReleased += (_, e) =>
                {
                    if (IsBound(nodeId, "pointerMoved"))
                    {
                        element.ReleasePointerCapture(e.Pointer);
                    }

                    raise("pointerReleased", PointerPayload(e, element));
                };
                break;

            case "pointerCanceled":
                element.PointerCanceled += (_, e) => raise("pointerCanceled", PointerPayload(e, element));
                break;

            case "pointerCaptureLost":
                element.PointerCaptureLost += (_, e) => raise("pointerCaptureLost", PointerPayload(e, element));
                break;

            default:
                _warn($"节点 {nodeId}: 未知指针事件 \"{eventName}\"");
                break;
        }
    }

    /// <summary>
    /// 指针事件负载：坐标取相对**父容器**（Canvas）而不是图元自身。
    /// 图元在拖动过程中自己就在移动，用相对自身的坐标会一直漂，
    /// 没法直接换算成 left / top。
    /// </summary>
    private static JsonObject PointerPayload(PointerRoutedEventArgs e, FrameworkElement element)
    {
        UIElement reference = element.Parent as UIElement ?? element;
        var point = e.GetCurrentPoint(reference);

        return new JsonObject
        {
            ["x"] = point.Position.X,
            ["y"] = point.Position.Y,
            ["isLeftButtonPressed"] = point.Properties.IsLeftButtonPressed,
            ["isRightButtonPressed"] = point.Properties.IsRightButtonPressed,
        };
    }

    private void BindMediaEvent(
        FrameworkElement element,
        string nodeId,
        string eventName,
        Action<string, JsonObject?> raise)
    {
        if (element is not MediaPlayerElement media)
        {
            _warn($"节点 {nodeId}: {element.GetType().Name} 没有 {eventName} 事件");
            return;
        }

        // 没设 src 时控件还没有 MediaPlayer，补一个，否则事件永远绑不上
        var player = media.MediaPlayer;
        if (player is null)
        {
            player = new MediaPlayer();
            media.SetMediaPlayer(player);
        }

        switch (eventName)
        {
            case "mediaOpened":
                player.MediaOpened += (_, _) => raise("mediaOpened", new JsonObject
                {
                    ["duration"] = player.PlaybackSession?.NaturalDuration.TotalSeconds ?? 0,
                });
                break;

            case "mediaEnded":
                player.MediaEnded += (_, _) => raise("mediaEnded", new JsonObject());
                break;

            case "mediaFailed":
                player.MediaFailed += (_, e) => raise("mediaFailed", new JsonObject
                {
                    ["error"] = e.ErrorMessage ?? "unknown",
                });
                break;
        }
    }

    /// <summary>
    /// WebView2 的导航事件。协议里 invoke 没有返回值，宿主没法被「问」当前网址，
    /// 所以由这里主动把浏览器地址推回 Python，Python 侧记进 WebView2.current_url。
    ///
    /// sourceChanged 挂在 CoreWebView2 而不是 XAML 控件上：它连 history.pushState /
    /// location.hash 这类没走 NavigationStarting 的地址变化也能覆盖。CoreWebView2 是
    /// 异步初始化的，早了拿不到，所以要么直接挂、要么等 CoreWebView2Initialized。
    /// </summary>
    private static void BindWebView2Navigation(
        FrameworkElement element,
        string nodeId,
        string eventName,
        Action<string, JsonObject?> raise)
    {
        // 缺运行时时这个位置是灰色降级 Border，静默跳过：没有浏览器就没有地址可报。
        if (element is not WebView2 web)
        {
            return;
        }

        // XAML 控件的事件在 UI 线程，但 CoreWebView2 的回调不保证。
        // 统一调度回 UI 线程再 emit，避免跨线程碰控件和 _suppressed 集合。
        void Post(JsonObject data)
        {
            var queue = web.DispatcherQueue;
            if (queue is not null && !queue.HasThreadAccess)
            {
                queue.TryEnqueue(() => raise(eventName, data));
            }
            else
            {
                raise(eventName, data);
            }
        }

        switch (eventName)
        {
            case "navigationStarting":
                web.NavigationStarting += (_, e) => Post(new JsonObject
                {
                    ["url"] = e.Uri ?? "",
                });
                break;

            case "navigationCompleted":
                // 这个事件参数不带 Uri（NavigationStarting 才带），
                // 地址从 CoreWebView2 取，回落再用 XAML 控件的 Source。
                web.NavigationCompleted += (_, e) => Post(new JsonObject
                {
                    ["url"] = web.CoreWebView2?.Source ?? web.Source?.ToString() ?? "",
                    ["isSuccess"] = e.IsSuccess,
                    ["httpStatusCode"] = e.HttpStatusCode,
                });
                break;

            case "sourceChanged":
                void AttachCore()
                {
                    var core = web.CoreWebView2;
                    if (core is null)
                    {
                        return;
                    }

                    // 补一次当前地址：初始化完成前发生的导航不会再有任何事件。
                    // Core 刚起来时常是 about:blank，那不是用户要的网址，别覆盖掉。
                    var initial = core.Source ?? "";
                    if (!string.IsNullOrEmpty(initial) && initial != "about:blank")
                    {
                        Post(new JsonObject { ["url"] = initial });
                    }
                    core.SourceChanged += (_, _) =>
                        Post(new JsonObject { ["url"] = core.Source ?? "" });
                }

                if (web.CoreWebView2 is not null)
                {
                    AttachCore();
                }
                else
                {
                    web.CoreWebView2Initialized += (_, _) => AttachCore();
                }

                break;
        }
    }

    private static JsonObject SelectionPayload(object source)
    {
        var index = source switch
        {
            ComboBox combo => combo.SelectedIndex,
            ListView list => list.SelectedIndex,
            _ => -1,
        };

        var value = source switch
        {
            ComboBox combo => ExtractItemValue(combo.SelectedItem),
            ListView list => ExtractItemValue(list.SelectedItem),
            _ => null,
        };

        var payload = new JsonObject { ["index"] = index };
        if (value is not null)
        {
            payload["value"] = value;
        }

        return payload;
    }

    /// <summary>
    /// 从选中项里取出可回传的字符串。
    /// 带图标的列表项是 StackPanel，真正的文字存在它的 Tag 上。
    /// </summary>
    private static string? ExtractItemValue(object? item) => item switch
    {
        null => null,
        string text => text,
        FrameworkElement element => element.Tag as string,
        _ => item.ToString(),
    };
}
