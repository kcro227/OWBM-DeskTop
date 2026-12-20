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

    private static string? _resolvedDataDir;

    public static string GetDefaultDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_resolvedDataDir))
            return _resolvedDataDir;

        var candidates = new List<string>();
        var envOverride = Environment.GetEnvironmentVariable("OWBM_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envOverride))
            candidates.Add(envOverride.Trim());

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            candidates.Add(Path.Combine(localAppData, "owbm-desktop"));

        candidates.Add(Path.Combine(AppContext.BaseDirectory, ".owbm-data"));
        candidates.Add(Path.Combine(Path.GetTempPath(), "owbm-desktop"));

        foreach (var dir in candidates)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".write-probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                _resolvedDataDir = dir;
                return dir;
            }
            catch
            {
                // Try next writable directory fallback
            }
        }

        _resolvedDataDir = Path.Combine(AppContext.BaseDirectory, ".owbm-data");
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

    public string SettingsFilePath { get; }

    public SettingsStore(string? filePath = null)
    {
        SettingsFilePath = filePath ?? Path.Combine(AppSettings.GetDefaultDataDirectory(), "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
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
