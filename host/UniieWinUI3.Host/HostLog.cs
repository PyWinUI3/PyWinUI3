using System.Text;

namespace UniieWinUI3.Host;

internal static class HostLog
{
    private static readonly object Gate = new();

    public static string FilePath { get; } =
        Path.Combine(Path.GetTempPath(), $"uniiewinui3-host-{Environment.ProcessId}.log");

    private static StreamWriter? _writer;

    public static bool TraceEnabled { get; } =
        Environment.GetEnvironmentVariable("UNIIEWINUI3_TRACE") == "1";

    private static void EnsureWriter()
    {
        if (_writer is not null)
        {
            return;
        }

        try
        {
            File.WriteAllText(FilePath, "", Encoding.UTF8);
            var stream = new FileStream(
                FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream, new UTF8Encoding(false))
            {
                AutoFlush = false,
            };
        }
        catch
        {
            _writer = null;
        }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            try
            {
                _writer?.Dispose();
            }
            catch
            {
            }

            _writer = null;
            EnsureWriter();
        }
    }

    public static void Write(string message)
    {
        lock (Gate)
        {
            EnsureWriter();
            try
            {
                _writer?.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
                _writer?.Flush();
            }
            catch
            {
            }
        }
    }

    public static void Trace(string message)
    {
        if (TraceEnabled)
        {
            Write(message);
        }
    }

    public static void Write(Exception ex, string context)
    {
        Write($"{context}: {ex.GetType().Name}: {ex.Message}");
        if (ex.StackTrace is { Length: > 0 })
        {
            Write("    " + ex.StackTrace.Replace(Environment.NewLine, Environment.NewLine + "    "));
        }
    }
}
