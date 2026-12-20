using System.IO.Compression;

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

    /// <summary>
    /// Converts a Windows drive path (e.g. `B:\backup\owbm`), a WSL UNC path
    /// (`\\wsl.localhost\openwrt\home\...` / `\\wsl$\openwrt\...`), or an existing Linux/relative path
    /// into a Linux path suitable for local WSL owbmd. Returns false for non-local network UNC shares
    /// like `\\nas.lan\...` (which should be uploaded via HTTP instead).
    /// </summary>
    public static bool TryWindowsToWslPath(string rawPath, string wslDistro, out string linuxPath)
    {
        linuxPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        var trimmed = rawPath.Trim().Trim('"', '\'').Trim();
        if (trimmed.Length == 0)
            return false;

        // Already a Linux absolute path or relative path (no backslash and no drive colon)
        if (!trimmed.Contains('\\') && !(trimmed.Length >= 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':'))
        {
            linuxPath = trimmed;
            return true;
        }

        // \\wsl.localhost\<distro>\... or \\wsl$\<distro>\...
        string[] wslPrefixes = [@"\\wsl.localhost\", @"\\wsl$\", "//wsl.localhost/", "//wsl$/"];
        foreach (var prefix in wslPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = trimmed[prefix.Length..].Replace('\\', '/');
                var slash = rest.IndexOf('/');
                var distro = slash >= 0 ? rest[..slash] : rest;
                if (!string.IsNullOrWhiteSpace(wslDistro)
                    && !string.Equals(distro, wslDistro, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                linuxPath = slash >= 0 ? "/" + rest[(slash + 1)..].TrimStart('/') : "/";
                return true;
            }
        }

        // Other UNC network share (e.g. \\nas.lan\NVME\...) -> not locally mounted under /mnt/<letter>
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return false;

        // Local Windows drive letter: C:\... or B:/...
        if (trimmed.Length >= 2
            && char.IsAsciiLetter(trimmed[0])
            && trimmed[1] == ':'
            && (trimmed.Length == 2 || trimmed[2] == '\\' || trimmed[2] == '/'))
        {
            var drive = char.ToLowerInvariant(trimmed[0]);
            var tail = trimmed.Length > 2
                ? trimmed[2..].Replace('\\', '/').TrimStart('/')
                : string.Empty;
            linuxPath = string.IsNullOrEmpty(tail) ? $"/mnt/{drive}" : $"/mnt/{drive}/{tail}";
            return true;
        }

        linuxPath = trimmed.Replace('\\', '/');
        return true;
    }

    /// <summary>
    /// Packs a local Windows directory (e.g., an `owbm export` folder) into an in-memory ZIP archive
    /// using POSIX `/` entry separators so Linux `unzip` extracts nested paths cleanly.
    /// </summary>
    public static byte[] CreateZipBytesFromDirectory(string sourceDirectory)
    {
        if (!Directory.Exists(sourceDirectory))
            throw new DirectoryNotFoundException($"目录不存在：{sourceDirectory}");

        var rootFull = Path.GetFullPath(sourceDirectory);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.EnumerateFiles(rootFull, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
                var entry = archive.CreateEntry(rel, CompressionLevel.Optimal);
                using var src = File.OpenRead(file);
                using var dst = entry.Open();
                src.CopyTo(dst);
            }
        }
        return ms.ToArray();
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
