using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using WinRT.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;
using UniieWinUI3.Host.Protocol;
using UniieWinUI3.Host.Rendering;
using UniieWinUI3.Host.Transport;

namespace UniieWinUI3.Host;

internal sealed class WindowContext
{
    public required string SessionId { get; init; }
    public required Window Window { get; init; }
    public FormRenderer Renderer { get; set; } = null!;
    public QueryExecutor Queries { get; set; } = null!;
    public MicroRuntime Micro { get; set; } = null!;
    public long Rev;
    public bool FirstRenderNotified;
    public bool Closed;

    public bool Closing;

    public string? ParentSession { get; set; }

    public string? RootId { get; set; }
}

internal sealed class Session
{
    private readonly Window _window;
    private readonly DispatcherQueue _dispatcher;
    private readonly StdioChannel _channel;

    private readonly WindowContext _main;

    private readonly Dictionary<string, WindowContext> _contexts = new();

    // main 的快捷访问：绝大多数单窗口代码路径不用改动
    private FormRenderer _renderer => _main.Renderer;
    private QueryExecutor _queries => _main.Queries;
    private MicroRuntime _micro => _main.Micro;
    private long _rev { get => _main.Rev; set => _main.Rev = value; }
    private bool _firstRenderNotified
    {
        get => _main.FirstRenderNotified;
        set => _main.FirstRenderNotified = value;
    }

    private bool _handshaken;
    private bool _closed;

    private readonly StyleEngine _styles = new();

    public event Action? FirstRenderApplied;

    public event Action<string?>? StartupFailed;

    public Session(Window window, DispatcherQueue dispatcher)
    {
        _window = window;
        _dispatcher = dispatcher;
        _channel = new StdioChannel();
        _main = CreateContext("main", window);
        _contexts["main"] = _main;

        _window.Closed += OnWindowClosed;

        // 托盘回调走 Win32 消息，复用主窗口句柄挂 WndProc 子类
        TraySupport.Initialize(_window, (id, what) => Send(Outbound.TrayEvent(id, what)));
    }

    private WindowContext CreateContext(string sessionId, Window window)
    {
        var context = new WindowContext
        {
            SessionId = sessionId,
            Window = window,
        };

        context.Queries = new QueryExecutor(window);
        context.Renderer = new FormRenderer(
            window,
            _styles,
            (nodeId, eventName, data, echo) => Emit(sessionId, nodeId, eventName, data, echo),
            message => Warn(sessionId, message),
            (code, message, nodeId) => Send(Outbound.Error(code, message, nodeId, sessionId)));
        context.Micro = new MicroRuntime(
            context.Renderer,
            (nodeId, eventName, data, echo) => Emit(sessionId, nodeId, eventName, data, echo),
            line => Send(line));

        // 自绘标题栏的三个按钮。行为按窗口类型分流：主窗口走系统的
        // 最小化/最大化，嵌入子窗口走折叠/填满父客户区。
        context.Renderer.CloseButtonPressed = () => RequestClose(context);
        context.Renderer.MinimizeButtonPressed = () => MinimizeOrCollapse(context);
        context.Renderer.MaximizeButtonPressed = () => ToggleMaximize(context);
        context.Renderer.ReturnButtonPressed = () => RequestReturn(context);
        context.Renderer.MoreButtonPressed = () => RequestMore(context);

        return context;
    }

    private WindowContext CreateWindow(string sessionId, WindowSpec spec)
    {
        var window = new Window
        {
            Title = string.IsNullOrEmpty(spec.Title) ? "UniieWinUI3" : spec.Title,
        };

        // 只有顶层窗口才切「无系统标题栏 + 透明背景」。
        // 会让 XAML 内容不再绘制（窗口在、但整片空白）。
        var isTopLevel = string.IsNullOrEmpty(spec.Parent);

        // 做 DWM 扩展帧和背景擦除——这些都要在窗口还没激活、表面还没建好时接进去，
        // 等 Activate 之后再设就晚了，DWM 那一层会留下白色的窗口底色，
        // 表现是「圆角是圆的，但圆角外还是一圈白」。
        if (isTopLevel)
        {
            // 框架已经把窗口表面建好，这套改动赶不上——窗口退回直角白块，
            // 圆角和透明全都没有。
            CustomChrome.EnableBackdrop(window);
            CustomChrome.Enable(window);
        }
        else
        {
            // 子窗口也要把根 Visual 的默认底色换成透明。
            // WinUI 的 Window 根 Visual 默认带一层不透明的底色（浅色主题下
            // 是白色）。顶层窗口有 WinUIEx 的 backdrop 盖住它，子窗口没有——
            // 于是整块客户区糊着一个**矩形白底**，哪怕里面的内容已经圆角
            // 裁剪过，矩形底色仍在四周露出来。
            // 这里用只设透明画刷的那个，不走 WinUIEx：DWM 那套对 WS_CHILD
            // 无效，而它的背景擦除会把子窗口客户区涂黑，反而多一块黑矩形。
            CustomChrome.EnableTransparentBackdrop(window);
        }

        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(800, 600));
        window.Activate();

        var context = CreateContext(sessionId, window);
        window.Closed += (_, _) => OnSessionWindowClosed(sessionId);
        _contexts[sessionId] = context;

        if (!string.IsNullOrEmpty(spec.Parent))
        {
            if (_contexts.TryGetValue(spec.Parent, out var parent) && !parent.Closed)
            {
                if (EmbeddedWindow.Attach(window, parent.Window, spec,
                        message => Warn(sessionId, message)))
                {
                    context.ParentSession = spec.Parent;
                    context.Renderer.Embedded = true;
                    // 自绘标题栏的两个按钮：关闭交给 Python，最小化收进父窗口左下角
                    context.Renderer.CloseButtonPressed = () => RequestClose(context);
                    context.Renderer.MinimizeButtonPressed = () =>
                    {
                        EmbeddedWindow.ToggleCollapse(window, parent.Window);
                        // 折叠后按钮要变成「还原」图标
                        context.Renderer.SetCollapsedVisual(EmbeddedWindow.IsCollapsed(window));
                    };
                }
            }
            else
            {
                Warn(sessionId, $"父窗口 {spec.Parent} 不存在或已关闭，按普通窗口打开");
            }
        }

        HostLog.Write($"new window for session {sessionId}");
        return context;
    }

    private void HandleTray(TrayMessage message)
    {
        try
        {
            switch (message.Action)
            {
                case "create":
                    TraySupport.Create(message.Id, message.Spec);
                    break;
                case "update":
                    TraySupport.Update(message.Id, message.Spec);
                    break;
                case "destroy":
                    TraySupport.Destroy(message.Id);
                    break;
                default:
                    Send(Outbound.Error("bad-protocol", $"未知的托盘动作: {message.Action}", null));
                    break;
            }
        }
        catch (Exception ex)
        {
            Send(Outbound.Error("internal", $"托盘操作失败: {ex.Message}", null));
        }
    }

    private void HandleWindowAction(WindowActionMessage action)
    {
        var context = Context(action.Session);
        if (context is null)
        {
            return;
        }

        try
        {
            switch (action.Action)
            {
                case "hide":
                    ShowWindowNative(context.Window, 0);
                    break;

                case "show":
                    ShowWindowNative(context.Window, 5); // SW_SHOW
                    context.Window.Activate();
                    break;

                case "focus":
                    context.Window.Activate();
                    break;

                case "close":
                    BeginClose(context);
                    break;

                default:
                    Send(Outbound.Error(
                        "bad-protocol",
                        $"未知的 windowAction: {action.Action}",
                        null,
                        action.Session));
                    break;
            }
        }
        catch (Exception ex)
        {
            Send(Outbound.Error("internal", $"窗口命令 {action.Action} 失败: {ex.Message}", null, action.Session));
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private static void ShowWindowNative(Window window, int command)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        ShowWindow(hwnd, command);
    }

    private void RequestClose(WindowContext context)
    {
        if (context.Closed)
        {
            return;
        }

        if (string.IsNullOrEmpty(context.RootId))
        {
            // 还没 render 过（连根节点都没有），没什么可问的，直接淡出关掉
            BeginClose(context);
            return;
        }

        Send(Outbound.Event(
            context.RootId!,
            "closeRequested",
            context.Rev,
            null,
            echo: false,
            session: context.SessionId));
    }

    private void MinimizeOrCollapse(WindowContext context)
    {
        if (context.Closed)
        {
            return;
        }

        if (context.ParentSession is { } parentSession
            && _contexts.TryGetValue(parentSession, out var parent))
        {
            EmbeddedWindow.ToggleCollapse(context.Window, parent.Window);
            context.Renderer.SetCollapsedVisual(EmbeddedWindow.IsCollapsed(context.Window));
            return;
        }

        if (context.Window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Minimize();
        }
    }

    private void ToggleMaximize(WindowContext context)
    {
        if (context.Closed || string.IsNullOrEmpty(context.RootId))
        {
            return;
        }

        // 最大化交给 Python 决定，宿主只负责把事件发回去。
        // 没挂回调时标题栏上的最大化按钮是禁用的，点不到；
        // 挂了就由 Python 自己在回调里调 maximize() / restore()。
        // 事件里带上当前是不是最大化，方便回调直接判断该还原还是该最大化。
        var maximized = false;
        if (context.Window.AppWindow?.Presenter is OverlappedPresenter presenter)
        {
            maximized = presenter.State == OverlappedPresenterState.Maximized;
        }

        var data = new JsonObject { ["maximized"] = maximized };

        Send(Outbound.Event(
            context.RootId!,
            "maximizeRequested",
            context.Rev,
            data,
            echo: false,
            session: context.SessionId));
    }

    private void RequestReturn(WindowContext context)
    {
        if (context.Closed || string.IsNullOrEmpty(context.RootId))
        {
            return;
        }

        Send(Outbound.Event(
            context.RootId!,
            "returnRequested",
            context.Rev,
            null,
            echo: false,
            session: context.SessionId));
    }

    private void RequestMore(WindowContext context)
    {
        if (context.Closed || string.IsNullOrEmpty(context.RootId))
        {
            return;
        }

        Send(Outbound.Event(
            context.RootId!,
            "moreRequested",
            context.Rev,
            null,
            echo: false,
            session: context.SessionId));
    }

    private void BeginClose(WindowContext context)
    {
        if (context.Closed || context.Closing)
        {
            return;
        }

        context.Closing = true;

        void Finish()
        {
            // 淡出到全透明后先把窗口从屏幕上摘掉，再走销毁。
            // （Opacity 动画停在 0，但布局/合成重算可能把根容器又画出来）。
            ShowWindowNative(context.Window, 0);

            if (ReferenceEquals(context, _main))
            {
                Shutdown(0);
            }
            else
            {
                CloseSessionWindow(context, 0);
            }
        }

        if (context.ParentSession is not null)
        {
            // 嵌入子窗口没有系统边框，淡出动画正常，保留。
            context.Renderer.FadeOut(Finish);
        }
        else
        {
            // 浮窗口：跳过动画，直接销毁。
            Finish();
        }
    }

    private void CloseSessionWindow(WindowContext context, int code)
    {
        if (context.Closed)
        {
            return;
        }

        context.Closed = true;
        _contexts.Remove(context.SessionId);

        // 子窗口跟随父窗口关闭：子 HWND 是父窗口的一部分，
        // 父窗口没了它留着就是孤儿，Win32 那头还可能崩。
        CloseChildren(context.SessionId);

        try
        {
            context.Window.Close();
        }
        catch
        {
            // 已经关掉就忽略
        }

        Send(Outbound.WindowClosed(context.SessionId, code));
        HostLog.Write($"session {context.SessionId} window closed");
    }

    private void OnSessionWindowClosed(string sessionId)
    {
        if (_contexts.TryGetValue(sessionId, out var context) && !context.Closed)
        {
            context.Closed = true;
            _contexts.Remove(sessionId);
            CloseChildren(sessionId);
            Send(Outbound.WindowClosed(sessionId, 0));
        }
    }

    private void CloseChildren(string parentSession)
    {
        var children = _contexts.Values
            .Where(c => c.ParentSession == parentSession && !c.Closed)
            .Select(c => c.SessionId)
            .ToList();

        foreach (var childId in children)
        {
            if (_contexts.TryGetValue(childId, out var child))
            {
                CloseSessionWindow(child, 0);
            }
        }
    }

    private WindowContext? Context(string sessionId, string? nodeId = null)
    {
        if (_contexts.TryGetValue(sessionId, out var context) && !context.Closed)
        {
            return context;
        }

        Send(Outbound.Error(
            "unknown-session",
            $"会话不存在或已关闭: {sessionId}",
            nodeId,
            sessionId));
        return null;
    }

    public void Start()
    {
        _channel.LineReceived += OnLineReceived;
        _channel.Closed += OnInputClosed;
        _channel.Start();
        HostLog.Write("session started, waiting for hello");
    }

    // 入站

    private void OnLineReceived(string line)
    {
        if (_closed)
        {
            return;
        }

        HostLog.Trace("<< " + Truncate(line));

        InboundMessage message;
        try
        {
            message = Inbound.Parse(line);
        }
        catch (ProtocolException ex)
        {
            HostLog.Write($"[protocol] {ex.Code}: {ex.Message}");
            Send(Outbound.Error(ex.Code, ex.Message, ex.NodeId));

            if (ex.IsFatal)
            {
                _dispatcher.TryEnqueue(() => Shutdown(1));
            }

            return;
        }
        catch (Exception ex)
        {
            // GetDouble 都可能抛别的异常。让它逃出读线程会被收尾成 Closed，
            HostLog.Write(ex, "[protocol] 解析异常");
            Send(Outbound.Error("bad-json", $"消息无法解析: {ex.Message}", null));
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            try
            {
                Handle(message);
            }
            catch (Exception ex)
            {
                HostLog.Write(ex, "[session] 处理消息失败");
                Send(Outbound.Error("internal", $"处理 {message.GetType().Name} 失败: {ex.Message}", null));
            }
        });
    }

    private void Handle(InboundMessage message)
    {
        if (_closed)
        {
            return;
        }

        if (!_handshaken)
        {
            HandleHandshake(message);
            return;
        }

        switch (message)
        {
            case ImportPuiMessage importPui:
                ApplyImportPui(importPui);
                break;

            case RenderMessage render:
            {
                // 新 session 的 render 就是「开一扇新窗口」；main 复用启动时那扇
                var context = _contexts.TryGetValue(render.Session, out var existing)
                    ? existing
                    : CreateWindow(render.Session, render.Window);

                context.Rev = render.Rev;
                context.RootId = render.Root;
                // 窗口能力（最大化/最小化）由 ApplyWindowSpec 在成功落地窗口属性时一并交还，
                // 渲染失败时窗口保持加载态的小尺寸——那里能最大化毫无意义。

                // 上游误判渲染成功（错误页被当成正常界面）。只有成功才回执。
                if (context.Renderer.Render(render))
                {
                    // main 复用的是 App.xaml.cs 启动时那扇窗口：加载阶段它是原生系统
                    // 再摘系统标题栏——早了会出现「系统栏已摘、自绘栏还没画」的空窗，
                    // 用户看到一瞬没标题栏。非 main 窗口在 CreateWindow 里已做过。
                    if (ReferenceEquals(context, _main) && !context.FirstRenderNotified)
                    {
                        CustomChrome.EnableBackdrop(context.Window);
                        CustomChrome.Enable(context.Window);
                    }

                    Send(Outbound.Ack(render.Rev));

                    if (!context.FirstRenderNotified)
                    {
                        context.FirstRenderNotified = true;

                        // 首帧落地了，强制发一次「原地移动」通知，让框架把
                        // 最大化图标、圆角、拖动基准这些状态重新算一遍。
                        CustomChrome.NotifyMove(context.Window);

                        if (ReferenceEquals(context, _main))
                        {
                            FirstRenderApplied?.Invoke();
                        }
                    }
                }

                break;
            }

            case PatchMessage patch:
            {
                var context = Context(patch.Session);
                if (context is null)
                {
                    break;
                }

                context.Rev = patch.Rev;
                context.Renderer.Apply(patch);
                // 却要为每条付出一次 JSON 构造 + 管道 Flush + 对端 decode + 队列。
                break;
            }

            case InvokeMessage invoke:
                HandleInvoke(invoke);
                break;

            case QueryMessage query:
                HandleQuery(query);
                break;

            case TemplateDefineMessage templateDefine:
                TemplateRegistry.Define(templateDefine.Name, templateDefine.Nodes);
                break;

            case TemplateInstanceMessage templateInstance:
                HandleTemplateInstance(templateInstance);
                break;

            case MicroMessage micro:
            {
                var context = Context(micro.Session, micro.Node);
                if (context is not null)
                {
                    context.Micro.Run(micro);
                }
                break;
            }

            case WindowActionMessage windowAction:
                HandleWindowAction(windowAction);
                break;

            case TrayMessage tray:
                HandleTray(tray);
                break;

            case UnknownMessage unknown:
                Warn($"宿主不支持消息 op \"{unknown.Op}\"，已忽略（建议同步升级宿主）");
                break;

            case DialogMessage dialog:
                // 模态对话框关闭后 Python 侧不做任何同步等待，回 ack 没有意义；
                // 协议 2.2 也写明 dialog 不回 ack（它在 ShowDialog 里才结束时，
                // 这条 ack 已经晚到，纯属多一条出站流量）。
                ShowDialog(dialog);
                break;

            case MessageBoxMessage messageBox:
                ShowMessageBox(messageBox);
                break;

            case FontDialogMessage fontDialog:
                ShowFontDialog(fontDialog);
                break;

            case InputDialogMessage inputDialog:
                ShowInputDialog(inputDialog);
                break;

            case ClipboardMessage clipboard:
                HandleClipboard(clipboard);
                break;

            case SetStyleSheetMessage stylesheet:
            {
                _styles.SetStyleSheet(stylesheet.Text);
                foreach (var issue in _styles.Issues)
                {
                    Warn($"样式表第 {issue.Line} 行：{issue.Message}");
                }
                foreach (var context in _contexts.Values)
                {
                    context.Renderer.RefreshStyles();
                }
                break;
            }

            case FileDialogMessage fileDialog:
                ShowFileDialog(fileDialog);
                break;

            case CloseMessage close:
                Shutdown(close.Code);
                break;

            case HelloMessage:
                Send(Outbound.Error("bad-protocol", "重复的 hello 消息", null));
                break;
        }
    }

    private void ApplyImportPui(ImportPuiMessage message)
    {
        try
        {
            var json = File.ReadAllText(message.Path, Encoding.UTF8);
            var render = Inbound.ParsePui(json);
            HostLog.Write($"[pui] import {message.Path} nodes={render.Nodes.Count} root={render.Root}");
            Handle(render);
            // 只有根节点真的落地了才回报清单；render 失败时它自己已经发了 error
            if (_contexts.TryGetValue(render.Session, out var ctx)
                && ctx.Renderer.TryGetElement(render.Root, out _))
            {
                Send(Outbound.PuiImported(
                    message.Path, render.Session, render.Root, render.Nodes,
                    render.Callbacks ?? new List<string>()));
            }
        }
        catch (Exception ex)
        {
            HostLog.Write(ex, $"[pui] 导入失败: {message.Path}");
            Send(Outbound.Error("pui-import-failed", $"导入 .pui 失败: {ex.Message}", null));
        }
    }

    private void HandleHandshake(InboundMessage message)
    {
        if (message is not HelloMessage hello)
        {
            HostLog.Write("first message is not hello, aborting");
            Send(Outbound.Error("bad-protocol", "首条消息必须是 hello", null));
            Shutdown(1);
            return;
        }

        if (hello.Protocol != Wire.Version)
        {
            HostLog.Write($"protocol mismatch: client={hello.Protocol} host={Wire.Version}");
            Send(Outbound.Error(
                "version-mismatch",
                $"协议版本不匹配：客户端 {hello.Protocol}，宿主 {Wire.Version}",
                null));
            Shutdown(1);
            return;
        }

        L10n.SetLang(hello.Lang);
        _handshaken = true;
        HostLog.Write($"handshake ok (client={hello.Client} pid={hello.Pid} lang={L10n.Lang})");

        Send(Outbound.Ready(Capabilities.DescribeOs(), Capabilities.Detect()));
    }

    private void HandleInvoke(InvokeMessage invoke)
    {
        var ctx = Context(invoke.Session, invoke.Id);
        if (ctx is null)
        {
            return;
        }

        if (TryWindowInvoke(invoke.Method, invoke.Args, ctx))
        {
            return;
        }

        if (!ctx.Renderer.TryGetElement(invoke.Id, out var element))
        {
            Send(Outbound.Error("unknown-node", $"invoke 的目标不存在: {invoke.Id}", invoke.Id));
            return;
        }

        try
        {
            switch (invoke.Method)
            {
                case "focus":
                    if (element is Control control)
                    {
                        control.Focus(FocusState.Programmatic);
                    }
                    else
                    {
                        element.Focus(FocusState.Programmatic);
                    }

                    break;

                case "select_all":
                    switch (element)
                    {
                        case TextBox box:
                            box.SelectAll();
                            break;
                        case PasswordBox passwordBox:
                            passwordBox.SelectAll();
                            break;
                        case RichEditBox richBox:
                            richBox.Document.Selection.Expand(Microsoft.UI.Text.TextRangeUnit.Story);
                            break;
                    }

                    break;

                case "select_tab":
                    HandleSelectTab(invoke, element);
                    break;

                case "scroll_to":
                    var index = ValueParsers.AsInt(invoke.Args?["index"]) ?? 0;
                    // ListViewBase 同时覆盖 ListView 和 GridView
                    if (element is ListViewBase list && list.Items.Count > index && index >= 0)
                    {
                        list.ScrollIntoView(list.Items[index]);
                    }

                    break;

                case "play":
                    if (element is MediaPlayerElement playMedia)
                    {
                        playMedia.MediaPlayer?.Play();
                    }

                    break;

                case "pause":
                    if (element is MediaPlayerElement pauseMedia)
                    {
                        pauseMedia.MediaPlayer?.Pause();
                    }

                    break;

                case "stop":
                    if (element is MediaPlayerElement stopMedia
                        && stopMedia.MediaPlayer is { } stopPlayer)
                    {
                        stopPlayer.Pause();
                        stopPlayer.PlaybackSession.Position = TimeSpan.Zero;
                    }

                    break;

                case "seek":
                    if (element is MediaPlayerElement seekMedia
                        && seekMedia.MediaPlayer is { } seekPlayer)
                    {
                        var seconds = ValueParsers.AsDouble(invoke.Args?["seconds"]) ?? 0;
                        seekPlayer.PlaybackSession.Position =
                            TimeSpan.FromSeconds(Math.Max(0, seconds));
                    }

                    break;

                // WebView2 的导航动作。降级占位是 Border，匹配不上就静默跳过：
                // 运行时都没装，刷新/后退本来也没有意义。
                case "navigate":
                    if (element is WebView2 navigateWeb
                        && ValueParsers.AsString(invoke.Args?["url"]) is { } url
                        && Uri.TryCreate(url, UriKind.Absolute, out var target))
                    {
                        navigateWeb.Source = target;
                    }

                    break;

                case "navigate_to_string":
                    if (element is WebView2 htmlWeb
                        && ValueParsers.AsString(invoke.Args?["html"]) is { } html)
                    {
                        // 冷启动时 CoreWebView2 可能还没好，直接调会抛异常，见下方 helper
                        _ = NavigateToStringAsync(htmlWeb, html, invoke.Id);
                    }

                    break;

                case "reload":
                    if (element is WebView2 reloadWeb)
                    {
                        reloadWeb.Reload();
                    }

                    break;

                case "go_back":
                    if (element is WebView2 backWeb && backWeb.CanGoBack)
                    {
                        backWeb.GoBack();
                    }

                    break;

                case "go_forward":
                    if (element is WebView2 forwardWeb && forwardWeb.CanGoForward)
                    {
                        forwardWeb.GoForward();
                    }

                    break;

                default:
                    if (!ExtendedInvoke.TryInvoke(
                            element, invoke.Method, invoke.Args, invoke.Id,
                            message => HostLog.Write("[warn] " + message), Emit))
                    {
                        Send(Outbound.Error(
                            "bad-protocol",
                            $"未知的 invoke 方法: {invoke.Method}",
                            invoke.Id));
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Send(Outbound.Error("internal", $"invoke {invoke.Method} 失败: {ex.Message}", invoke.Id));
        }
    }

    private void HandleSelectTab(InvokeMessage invoke, FrameworkElement element)
    {
        if (element is not TabViewItem tab
            || !Context(invoke.Session, invoke.Id)!.Renderer.TryGetOwner(invoke.Id, out var owner)
            || owner is not TabView tabs)
        {
            Send(Outbound.Error(
                "bad-protocol",
                $"select_tab 只能用于 TabPage / PinnedTab，收到 {element.GetType().Name}",
                invoke.Id));
            return;
        }

        var alreadyBound = Context(invoke.Session, invoke.Id)!.Renderer.IsEventBound(invoke.Id, "tabSelected");
        tabs.SelectedItem = tab;

        if (!alreadyBound)
        {
            Emit(
                invoke.Id,
                "tabSelected",
                new JsonObject { ["value"] = ExtendedControls.TabHeaderText(tab) },
                false);
        }
    }

    private bool TryWindowInvoke(string method, JsonObject? args, WindowContext ctx)
    {
        if (method is not ("minimize" or "maximize" or "restore" or "activate" or "start_move" or "move"))
        {
            return false;
        }

        try
        {
            if (method == "move")
            {
                var x = (int)(ValueParsers.AsDouble(args?["x"]) ?? 0);
                var y = (int)(ValueParsers.AsDouble(args?["y"]) ?? 0);
                if (ctx.Renderer.Embedded)
                {
                    EmbeddedWindow.MoveTo(ctx.Window, x, y);
                }
                else
                {
                    ctx.Window.AppWindow?.Move(new Windows.Graphics.PointInt32(x, y));
                }
                return true;
            }

            if (method == "activate")
            {
                ctx.Window.Activate();
                return true;
            }

            if (method == "start_move")
            {
                // 自绘标题栏按下时调用：把「按住标题栏拖动」的流程手动喂给系统，
                // 之后窗口跟随鼠标直到松开左键。
                EmbeddedWindow.StartMove(ctx.Window);
                return true;
            }

            if (ctx.Window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                switch (method)
                {
                    case "minimize": presenter.Minimize(); break;
                    case "maximize": presenter.Maximize(); break;
                    case "restore": presenter.Restore(); break;
                }
            }
        }
        catch (Exception ex)
        {
            Send(Outbound.Error("internal", $"窗口命令 {method} 失败: {ex.Message}", null));
        }

        return true;
    }

    private void HandleQuery(QueryMessage query)
    {
        var ctx = Context(query.Session, query.Node);
        if (ctx is null)
        {
            Send(Outbound.Result(query.Id, false, null, "会话不存在", query.Session));
            return;
        }

        ctx.Renderer.TryGetElement(query.Node, out var element);
        try
        {
            var value = ctx.Queries.Read(element, query.Key, query.Args);
            Send(Outbound.Result(query.Id, true, value, null, query.Session));
        }
        catch (Exception ex)
        {
            Send(Outbound.Result(query.Id, false, null, ex.Message, query.Session));
        }
    }

    private async Task NavigateToStringAsync(WebView2 web, string html, string? nodeId)
    {
        try
        {
            if (web.CoreWebView2 is null)
            {
                await WebView2Runtime.EnsureCore(web);
            }

            web.NavigateToString(html);
        }
        catch (Exception ex)
        {
            HostLog.Write("[webview2] NavigateToString failed: " + ex.Message);
            Send(Outbound.Error("internal", $"navigate_to_string 失败: {ex.Message}", nodeId));
        }
    }

    // 窗口装饰

    // 分两处设置会互相覆盖。

    // 对话框

    private readonly HashSet<string> _dialogSessions = new();

    private async void ShowDialog(DialogMessage message)
    {
        var ctx = Context(message.Session);
        if (ctx is null)
        {
            return;
        }

        if (!_dialogSessions.Add(message.Session))
        {
            Send(Outbound.Error("busy", "该窗口已有对话框未关闭，本次请求被丢弃", null, message.Session));
            return;
        }

        // 窗口 Content 刚切换完的那一帧 XamlRoot 可能还是 null，
        // 此时直接放弃会让「启动后立刻弹提示」这种常见用法莫名失效。
        // 等几帧再取，最多 500ms；ContentDialog 本来就是异步的，等得起。
        var xamlRoot = ctx.Window.Content?.XamlRoot;
        for (var attempt = 0; attempt < 10 && xamlRoot is null; attempt++)
        {
            await Task.Delay(50);
            xamlRoot = ctx.Window.Content?.XamlRoot;
        }

        if (xamlRoot is null)
        {
            _dialogSessions.Remove(message.Session);
            Send(Outbound.Error("internal", "窗口还没有内容，无法显示对话框", null, message.Session));
            return;
        }

        try
        {
            // 这里用图标、颜色和按钮文字把级别显式区分开。
            var kind = (message.Kind ?? "info").ToLowerInvariant();
            var (glyph, accent, buttonText) = kind switch
            {
                "warn" or "warning" => ("\uE7BA", Microsoft.UI.Colors.Orange, "我知道了"),
                "error" => ("\uEA39", Microsoft.UI.Colors.OrangeRed, "关闭"),
                "success" => ("\uE930", Microsoft.UI.Colors.ForestGreen, "好的"),
                _ => ("\uE946", Microsoft.UI.Colors.DodgerBlue, "知道了"),
            };

            var body = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Margin = new Thickness(0, 8, 0, 0),
            };
            body.Children.Add(new FontIcon
            {
                Glyph = glyph,
                FontSize = 26,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(accent),
                VerticalAlignment = VerticalAlignment.Center,
            });
            body.Children.Add(new TextBlock
            {
                Text = message.Body,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 380,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var dialog = new ContentDialog
            {
                Title = string.IsNullOrEmpty(message.Title) ? "提示" : message.Title,
                Content = body,
                CloseButtonText = buttonText,
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot,
            };

            HostLog.Write($"[dialog] show ({kind}): {message.Title} / {message.Body}");
            await dialog.ShowAsync();
            HostLog.Write("[dialog] closed");
        }
        catch (Exception ex)
        {
            HostLog.Write("dialog failed: " + ex.Message);
            Send(Outbound.Error("internal", $"对话框显示失败: {ex.Message}", null));
        }
        finally
        {
            _dialogSessions.Remove(message.Session);
        }
    }

    private void ShowMessageBox(MessageBoxMessage message)
    {
        var cancel = message.Buttons is "yesno" ? "no" : "cancel";
        var box = new Rendering.MessageBoxWindow(
            message.Title, message.Text, message.Buttons, message.Icon, cancel);
        box.Answered += value =>
            Send(Outbound.MessageBoxResult(message.Id, value, message.Session));
        box.Activate();
    }

    private void HandleTemplateInstance(TemplateInstanceMessage message)
    {
        var ctx = Context(message.Session);
        if (ctx is null)
        {
            Send(Outbound.TemplateInstanceResult(message.Id, false, "会话不存在", message.Session));
            return;
        }

        var ok = ctx.Renderer.InstantiateTemplate(message, out var error);
        Send(Outbound.TemplateInstanceResult(message.Id, ok, error, message.Session));
    }

    private void ShowFontDialog(FontDialogMessage message)
    {
        var ctx = Context(message.Session);
        if (ctx is null)
        {
            Send(Outbound.FontDialogResult(message.Id, false, null, 0, false, false,
                "会话不存在", message.Session));
            return;
        }

        // 系统 ChooseFont 是模态的，同一会话串行即可
        if (!_dialogSessions.Add(message.Session))
        {
            Send(Outbound.FontDialogResult(message.Id, false, null, 0, false, false,
                "该窗口已有对话框未关闭", message.Session));
            return;
        }

        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(ctx.Window);
            var dpi = Rendering.SystemDialogs.DpiOf(hwnd);
            var choice = Rendering.SystemDialogs.ChooseFont(
                hwnd, message.Family, message.Size, message.Bold, message.Italic, dpi);
            if (choice is null)
            {
                Send(Outbound.FontDialogResult(message.Id, false, null, 0, false, false,
                    "用户取消", message.Session));
            }
            else
            {
                Send(Outbound.FontDialogResult(message.Id, true, choice.Family, choice.Size,
                    choice.Bold, choice.Italic, session: message.Session));
            }
        }
        catch (Exception ex)
        {
            HostLog.Write("font dialog failed: " + ex.Message);
            Send(Outbound.FontDialogResult(message.Id, false, null, 0, false, false,
                $"字体对话框失败: {ex.Message}", message.Session));
        }
        finally
        {
            _dialogSessions.Remove(message.Session);
        }
    }

    private void ShowInputDialog(InputDialogMessage message)
    {
        var cancel = message.Buttons == "ok" ? "ok" : "cancel";
        var box = new Rendering.InputDialogWindow(
            message.Title, message.Text, message.Buttons, cancel);
        box.Answered += (ok, value) =>
            Send(Outbound.InputDialogResult(message.Id, ok, value, message.Session));
        box.Activate();
    }

    private void HandleClipboard(ClipboardMessage message)
    {
        if (message.Action == "set")
        {
            var error = Rendering.SystemDialogs.SetText(message.Text);
            Send(Outbound.ClipboardResult(
                message.Id, error is null, null, error, message.Session));
            return;
        }

        var readError = Rendering.SystemDialogs.GetText(out var text);
        Send(Outbound.ClipboardResult(
            message.Id, readError is null, readError is null ? text : null,
            readError, message.Session));
    }

    private async void ShowFileDialog(FileDialogMessage message)
    {
        var ctx = Context(message.Session);
        if (ctx is null)
        {
            Send(Outbound.FileDialogResult(message.Id, false, null, "会话不存在", message.Session));
            return;
        }

        // 文件选择器是独立窗口，按会话串行即可，不同窗口可并发
        if (!_dialogSessions.Add(message.Session))
        {
            Send(Outbound.FileDialogResult(message.Id, false, null, "该窗口已有对话框未关闭"));
            return;
        }

        try
        {
            var outcome = await SystemFilePicker.ShowAsync(
                ctx.Window,
                message.Mode,
                message.Title,
                message.InitialDir,
                message.Filter,
                message.DefaultName);
            Send(Outbound.FileDialogResult(message.Id, outcome.Ok, outcome.Paths,
                outcome.Ok ? null : "用户取消"));
        }
        catch (Exception ex)
        {
            HostLog.Write("file dialog failed: " + ex.Message);
            Send(Outbound.FileDialogResult(message.Id, false, null, $"文件对话框失败: {ex.Message}"));
        }
        finally
        {
            _dialogSessions.Remove(message.Session);
        }
    }

    private async Task<XamlRoot?> WaitForXamlRootAsync()
    {
        var xamlRoot = _window.Content?.XamlRoot;
        for (var attempt = 0; attempt < 10 && xamlRoot is null; attempt++)
        {
            await Task.Delay(50);
            xamlRoot = _window.Content?.XamlRoot;
        }

        return xamlRoot;
    }

    // 出站

    private void Emit(string nodeId, string eventName, JsonObject? data, bool echo) =>
        Emit("main", nodeId, eventName, data, echo);

    private void Emit(string sessionId, string nodeId, string eventName, JsonObject? data, bool echo)
    {
        if (_closed)
        {
            return;
        }

        if (!_contexts.TryGetValue(sessionId, out var context))
        {
            return;
        }

        Send(Outbound.Event(nodeId, eventName, context.Rev, data, echo, sessionId));
    }

    private void Send(string line)
    {
        HostLog.Trace(">> " + Truncate(line));
        _channel.Send(line);
    }

    // 诊断回传

    private static readonly TimeSpan WarnDedupWindow = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, DateTime> _recentWarnings = new();
    private DateTime _lastWarnCleanup = DateTime.UtcNow;

    private void Warn(string message) => Warn("main", message);

    private void Warn(string sessionId, string message)
    {
        // 日志写在去重**之后**：旧实现放在最前面，渲染循环里同一条告警
        // 每帧产生一次时，回传被挡住了，磁盘写却一次没少。
        if (_closed)
        {
            return;
        }

        var now = DateTime.UtcNow;

        if ((now - _lastWarnCleanup).TotalSeconds > 10)
        {
            _lastWarnCleanup = now;
            var stale = _recentWarnings
                .Where(pair => (now - pair.Value) > TimeSpan.FromSeconds(5))
                .Select(pair => pair.Key)
                .ToList();
            foreach (var key in stale)
            {
                _recentWarnings.Remove(key);
            }
        }

        if (_recentWarnings.TryGetValue(message, out var last)
            && (now - last) < WarnDedupWindow)
        {
            return;
        }

        _recentWarnings[message] = now;
        HostLog.Write("[warn] " + message);
        Send(Outbound.Warning(message, null, sessionId));
    }

    private static string Truncate(string text) =>
        text.Length <= 500 ? text : text[..500] + $"…(+{text.Length - 500})";

    // 关闭

    private void OnInputClosed(string? error)
    {
        if (_closed)
        {
            return;
        }

        HostLog.Write(error is null
            ? "stdin closed (python side exited)"
            : $"stdin closed with error: {error}");

        // 首帧还没出来就断开：界面上什么都没有，直接关窗等于「静默失败」。
        if (!_firstRenderNotified && StartupFailed is not null)
        {
            _dispatcher.TryEnqueue(() => StartupFailed.Invoke(error));
            return;
        }

        // Python 那边没了，界面留着也没意义
        _dispatcher.TryEnqueue(() => Shutdown(0));
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_closed)
        {
            return;
        }

        HostLog.Write("window closed by user");
        _closed = true;
        _channel.Send(Outbound.Bye(_exitCode));
        _channel.Dispose();
        Application.Current.Exit();
    }

    private int _exitCode;

    private void Shutdown(int code)
    {
        if (_closed)
        {
            return;
        }

        _exitCode = code;
        HostLog.Write($"shutdown (code={code})");

        // 清理托盘图标：Shell_NotifyIcon 加的图标不会随进程退出自动消失，
        // 不清会在通知区域留下僵尸图标，直到鼠标移上去才消失。
        foreach (var id in TraySupport.AllIds())
        {
            TraySupport.Destroy(id);
        }

        // 先正常关窗口，让 closing 事件能发出去——Emit 会检查 _closed，
        try
        {
            _window.Close();
        }
        catch (Exception ex)
        {
            HostLog.Write("close window failed: " + ex.Message);
        }

        if (_closed)
        {
            // Closed 事件已经把收尾做完（正常用户关窗走的就是这条路）
            return;
        }

        _closed = true;

        try
        {
            _channel.Send(Outbound.Bye(code));
        }
        catch
        {
        }

        _channel.Dispose();
        Application.Current.Exit();
    }
}
