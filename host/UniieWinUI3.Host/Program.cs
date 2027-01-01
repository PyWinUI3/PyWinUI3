using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace UniieWinUI3.Host;

public static class Program
{
    internal static string LogPath => HostLog.FilePath;

    internal static void Log(string message) => HostLog.Write(message);

    [STAThread]
    private static void Main(string[] args)
    {
        HostLog.Reset();

        Log($"args: {string.Join(' ', args)}");
        Log($"os: {Environment.OSVersion.VersionString}");

        try
        {
            Log("step 1: InitializeComWrappers");
            WinRT.ComWrappersSupport.InitializeComWrappers();

            Log("step 2: Application.Start");
            Application.Start(callbackParams =>
            {
                Log("step 3: inside callback");

                var queue = DispatcherQueue.GetForCurrentThread();
                Log($"step 4: dispatcher queue = {(queue is null ? "NULL" : "ok")}");
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(queue));

                Log("step 5: new HostApp");
                _ = new HostApp();
                Log("step 6: HostApp constructed");
            });

            Log("step 7: Application.Start returned");
        }
        catch (Exception ex)
        {
            Log("FATAL: " + ex);
            throw;
        }
    }
}

// InitializeComponent 和类型元数据提供器。
