using System.Diagnostics;

namespace Owbm.Desktop.Platform.Windows;

public static class WindowsShellHelper
{
    public static void OpenDirectoryInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    public static void RevealFileInExplorer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    public static void ShowToastNotification(string title, string message)
    {
        if (!OperatingSystem.IsWindows())
            return;

        _ = Task.Run(() =>
        {
            try
            {
                var safeTitle = EscapeXml(title);
                var safeBody = EscapeXml(message);
                var psScript =
                    "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null\n" +
                    "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null\n" +
                    "$xml = @'\n" +
                    $"<toast><visual><binding template=\"ToastText02\"><text id=\"1\">{safeTitle}</text><text id=\"2\">{safeBody}</text></binding></visual></toast>\n" +
                    "'@\n" +
                    "$doc = New-Object Windows.Data.Xml.Dom.XmlDocument\n" +
                    "$doc.LoadXml($xml)\n" +
                    "$toast = [Windows.UI.Notifications.ToastNotification]::new($doc)\n" +
                    "$aumid = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe'\n" +
                    "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($aumid).Show($toast)\n";

                var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(psScript));
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                proc?.WaitForExit(4000);
            }
            catch { }
        });
    }

    private static string EscapeXml(string s)
        => s.Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&apos;");
}
