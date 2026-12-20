namespace Owbm.Core.Platform;

public static class WslPathHelper
{
    public static string ToWindowsUncPath(string wslDistro, string linuxPath)
    {
        if (string.IsNullOrWhiteSpace(wslDistro) || string.IsNullOrWhiteSpace(linuxPath))
            return string.Empty;

        var trimmed = linuxPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            return trimmed;

        var normalized = trimmed.TrimStart('/').Replace('/', '\\');
        return $@"\\wsl.localhost\{wslDistro}\{normalized}";
    }

    public static string ShellQuoteSingle(string value)
        => "'" + value.Replace("'", "'\"'\"'") + "'";

    public static string StripNuls(string raw)
        => string.IsNullOrEmpty(raw) ? string.Empty : raw.Replace("\0", string.Empty);

    /// <summary>
    /// Decodes raw wsl.exe output bytes: wsl.exe internal errors are UTF-16LE (contain NUL bytes),
    /// whereas Linux commands emit UTF-8.
    /// </summary>
    public static string DecodeWslBytes(byte[] bytes)
    {
        if (bytes.Length == 0)
            return string.Empty;
        if (bytes.Length >= 2 && bytes.Contains((byte)0))
        {
            return System.Text.Encoding.Unicode.GetString(bytes).TrimStart('\uFEFF');
        }
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
