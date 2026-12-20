using System.Runtime.InteropServices;
using Avalonia;

namespace Owbm.Desktop;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                ReportStartupCrash(ex);
        };

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            ReportStartupCrash(ex);
            Environment.ExitCode = 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void ReportStartupCrash(Exception ex)
    {
        var text = $"[{DateTimeOffset.Now:O}] owbm-desktop 发生未处理异常:\r\n{ex}\r\n";
        try { Console.Error.WriteLine(text); } catch { }
        try
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "owbm-desktop-crash.log");
            File.AppendAllText(logPath, text + "\r\n");
        }
        catch { }

        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("OWBM_NO_CRASH_DIALOG") != "1")
        {
            try
            {
                MessageBoxW(
                    IntPtr.Zero,
                    $"owbm-desktop 启动或运行遇到异常：\n\n{ex.GetType().Name}: {ex.Message}\n\n详细堆栈已写入程序目录 owbm-desktop-crash.log。",
                    "owbm-desktop 异常",
                    0x10);
            }
            catch { }
        }
    }
}
