using System.Text.Json;
using System.Text.Json.Serialization;
using Owbm.Protocol;

namespace Owbm.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConnectionKind
{
    LocalWsl,
    RemoteLinux
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CloseBehavior
{
    MinimizeToTray,
    ExitFinishBuildThenShutdown,
    ExitCancelBuildImmediately,
    AskWhenBuilding
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemePreference
{
    System,
    Light,
    Dark
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RouterAuthType
{
    Password,
    PrivateKey
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RouterUploadMode
{
    Auto,
    Sftp,
    Scp,
    SshPipe
}

public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "本机 WSL (openwrt)";
    public ConnectionKind Kind { get; set; } = ConnectionKind.LocalWsl;
    public string WslDistro { get; set; } = "openwrt";
    public string WorkspaceRoot { get; set; } = "/home/ikun/openwrt";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = ProtocolConstants.DefaultPort;
    public bool AutoStartWslDaemon { get; set; } = true;
    public ulong IdleTimeoutSeconds { get; set; } = 300;
    public string? ProtectedToken { get; set; }

    [JsonIgnore]
    public string BaseUrl => $"http://{Host}:{Port}";

    public override string ToString() => Name;
}

public sealed class RouterProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "主路由 (ciallo)";
    public string Host { get; set; } = "192.168.110.1";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "root";
    public RouterAuthType AuthType { get; set; } = RouterAuthType.Password;
    public string? ProtectedSecret { get; set; }
    public string? PrivateKeyPath { get; set; }
    public string ExpectedBoardPattern { get; set; } = string.Empty;
    public string RemoteTmpDir { get; set; } = "/tmp";
    public RouterUploadMode UploadMode { get; set; } = RouterUploadMode.Auto;

    public override string ToString() => $"{Name} ({Host}:{Port})";
}

public sealed class AppSettings
{
    public string ActiveProfileId { get; set; } = "default-wsl";
    public List<ConnectionProfile> Profiles { get; set; } = [];
    public List<RouterProfile> Routers { get; set; } = [];
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.AskWhenBuilding;
    public ThemePreference Theme { get; set; } = ThemePreference.Dark;
    public bool UiV2ThemeInitialized { get; set; }
    public double WindowWidth { get; set; } = 1380;
    public double WindowHeight { get; set; } = 860;
    public bool IsWindowMaximized { get; set; }
    public bool IsSidebarCollapsed { get; set; }
    public bool IsPrimarySideBarOpen { get; set; } = true;
    public double WorkbenchSideBarWidth { get; set; } = 268.0;
    public double KconfigTreeWidth { get; set; } = 264.0;
    public double KconfigInspectorWidth { get; set; } = 330.0;
    public double ExtensionsSideBarWidth { get; set; } = 228.0;
    public double LogsListWidth { get; set; } = 286.0;
    public double TerminalSideBarWidth { get; set; } = 236.0;
    public double DeployProfileWidth { get; set; } = 308.0;
    public double SettingsSideBarWidth { get; set; } = 232.0;
    public double LogFontSize { get; set; } = 12.0;
    public double KconfigFontSize { get; set; } = 12.0;
    public double TerminalFontSize { get; set; } = 13.0;
    public bool WrapLogs { get; set; } = true;
    public string LogsDirectory { get; set; } = GetDefaultLogsDirectory();
    public string DefaultDownloadArgs { get; set; } = "-j8 V=s";
    public string DefaultMakeArgs { get; set; } = string.Empty;
    public bool EnableToastNotifications { get; set; } = true;
    public bool AutoSyncAndPruneCliLogs { get; set; } = true;

    private const string DataDirPointerFileName = "owbm-data-dir.txt";
    private static string? _resolvedDataDir;

    /// <summary>
    /// Default portable config directory located inside the program's installation folder.
    /// </summary>
    public static string GetProgramConfigDirectory()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "config"));

    private static string GetLocalAppDataPointerFile()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData)
            ? Path.Combine(Path.GetTempPath(), "owbm-desktop", DataDirPointerFileName)
            : Path.Combine(localAppData, "owbm-desktop", DataDirPointerFileName);
    }

    public static string? ReadCustomDataDirectoryPointer()
    {
        string[] pointerFiles =
        [
            Path.Combine(AppContext.BaseDirectory, DataDirPointerFileName),
            GetLocalAppDataPointerFile()
        ];

        foreach (var pf in pointerFiles)
        {
            try
            {
                if (!File.Exists(pf)) continue;
                var raw = File.ReadAllText(pf).Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                    return Path.GetFullPath(raw);
            }
            catch
            {
                // Ignore unreadable pointer files
            }
        }
        return null;
    }

    public static void SaveCustomDataDirectoryPointer(string? customDir)
    {
        string appPointer = Path.Combine(AppContext.BaseDirectory, DataDirPointerFileName);
        string fallbackPointer = GetLocalAppDataPointerFile();
        string defaultDir = GetProgramConfigDirectory();

        bool isDefault = string.IsNullOrWhiteSpace(customDir)
            || string.Equals(NormalizeDir(customDir), NormalizeDir(defaultDir), StringComparison.OrdinalIgnoreCase);

        if (isDefault)
        {
            try { if (File.Exists(appPointer)) File.Delete(appPointer); } catch { }
            try { if (File.Exists(fallbackPointer)) File.Delete(fallbackPointer); } catch { }
            return;
        }

        string fullPath = Path.GetFullPath(customDir!.Trim());
        try
        {
            File.WriteAllText(appPointer, fullPath);
            // Keep fallback clean if portable pointer succeeded
            try { if (File.Exists(fallbackPointer)) File.Delete(fallbackPointer); } catch { }
            return;
        }
        catch
        {
            // Program install folder may be read-only (e.g. Program Files); store pointer in LocalAppData
        }

        var fallbackDir = Path.GetDirectoryName(fallbackPointer);
        if (!string.IsNullOrWhiteSpace(fallbackDir))
            Directory.CreateDirectory(fallbackDir);
        File.WriteAllText(fallbackPointer, fullPath);
    }

    public static bool TryVerifyWritableDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void SetResolvedDataDirectory(string dir)
    {
        _resolvedDataDir = Path.GetFullPath(dir);
    }

    public static void ResetResolvedDataDirectoryCache()
    {
        _resolvedDataDir = null;
    }

    private static string NormalizeDir(string path)
        => Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static string GetDefaultDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_resolvedDataDir))
            return _resolvedDataDir;

        var candidates = new List<string>();

        // 1. Explicit environment override (CLI / tests)
        var envOverride = Environment.GetEnvironmentVariable("OWBM_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envOverride))
            candidates.Add(envOverride.Trim());

        // 2. User-configured custom config folder pointer (portable or LocalAppData)
        if (string.IsNullOrWhiteSpace(envOverride))
        {
            var customPointer = ReadCustomDataDirectoryPointer();
            if (!string.IsNullOrWhiteSpace(customPointer))
                candidates.Add(customPointer);
        }

        // 3. Default: `config` folder inside the program's installation directory
        candidates.Add(GetProgramConfigDirectory());

        // 4. Fallbacks when install directory is read-only (e.g., C:\Program Files)
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            candidates.Add(Path.Combine(localAppData, "owbm-desktop"));

        candidates.Add(Path.Combine(Path.GetTempPath(), "owbm-desktop"));

        foreach (var dir in candidates)
        {
            if (TryVerifyWritableDirectory(dir))
            {
                _resolvedDataDir = Path.GetFullPath(dir);
                return _resolvedDataDir;
            }
        }

        _resolvedDataDir = GetProgramConfigDirectory();
        return _resolvedDataDir;
    }

    public static string GetDefaultLogsDirectory()
        => Path.Combine(GetDefaultDataDirectory(), "logs");

    public static AppSettings CreateDefault()
    {
        var defProfile = new ConnectionProfile
        {
            Id = "default-wsl",
            Name = "本机 WSL (openwrt)",
            Kind = ConnectionKind.LocalWsl,
            WslDistro = "openwrt",
            WorkspaceRoot = "/home/ikun/openwrt",
            Host = "127.0.0.1",
            Port = ProtocolConstants.DefaultPort,
            AutoStartWslDaemon = true,
            IdleTimeoutSeconds = 300
        };
        return new AppSettings
        {
            ActiveProfileId = defProfile.Id,
            Profiles = [defProfile],
            Routers = [new RouterProfile()],
            CloseBehavior = CloseBehavior.AskWhenBuilding,
            Theme = ThemePreference.Dark,
            UiV2ThemeInitialized = true,
            LogsDirectory = GetDefaultLogsDirectory()
        };
    }

    public ConnectionProfile GetActiveProfile()
        => Profiles.FirstOrDefault(p => p.Id == ActiveProfileId)
           ?? Profiles.FirstOrDefault()
           ?? CreateDefault().Profiles[0];
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly bool _isExplicitFilePath;

    public string SettingsFilePath { get; private set; }
    public string DataDirectory => Path.GetDirectoryName(SettingsFilePath) ?? AppSettings.GetDefaultDataDirectory();

    public SettingsStore(string? filePath = null)
    {
        _isExplicitFilePath = !string.IsNullOrWhiteSpace(filePath);
        SettingsFilePath = _isExplicitFilePath
            ? Path.GetFullPath(filePath!)
            : Path.Combine(AppSettings.GetDefaultDataDirectory(), "settings.json");
    }

    /// <summary>
    /// Relocates the active config directory (settings.json) to a custom path (or back to the
    /// default program install `config` folder) and persists the pointer for subsequent launches.
    /// </summary>
    public void RelocateDataDirectory(string targetDirectory, bool persistPointer = true)
    {
        string fullDir = Path.GetFullPath(
            string.IsNullOrWhiteSpace(targetDirectory)
                ? AppSettings.GetProgramConfigDirectory()
                : targetDirectory.Trim());

        if (!AppSettings.TryVerifyWritableDirectory(fullDir))
            throw new IOException($"无法写入目标配置目录：{fullDir}（请检查路径或写入权限）");

        SettingsFilePath = Path.Combine(fullDir, "settings.json");
        if (!_isExplicitFilePath)
        {
            AppSettings.SetResolvedDataDirectory(fullDir);
            if (persistPointer && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OWBM_DATA_DIR")))
            {
                AppSettings.SaveCustomDataDirectoryPointer(fullDir);
            }
        }
    }

    private void TryMigrateLegacySettingsIfNeeded()
    {
        if (_isExplicitFilePath || File.Exists(SettingsFilePath))
            return;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OWBM_DATA_DIR")))
            return;
        if (!string.IsNullOrWhiteSpace(AppSettings.ReadCustomDataDirectoryPointer()))
            return;

        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData)) return;
            var legacyFile = Path.Combine(localAppData, "owbm-desktop", "settings.json");
            if (!File.Exists(legacyFile)) return;
            if (string.Equals(Path.GetFullPath(legacyFile), Path.GetFullPath(SettingsFilePath), StringComparison.OrdinalIgnoreCase))
                return;

            var dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.Copy(legacyFile, SettingsFilePath, overwrite: false);
        }
        catch
        {
            // Migration is best-effort; never block startup
        }
    }

    public AppSettings Load()
    {
        try
        {
            TryMigrateLegacySettingsIfNeeded();
            if (File.Exists(SettingsFilePath))
            {
                var raw = File.ReadAllText(SettingsFilePath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(raw, JsonOpts);
                if (parsed is not null)
                {
                    if (parsed.Profiles.Count == 0)
                        parsed.Profiles.Add(AppSettings.CreateDefault().Profiles[0]);
                    if (string.IsNullOrWhiteSpace(parsed.LogsDirectory))
                        parsed.LogsDirectory = AppSettings.GetDefaultLogsDirectory();
                    if (!parsed.UiV2ThemeInitialized)
                    {
                        parsed.UiV2ThemeInitialized = true;
                        if (parsed.Theme == ThemePreference.System)
                            parsed.Theme = ThemePreference.Dark;
                        try { Save(parsed); } catch { }
                    }
                    parsed.WindowWidth = Math.Clamp(parsed.WindowWidth, 1040, 3840);
                    parsed.WindowHeight = Math.Clamp(parsed.WindowHeight, 680, 2160);
                    parsed.WorkbenchSideBarWidth = Math.Clamp(parsed.WorkbenchSideBarWidth, 170, 520);
                    parsed.KconfigTreeWidth = Math.Clamp(parsed.KconfigTreeWidth, 170, 520);
                    parsed.KconfigInspectorWidth = Math.Clamp(parsed.KconfigInspectorWidth, 240, 620);
                    parsed.ExtensionsSideBarWidth = Math.Clamp(parsed.ExtensionsSideBarWidth, 170, 440);
                    parsed.LogsListWidth = Math.Clamp(parsed.LogsListWidth, 170, 520);
                    parsed.TerminalSideBarWidth = Math.Clamp(parsed.TerminalSideBarWidth, 170, 460);
                    parsed.DeployProfileWidth = Math.Clamp(parsed.DeployProfileWidth, 220, 520);
                    parsed.SettingsSideBarWidth = Math.Clamp(parsed.SettingsSideBarWidth, 170, 440);
                    parsed.LogFontSize = Math.Clamp(parsed.LogFontSize, 10.0, 22.0);
                    parsed.KconfigFontSize = Math.Clamp(parsed.KconfigFontSize, 10.0, 22.0);
                    parsed.TerminalFontSize = Math.Clamp(parsed.TerminalFontSize, 10.0, 24.0);
                    return parsed;
                }
            }
        }
        catch
        {
            // Fall back to defaults if settings file is corrupted
        }

        var defaults = AppSettings.CreateDefault();
        try
        {
            Save(defaults);
        }
        catch
        {
            // Never crash application startup if settings directory is temporarily non-writable
        }
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(settings, JsonOpts);
        File.WriteAllText(SettingsFilePath, json);
    }
}

public enum SettingsImportMode
{
    MergeProfilesAndRouters,
    ReplaceAll
}

public sealed record SettingsFilePreview(
    string FilePath,
    int ProfileCount,
    int RouterCount,
    ThemePreference Theme,
    CloseBehavior CloseBehavior,
    string LogsDirectory,
    bool ContainsEncryptedSecrets);

public sealed record SettingsImportOutcome(
    AppSettings Settings,
    int ProfilesImported,
    int RoutersImported,
    string Message);

public static class SettingsBackupService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static void ExportToFile(AppSettings settings, string destinationFile, bool includeSecrets = false)
    {
        // Deep-clone via JSON so live settings are never mutated
        var raw = JsonSerializer.Serialize(settings, JsonOpts);
        var copy = JsonSerializer.Deserialize<AppSettings>(raw, JsonOpts) ?? AppSettings.CreateDefault();
        if (!includeSecrets)
        {
            foreach (var p in copy.Profiles)
                p.ProtectedToken = null;
            foreach (var r in copy.Routers)
                r.ProtectedSecret = null;
        }
        var dir = Path.GetDirectoryName(destinationFile);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(destinationFile, JsonSerializer.Serialize(copy, JsonOpts));
    }

    public static SettingsFilePreview PreviewFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"设置文件不存在：{filePath}", filePath);
        var parsed = ParseAndValidate(filePath);
        bool hasSecrets = parsed.Profiles.Any(p => !string.IsNullOrWhiteSpace(p.ProtectedToken))
            || parsed.Routers.Any(r => !string.IsNullOrWhiteSpace(r.ProtectedSecret));
        return new SettingsFilePreview(
            FilePath: Path.GetFullPath(filePath),
            ProfileCount: parsed.Profiles.Count,
            RouterCount: parsed.Routers.Count,
            Theme: parsed.Theme,
            CloseBehavior: parsed.CloseBehavior,
            LogsDirectory: parsed.LogsDirectory ?? string.Empty,
            ContainsEncryptedSecrets: hasSecrets);
    }

    public static SettingsImportOutcome ImportFromFile(
        SettingsStore store,
        AppSettings current,
        string filePath,
        SettingsImportMode mode)
    {
        var incoming = ParseAndValidate(filePath);
        AppSettings result;
        int profilesAdded = 0;
        int routersAdded = 0;

        if (mode == SettingsImportMode.MergeProfilesAndRouters)
        {
            var raw = JsonSerializer.Serialize(current, JsonOpts);
            result = JsonSerializer.Deserialize<AppSettings>(raw, JsonOpts) ?? AppSettings.CreateDefault();

            foreach (var p in incoming.Profiles)
            {
                var existing = result.Profiles.FirstOrDefault(x =>
                    string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(x.Host, p.Host, StringComparison.OrdinalIgnoreCase)
                        && x.Port == p.Port
                        && string.Equals(x.WorkspaceRoot, p.WorkspaceRoot, StringComparison.Ordinal)
                        && x.Kind == p.Kind));
                if (existing is null)
                {
                    result.Profiles.Add(p);
                    profilesAdded++;
                }
            }
            foreach (var r in incoming.Routers)
            {
                var existing = result.Routers.FirstOrDefault(x =>
                    string.Equals(x.Id, r.Id, StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(x.Host, r.Host, StringComparison.OrdinalIgnoreCase)
                        && x.Port == r.Port
                        && string.Equals(x.Username, r.Username, StringComparison.Ordinal)));
                if (existing is null)
                {
                    result.Routers.Add(r);
                    routersAdded++;
                }
            }
        }
        else
        {
            result = incoming;
            if (result.Profiles.Count == 0)
                result.Profiles.Add(AppSettings.CreateDefault().Profiles[0]);
            if (string.IsNullOrWhiteSpace(result.LogsDirectory))
                result.LogsDirectory = current.LogsDirectory;
            profilesAdded = result.Profiles.Count;
            routersAdded = result.Routers.Count;
        }

        result.UiV2ThemeInitialized = true;
        result.WindowWidth = Math.Clamp(result.WindowWidth, 1040, 3840);
        result.WindowHeight = Math.Clamp(result.WindowHeight, 680, 2160);
        result.WorkbenchSideBarWidth = Math.Clamp(result.WorkbenchSideBarWidth, 170, 520);
        result.KconfigTreeWidth = Math.Clamp(result.KconfigTreeWidth, 170, 520);
        result.KconfigInspectorWidth = Math.Clamp(result.KconfigInspectorWidth, 240, 620);
        result.ExtensionsSideBarWidth = Math.Clamp(result.ExtensionsSideBarWidth, 170, 440);
        result.LogsListWidth = Math.Clamp(result.LogsListWidth, 170, 520);
        result.TerminalSideBarWidth = Math.Clamp(result.TerminalSideBarWidth, 170, 460);
        result.DeployProfileWidth = Math.Clamp(result.DeployProfileWidth, 220, 520);
        result.SettingsSideBarWidth = Math.Clamp(result.SettingsSideBarWidth, 170, 440);
        result.LogFontSize = Math.Clamp(result.LogFontSize, 10.0, 22.0);
        result.KconfigFontSize = Math.Clamp(result.KconfigFontSize, 10.0, 22.0);
        result.TerminalFontSize = Math.Clamp(result.TerminalFontSize, 10.0, 24.0);

        store.Save(result);

        var msg = mode == SettingsImportMode.MergeProfilesAndRouters
            ? $"已合并导入客户端设置：新增 {profilesAdded} 个连接 Profile、{routersAdded} 个路由器配置。"
            : $"已完整替换客户端设置：{profilesAdded} 个连接 Profile、{routersAdded} 个路由器配置。";
        return new SettingsImportOutcome(result, profilesAdded, routersAdded, msg);
    }

    private static AppSettings ParseAndValidate(string filePath)
    {
        var raw = File.ReadAllText(filePath);
        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("无效的 JSON 设置文件（根节点不是对象）。");

        bool looksLikeSettings = doc.RootElement.TryGetProperty("Profiles", out _)
            || doc.RootElement.TryGetProperty("profiles", out _)
            || doc.RootElement.TryGetProperty("Theme", out _)
            || doc.RootElement.TryGetProperty("theme", out _)
            || doc.RootElement.TryGetProperty("Routers", out _)
            || doc.RootElement.TryGetProperty("routers", out _);
        if (!looksLikeSettings)
            throw new InvalidDataException("该 JSON 文件不包含 owbm-desktop 设置字段（Profiles / Routers / Theme），请确认是否选错了 manifest.json。");

        var parsed = JsonSerializer.Deserialize<AppSettings>(raw, JsonOpts)
            ?? throw new InvalidDataException("无法解析 settings.json。");
        parsed.Profiles ??= [];
        parsed.Routers ??= [];
        return parsed;
    }
}
