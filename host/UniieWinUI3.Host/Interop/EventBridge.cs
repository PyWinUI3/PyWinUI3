using System.Text.Json.Nodes;
using UniieWinUI3.Host;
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

internal sealed class EventBridge
{
    private readonly Action<string, string, JsonObject?, bool> _emit;
    private readonly Action<string> _warn;
    private readonly Func<DependencyObject, string?>? _resolveId;
    private readonly Func<string, FrameworkElement?>? _resolveOwner;
    private readonly HashSet<FrameworkElement> _suppressed = new();

    private readonly HashSet<(string NodeId, string EventName)> _bound = new();

    private readonly HashSet<(string NodeId, string EventName)> _boundWindow = new();

    private readonly Dictionary<string, long> _lastPointerMoveTick = new();

    private const int PointerMoveThrottleMs = 16;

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

    // 回声抑制

    public void BeginSuppress(FrameworkElement element) => _suppressed.Add(element);

    public void EndSuppress(FrameworkElement element) => _suppressed.Remove(element);

    public bool IsBound(string nodeId, string eventName) =>
        _bound.Contains((nodeId, eventName));

    // 绑定

    public void Bind(FrameworkElement element, string nodeId, IEnumerable<string> eventNames)
    {
        foreach (var eventName in eventNames)
        {
            if (!_bound.Add((nodeId, eventName)))
            {
                continue;
            }

            try
            {
                BindOne(element, nodeId, eventName);
            }
            catch (Exception ex)
            {
                _warn(L.Fmt("节点 {0}: 事件 \"{1}\" 绑定失败: {2}", nodeId, eventName, ex.Message));
            }
        }
    }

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
                    _warn(L.Fmt("节点 {0}: 窗口没有事件 \"{1}\"", nodeId, eventName));
                    break;
            }
        }
        catch (Exception ex)
        {
            _warn(L.Fmt("节点 {0}: 窗口事件 \"{1}\" 绑定失败: {2}", nodeId, eventName, ex.Message));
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
                    case ToggleButton toggleButton:
                        toggleButton.Click += (_, _) => Raise("click", new JsonObject());
                        break;
                    case RepeatButton repeat:
                        repeat.Click += (_, _) => Raise("click", new JsonObject());
                        break;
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
                            _warn(L.Fmt("节点 {0}: {1} 没有 click 事件", nodeId, element.GetType().Name));
                        }
                        break;
                }

                break;

            case "change":
                BindChange(element, nodeId, Raise);
                break;

            case "submit":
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
                        _warn(L.Fmt("节点 {0}: {1} 没有 submit 事件", nodeId, element.GetType().Name));
                        break;
                }

                break;

            case "focus":
            case "blur":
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

            case "pointerEntered":
            case "pointerExited":
            case "pointerPressed":
            case "pointerMoved":
            case "pointerReleased":
            case "pointerCanceled":
            case "pointerCaptureLost":
                BindPointer(element, nodeId, eventName, Raise);
                break;

            case "navigationStarting":
            case "navigationCompleted":
            case "sourceChanged":
                BindWebView2Navigation(element, nodeId, eventName, Raise);
                break;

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
                if (element is WebView2 coreEventWeb)
                {
                    WebView2Support.Subscribe(coreEventWeb, eventName);
                }

                break;

            case "menu":
            case "imageFailed":
            case "scriptResult":
            case "openChanged":
                break;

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
                    _warn(L.Fmt("节点 {0}: 未知事件 \"{1}\"", nodeId, eventName));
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
                    _warn(L.Fmt("节点 {0}: {1} 没有 change 事件", nodeId, element.GetType().Name));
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
                    _warn(L.Fmt("节点 {0}: {1} 没有 selectionChanged 事件", nodeId, element.GetType().Name));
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
                    if (IsBound(nodeId, "pointerMoved"))
                    {
                        element.CapturePointer(e.Pointer);
                    }

                    raise("pointerPressed", PointerPayload(e, element));
                };
                break;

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
                _warn(L.Fmt("节点 {0}: 未知指针事件 \"{1}\"", nodeId, eventName));
                break;
        }
    }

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
            _warn(L.Fmt("节点 {0}: {1} 没有 {2} 事件", nodeId, element.GetType().Name, eventName));
            return;
        }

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

    private static void BindWebView2Navigation(
        FrameworkElement element,
        string nodeId,
        string eventName,
        Action<string, JsonObject?> raise)
    {
        if (element is not WebView2 web)
        {
            return;
        }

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

    private static string? ExtractItemValue(object? item) => item switch
    {
        null => null,
        string text => text,
        FrameworkElement element => element.Tag as string,
        _ => item.ToString(),
    };
}
