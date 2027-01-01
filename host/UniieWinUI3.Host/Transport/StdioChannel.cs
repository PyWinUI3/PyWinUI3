using System.Text;

namespace UniieWinUI3.Host.Transport;

public sealed class StdioChannel : IDisposable
{
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly object _writeLock = new();
    private Thread? _thread;
    private volatile bool _disposed;

    public event Action<string>? LineReceived;

    public event Action<string?>? Closed;

    public StdioChannel()
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        _reader = new StreamReader(
            Console.OpenStandardInput(),
            utf8,
            detectEncodingFromByteOrderMarks: false);

        _writer = new StreamWriter(Console.OpenStandardOutput(), utf8)
        {
            // 每行都手动 Flush：Python 侧是阻塞读，漏一次 flush 就卡死
            AutoFlush = false,
        };
    }

    public void Start()
    {
        _thread = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "uniiewinui3-stdin",
        };
        _thread.Start();
    }

    private void ReadLoop()
    {
        string? error = null;
        try
        {
            string? line;
            while (!_disposed && (line = _reader.ReadLine()) != null)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                if (Encoding.UTF8.GetByteCount(line) > Protocol.Wire.MaxLineBytes)
                {
                    HostLog.Write($"丢弃超长消息（{line.Length} 字符）");
                    continue;
                }

                LineReceived?.Invoke(line);
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            Closed?.Invoke(error);
        }
    }

    public void Send(string line)
    {
        if (_disposed)
        {
            return;
        }

        lock (_writeLock)
        {
            try
            {
                _writer.Write(line);
                _writer.Write('\n');
                _writer.Flush();
            }
            catch (IOException)
            {
                // 对端已经关了，没什么可做的
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _reader.Dispose();
        }
        catch
        {
        }

        lock (_writeLock)
        {
            try
            {
                _writer.Dispose();
            }
            catch
            {
            }
        }
    }
}
