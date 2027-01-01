using System.Text.Json;
using System.Text.Json.Nodes;

namespace UniieWinUI3.Host.Protocol;

public sealed record OsInfo(string Version, int Build);

public sealed record CapabilitiesInfo(bool Mica, bool Acrylic, bool RoundedCorners, string Backdrop);

public static class Outbound
{
    public static string Ready(OsInfo os, CapabilitiesInfo capabilities) => Serialize(new
    {
        t = "ready",
        protocol = Wire.Version,
        host = Wire.HostId,
        os = new { version = os.Version, build = os.Build },
        capabilities,
    });

    public static string Ack(long rev) => Serialize(new { t = "ack", rev });

    public static string Event(
        string id, string eventName, long rev, JsonObject? data, bool echo, string? session = null) => Serialize(new
    {
        t = "event",
        session = Normalize(session),
        id,
        @event = eventName,
        rev,
        data = SanitizeNonFinite(data),
        echo = echo ? true : (bool?)null,
    });

    public static string Result(
        string id, bool ok, JsonNode? value, string? error = null, string? session = null) => Serialize(new
    {
        t = "result",
        session = Normalize(session),
        id,
        ok,
        value = SanitizeNonFinite(value),
        error = ok ? null : error,
    });

    public static string Warning(string message, string? id = null, string? session = null) => Serialize(new
    {
        t = "warning",
        session = Normalize(session),
        message,
        id,
    });

    public static string MicroDone(string id, bool ok, string? error = null) => Serialize(new
    {
        t = "microDone",
        id,
        ok,
        error,
    });

    public static string MessageBoxResult(string id, string value, string? session = null) =>
        Serialize(new
        {
            t = "messageBoxResult",
            session = Normalize(session),
            id,
            value,
        });

    public static string PuiImported(
        string path, string session, string root, IEnumerable<NodeSpec> nodes,
        IEnumerable<string> callbacks) =>
        Serialize(new
        {
            t = "puiImported",
            session = Normalize(session),
            path,
            root,
            callbacks,
            nodes = nodes.Select(n => new
            {
                id = n.Id,
                type = n.Type,
                children = n.Children,
                events = n.Events,
            }),
        });

    public static string TemplateInstanceResult(
        string id, bool ok, string? error = null, string? session = null) =>
        Serialize(new
        {
            t = "templateInstanceResult",
            session = Normalize(session),
            id,
            ok,
            error = ok ? null : error,
        });

    public static string FontDialogResult(
        string id, bool ok, string? family, double size, bool bold, bool italic,
        string? error = null, string? session = null) =>
        Serialize(new
        {
            t = "fontDialogResult",
            session = Normalize(session),
            id,
            ok,
            family,
            size,
            bold,
            italic,
            error = ok ? null : error,
        });

    public static string InputDialogResult(
        string id, bool ok, string? value, string? session = null) =>
        Serialize(new
        {
            t = "inputDialogResult",
            session = Normalize(session),
            id,
            ok,
            value = ok ? value : null,
        });

    public static string ClipboardResult(
        string id, bool ok, string? text, string? error = null, string? session = null) =>
        Serialize(new
        {
            t = "clipboardResult",
            session = Normalize(session),
            id,
            ok,
            text = ok ? text : null,
            error = ok ? null : error,
        });

    public static string FileDialogResult(
        string id, bool ok, IReadOnlyList<string>? paths, string? error = null, string? session = null) =>
        Serialize(new
        {
            t = "fileDialogResult",
            session = Normalize(session),
            id,
            ok,
            paths = SanitizePaths(ok ? paths : null),
            error = ok ? null : error,
        });

    private static JsonArray? SanitizePaths(IReadOnlyList<string>? paths)
    {
        if (paths is null)
        {
            return null;
        }

        var array = new JsonArray();
        foreach (var path in paths)
        {
            array.Add(path);
        }

        return array;
    }

    public static string Error(string code, string message, string? id = null, string? session = null) => Serialize(new
    {
        t = "error",
        session = Normalize(session),
        code,
        message,
        id,
    });

    public static string Bye(int code) => Serialize(new { t = "bye", code });

    public static string TrayEvent(string id, string what) => Serialize(new
    {
        t = "trayEvent",
        id,
        @event = what,
    });

    public static string WindowClosed(string session, int code) => Serialize(new
    {
        t = "windowClosed",
        session,
        code,
    });

    private static JsonNode? SanitizeNonFinite(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        var clone = node.DeepClone();

        // 顶层就是 NaN 的情况（NumberBox.Value 就是）：Fix 只遍历容器，
        // 不先判一次的话，这个值会原样进 JsonSerializer 然后抛异常。
        if (IsNonFinite(clone))
        {
            return null;
        }

        Fix(clone);
        return clone;
    }

    private static void Fix(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(pair => pair.Key).ToList())
                {
                    var child = obj[key];
                    if (IsNonFinite(child))
                    {
                        obj[key] = null;
                    }
                    else if (child is not null)
                    {
                        Fix(child);
                    }
                }

                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var child = array[i];
                    if (IsNonFinite(child))
                    {
                        array[i] = null;
                    }
                    else if (child is not null)
                    {
                        Fix(child);
                    }
                }

                break;
        }
    }

    private static bool IsNonFinite(JsonNode? node) =>
        node is JsonValue value
        && value.TryGetValue<double>(out var number)
        && !double.IsFinite(number);

    private static string? Normalize(string? session) =>
        string.IsNullOrEmpty(session) || session == "main" ? null : session;

    private static string Serialize<T>(T value) =>
        JsonSerializer.Serialize(value, Wire.Json);
}
