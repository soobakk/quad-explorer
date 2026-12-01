using Microsoft.UI.Xaml;

namespace QuadExplorer;

public partial class App : Application
{
    public static MainWindow? Main { get; private set; }

    public App()
    {
        InitializeComponent();
        Log.Trace("app start");
        // 셸 응답을 기다리며 막히는 작업이 있어도 폴더 읽기가 스레드 늘어나기(0.5초 간격)를 기다리지 않게
        ThreadPool.GetMinThreads(out int w, out int io);
        ThreadPool.SetMinThreads(Math.Max(w, 16), io);
        UnhandledException += (s, e) => { Log.Crash("UI", e.Exception); Log.Trace("UNHANDLED " + e.Exception?.GetType().Name + ": " + e.Message); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Crash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (s, e) => { Log.Crash("Task", e.Exception); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            DebugSettings.BindingFailed += (s, e) => Log.Trace("binding failed: " + e.Message);
            DebugSettings.XamlResourceReferenceFailed += (s, e) => Log.Trace("resource failed: " + e.Message);
            Main = new MainWindow();
            Log.Trace("window created");
            Main.Activate();
            // QuadExplorer.exe --space "폴더" → 용량 그래프 바로 열기
            var cl = Environment.GetCommandLineArgs();
            int si = Array.IndexOf(cl, "--space");
            if (si >= 0 && si + 1 < cl.Length && Directory.Exists(cl[si + 1])) SpaceWindow.Open(cl[si + 1], null);
        }
        catch (Exception ex)
        {
            Log.Crash("Launch", ex);
            throw;
        }
    }
}

public static class Log
{
    static readonly object Gate = new();
    static readonly string TracePath = Path.Combine(AppContext.BaseDirectory, "trace.log");
    static bool started;
    /// <summary>마지막으로 한 동작 기록 (크래시 원인 추적용). 실행할 때마다 새로 씀.</summary>
    public static void Trace(string msg)
    {
        try
        {
            lock (Gate)
            {
                if (!started) { started = true; File.WriteAllText(TracePath, ""); }
                File.AppendAllText(TracePath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\r\n");
            }
        }
        catch { }
    }
    public static void Crash(string where, Exception? ex)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"),
                    $"[{DateTime.Now:HH:mm:ss}] {where}: {ex}\r\n\r\n");
        }
        catch { }
    }
}
