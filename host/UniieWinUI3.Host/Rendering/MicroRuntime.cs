using System.Diagnostics;
using UniieWinUI3.Host;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using UniieWinUI3.Host.Protocol;

namespace UniieWinUI3.Host.Rendering;

internal sealed class MicroRuntime
{
    public const int MaxOps = 64;
    public const int MaxDurationMs = 5000;
    public const int MaxSetKeys = 32;
    public const int MaxSteps = 1000;

    private static readonly HashSet<string> AnimProps =
        new(StringComparer.Ordinal) { "width", "height", "opacity" };

    private readonly FormRenderer _renderer;
    private readonly Action<string, string, JsonObject?, bool> _emit;
    private readonly Action<string> _send;
    private readonly Dictionary<string, int> _generation = new(StringComparer.Ordinal);

    public MicroRuntime(
        FormRenderer renderer,
        Action<string, string, JsonObject?, bool> emit,
        Action<string> send)
    {
        _renderer = renderer;
        _emit = emit;
        _send = send;
    }

    public void Run(MicroMessage message) => _ = ExecuteAsync(message);

    private async Task ExecuteAsync(MicroMessage message)
    {
        string? error = null;
        var superseded = false;

        try
        {
            if (message.Program.Count is 0 or > MaxOps)
            {
                throw new InvalidOperationException(L.Fmt("micro program 指令数必须在 1..{0}", MaxOps));
            }

            if (!_renderer.TryGetElement(message.Node, out var element))
            {
                throw new InvalidOperationException(L.Fmt("micro 的目标节点不存在: {0}", message.Node));
            }

            CompactRegistry();

            var generation = _generation.TryGetValue(message.Node, out var previous)
                ? previous + 1
                : 1;
            _generation[message.Node] = generation;

            foreach (var node in message.Program)
            {
                if (_generation[message.Node] != generation)
                {
                    superseded = true;
                    break;
                }

                if (node is not JsonObject op)
                {
                    throw new InvalidOperationException(L.Get("micro 指令必须是对象"));
                }

                switch ((string?)op["i"])
                {
                    case "set":
                        ApplySet(message.Node, op);
                        break;
                    case "animate":
                        await AnimateAsync(element, op, message.Node, generation);
                        break;
                    case "wait":
                        await Task.Delay((int)Clamp(Number(op, "ms", 16), 0, MaxDurationMs));
                        break;
                    case "emit":
                        ApplyEmit(message.Node, op);
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"未知 micro 指令 \"{(string?)op["i"]}\"");
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            HostLog.Write(L.Get("[micro] 执行失败: ") + ex.Message);
        }
        finally
        {
            if (message.Notify)
            {
                if (superseded)
                {
                    error = L.Get("已被同一节点上的新 micro 程序取代");
                }

                _send(Outbound.MicroDone(message.Id, error is null, error));
            }
        }
    }

    private void ApplySet(string nodeId, JsonObject op)
    {
        if (op["props"] is not JsonObject props || props.Count == 0)
        {
            throw new InvalidOperationException(L.Get("set 指令需要非空的 props 对象"));
        }

        if (props.Count > MaxSetKeys)
        {
            throw new InvalidOperationException(L.Fmt("set 指令最多 {0} 个属性", MaxSetKeys));
        }

        if (props.ContainsKey("events"))
        {
            throw new InvalidOperationException(L.Get("micro set 不允许修改 events"));
        }

        _renderer.ApplyMicroProps(nodeId, props);
    }

    private void ApplyEmit(string nodeId, JsonObject op)
    {
        var name = (string?)op["event"] ?? "microStep";
        if (name.Length is 0 or > 64)
        {
            throw new InvalidOperationException(L.Get("emit 的 event 名长度必须在 1..64"));
        }

        _emit(nodeId, name, op["data"] as JsonObject, false);
    }

    private async Task AnimateAsync(
        FrameworkElement element,
        JsonObject op,
        string nodeId,
        int generation)
    {
        var prop = (string?)op["prop"] ?? "";
        if (!AnimProps.Contains(prop))
        {
            throw new InvalidOperationException(
                L.Fmt("micro animate 只允许 {0}，收到 \"{1}\"", string.Join("/", AnimProps), prop));
        }

        var to = Number(op, "to", 0);
        var duration = Clamp(Number(op, "ms", 320), 1, MaxDurationMs);
        var steps = (int)Clamp(Number(op, "steps", 100), 1, MaxSteps);
        var divisor = Clamp(Number(op, "divisor", 15), 1.01, 100);
        var stepMs = Math.Max(0.1, duration / steps);

        var start = ReadNumber(element, prop);
        var clock = Stopwatch.StartNew();
        var lastStep = 0;

        while (lastStep < steps)
        {
            await Task.Delay(16);

            if (_generation[nodeId] != generation)
            {
                return;
            }

            var step = Math.Min(steps, (int)(clock.Elapsed.TotalMilliseconds / stepMs));
            if (step <= lastStep)
            {
                continue;
            }

            lastStep = step;
            var value = to - (to - start) * Math.Pow(1.0 - 1.0 / divisor, step);
            WriteNumber(element, prop, Math.Round(value, 2));
        }

        if (_generation[nodeId] != generation)
        {
            return;
        }

        WriteNumber(element, prop, to);
    }

    private void CompactRegistry()
    {
        if (_generation.Count <= 256)
        {
            return;
        }

        var stale = new List<string>();
        foreach (var pair in _generation)
        {
            if (!_renderer.TryGetElement(pair.Key, out _))
            {
                stale.Add(pair.Key);
            }
        }

        foreach (var id in stale)
        {
            _generation.Remove(id);
        }
    }

    private static double Number(JsonObject op, string key, double fallback)
    {
        var node = op[key];
        if (node is null)
        {
            return fallback;
        }

        if (node is not JsonValue value || !value.TryGetValue<double>(out var number))
        {
            throw new InvalidOperationException(L.Fmt("micro 字段 \"{0}\" 必须是数字", key));
        }

        if (double.IsNaN(number) || double.IsInfinity(number) || Math.Abs(number) > 1_000_000)
        {
            throw new InvalidOperationException(L.Fmt("micro 字段 \"{0}\" 超出允许范围", key));
        }

        return number;
    }

    private static double Clamp(double value, double min, double max) =>
        Math.Min(max, Math.Max(min, value));

    private static double ReadNumber(FrameworkElement element, string prop) => prop switch
    {
        "width" => double.IsNaN(element.Width) ? element.ActualWidth : element.Width,
        "height" => double.IsNaN(element.Height) ? element.ActualHeight : element.Height,
        "opacity" => element.Opacity,
        _ => 0,
    };

    private static void WriteNumber(FrameworkElement element, string prop, double value)
    {
        switch (prop)
        {
            case "width": element.Width = Math.Max(0, value); break;
            case "height": element.Height = Math.Max(0, value); break;
            case "opacity": element.Opacity = Math.Clamp(value, 0, 1); break;
        }
    }
}
