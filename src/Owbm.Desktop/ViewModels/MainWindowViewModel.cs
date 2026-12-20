using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;
using Owbm.Core.Client;
using Owbm.Core.Logs;
using Owbm.Core.Platform;
using Owbm.Core.Security;
using Owbm.Core.Settings;
using Owbm.Desktop.Platform.Windows;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public sealed record LiveLogLine(ulong Seq, string Text, LogLevelDto Level, IBrush Foreground);

public sealed record ArchivedRunRow(ArchivedRunRecord Record)
{
    public string RunId => Record.RunId;
    public string ProfileId => Record.ProfileId;
    public string Title => Record.Title;
    public string OwrtTarget => Record.OwrtTarget;
    public string LogFilePath => Record.LogFilePath;
    public int ErrorCount => Record.ErrorCount;
    public int WarnCount => Record.WarnCount;
    public bool HasErrors => Record.ErrorCount > 0;
    public bool HasWarnings => Record.WarnCount > 0;
    public bool IsSuccess => string.Equals(Record.Status, "succeeded", StringComparison.OrdinalIgnoreCase);
    public bool IsFailed => string.Equals(Record.Status, "failed", StringComparison.OrdinalIgnoreCase);
    public bool IsOtherStatus => !IsSuccess && !IsFailed;
    public string StatusLabel => IsSuccess ? "成功" : IsFailed ? "失败" : Record.Status;
}

public sealed record CommandPaletteItem(
    string Id,
    string Category,
    string Title,
    string Subtitle,
    string Shortcut,
    Action Execute);

public partial class MainWindowViewModel : ObservableObject
{
    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private const int MaxLiveLogLines = 8000;

    private static readonly IBrush BrushSuccess = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush BrushWarning = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush BrushDanger = new SolidColorBrush(Color.Parse("#EF4444"));
    private static readonly IBrush BrushMuted = new SolidColorBrush(Color.Parse("#6B7487"));
    private static readonly IBrush BrushLogInfo = new SolidColorBrush(Color.Parse("#D4DAE6"));
    private static readonly IBrush BrushLogWarn = new SolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly IBrush BrushLogError = new SolidColorBrush(Color.Parse("#F87171"));

    private readonly SettingsStore _settingsStore = new();
    private readonly ClientLogArchive _logArchive;
    private readonly OwbmConnectionSession _session;
    private readonly List<PlatformDto> _allPlatformsCache = [];
    private readonly List<CommandPaletteItem> _allCommandPaletteItems = [];
    private int _connectAttemptId;

    public AppSettings Settings { get; }
    public event Action<ThemePreference>? ThemeChanged;
    public event Action<string>? TrayStatusChanged;
    public Func<string, string, Task<bool>>? RequestConfirmAsync { get; set; }
    public Func<string, string?, Task<string?>>? RequestPickFolderAsync { get; set; }

    // Child ViewModels
    public KconfigViewModel Kconfig { get; }
    public PipelinesViewModel Pipelines { get; }
    public PackagesViewModel Packages { get; }
    public RouterDeployViewModel RouterDeploy { get; }
    public TerminalDrawerViewModel Terminal { get; }
    public ConfigTransferViewModel ConfigTransfer { get; }

    // 6 Core Workspaces + Settings
    [ObservableProperty] private string _selectedNavTag = "workbench";
    public bool IsWorkbenchPage => SelectedNavTag == "workbench";
    public bool IsKconfigPage => SelectedNavTag == "kconfig";
    public bool IsExtensionsPage => SelectedNavTag == "extensions";
    public bool IsLogsPage => SelectedNavTag == "logs";
    public bool IsTerminalPage => SelectedNavTag == "terminal";
    public bool IsDeployPage => SelectedNavTag == "deploy";
    public bool IsSettingsPage => SelectedNavTag == "settings";

    // VS Code Classic Dual-Column Layout: 48px Fixed Activity Bar + Resizable/Collapsible Primary Side Bar
    private string _lastAppliedOwbmTarget = string.Empty;
    private string _lastAppliedOwrtTarget = string.Empty;
    private DateTimeOffset _lastExplicitKconfigReloadUtc = DateTimeOffset.MinValue;
    private bool _isSideBarDragging;

    [ObservableProperty] private bool _isPrimarySideBarOpen = true;
    [ObservableProperty] private double _activeSideBarWidth = 268.0;
    public double EffectiveSideBarWidth => IsPrimarySideBarOpen ? ActiveSideBarWidth : 0.0;
    public bool IsPrimarySideBarCollapsed => !IsPrimarySideBarOpen;

    partial void OnIsPrimarySideBarOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(EffectiveSideBarWidth));
        OnPropertyChanged(nameof(IsPrimarySideBarCollapsed));
        if (!_isSideBarDragging)
        {
            Settings.IsPrimarySideBarOpen = value;
            Settings.IsSidebarCollapsed = !value;
            SaveSettingsSilent();
        }
    }

    partial void OnActiveSideBarWidthChanged(double value)
    {
        OnPropertyChanged(nameof(EffectiveSideBarWidth));
    }

    public double GetDefaultSideBarWidth(string navTag) => navTag switch
    {
        "workbench" => 268.0,
        "kconfig" => 264.0,
        "extensions" => 228.0,
        "logs" => 286.0,
        "terminal" => 236.0,
        "deploy" => 308.0,
        "settings" => 232.0,
        _ => 264.0
    };

    public double GetSavedSideBarWidth(string navTag) => navTag switch
    {
        "workbench" => Settings.WorkbenchSideBarWidth,
        "kconfig" => Settings.KconfigTreeWidth,
        "extensions" => Settings.ExtensionsSideBarWidth,
        "logs" => Settings.LogsListWidth,
        "terminal" => Settings.TerminalSideBarWidth,
        "deploy" => Settings.DeployProfileWidth,
        "settings" => Settings.SettingsSideBarWidth,
        _ => 264.0
    };

    private void SaveSideBarWidthForPage(string navTag, double width)
    {
        double clamped = Math.Round(Math.Clamp(width, 170.0, 520.0));
        switch (navTag)
        {
            case "workbench": Settings.WorkbenchSideBarWidth = clamped; break;
            case "kconfig": Settings.KconfigTreeWidth = clamped; break;
            case "extensions": Settings.ExtensionsSideBarWidth = clamped; break;
            case "logs": Settings.LogsListWidth = clamped; break;
            case "terminal": Settings.TerminalSideBarWidth = clamped; break;
            case "deploy": Settings.DeployProfileWidth = clamped; break;
            case "settings": Settings.SettingsSideBarWidth = clamped; break;
        }
    }

    public void SetSideBarDraggingWidth(double width)
    {
        double clamped = Math.Round(Math.Clamp(width, 170.0, 520.0));
        _isSideBarDragging = true;
        try
        {
            if (!IsPrimarySideBarOpen)
                IsPrimarySideBarOpen = true;
            ActiveSideBarWidth = clamped;
        }
        finally
        {
            _isSideBarDragging = false;
        }
    }

    public void SetSideBarDraggingCollapsed()
    {
        _isSideBarDragging = true;
        try
        {
            if (IsPrimarySideBarOpen)
                IsPrimarySideBarOpen = false;
        }
        finally
        {
            _isSideBarDragging = false;
        }
    }

    public void CommitSideBarLayout()
    {
        Settings.IsPrimarySideBarOpen = IsPrimarySideBarOpen;
        Settings.IsSidebarCollapsed = !IsPrimarySideBarOpen;
        if (IsPrimarySideBarOpen)
            SaveSideBarWidthForPage(SelectedNavTag, ActiveSideBarWidth);
        SaveSettingsSilent();
    }

    public void ResetCurrentSideBarWidth()
    {
        double def = GetDefaultSideBarWidth(SelectedNavTag);
        ActiveSideBarWidth = def;
        IsPrimarySideBarOpen = true;
        SaveSideBarWidthForPage(SelectedNavTag, def);
        SaveSettingsSilent();
    }

    // Theme Quick State
    public bool IsDarkTheme => Settings.Theme != ThemePreference.Light;
    public string ThemeToggleLabel => IsDarkTheme ? "浅色" : "深色";

    // Unified Flat 5-Tab Bar in "扩展与自动化"
    [ObservableProperty] private int _extensionsTabIndex; // 0:Feeds, 1:List, 2:Installed, 3:Pipelines, 4:Scripts
    public bool IsExtTab0 => ExtensionsTabIndex == 0;
    public bool IsExtTab1 => ExtensionsTabIndex == 1;
    public bool IsExtTab2 => ExtensionsTabIndex == 2;
    public bool IsExtTab3 => ExtensionsTabIndex == 3;
    public bool IsExtTab4 => ExtensionsTabIndex == 4;
    public bool IsExtensionsPackagesArea => ExtensionsTabIndex <= 2;
    public bool IsExtensionsPipelinesArea => ExtensionsTabIndex >= 3;

    partial void OnExtensionsTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsExtTab0));
        OnPropertyChanged(nameof(IsExtTab1));
        OnPropertyChanged(nameof(IsExtTab2));
        OnPropertyChanged(nameof(IsExtTab3));
        OnPropertyChanged(nameof(IsExtTab4));
        OnPropertyChanged(nameof(IsExtensionsPackagesArea));
        OnPropertyChanged(nameof(IsExtensionsPipelinesArea));

        if (value <= 2)
        {
            Packages.SelectedTabIndex = value;
        }
        else
        {
            Pipelines.SelectedSubTabIndex = value - 3;
        }
    }

    // Dual-Tab Bar in "日志与产物"
    [ObservableProperty] private int _logsTabIndex; // 0: Archived Logs, 1: Firmware Artifacts
    public bool IsLogsHistoryTab => LogsTabIndex == 0;
    public bool IsLogsArtifactsTab => LogsTabIndex == 1;

    partial void OnLogsTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsLogsHistoryTab));
        OnPropertyChanged(nameof(IsLogsArtifactsTab));
    }

    // Workbench 5-Stage Horizontal Interactive Stepper
    [ObservableProperty] private int _selectedStageIndex = 4; // Default focus: Stage 5 Compile
    public bool IsStage0Selected => SelectedStageIndex == 0;
    public bool IsStage1Selected => SelectedStageIndex == 1;
    public bool IsStage2Selected => SelectedStageIndex == 2;
    public bool IsStage3Selected => SelectedStageIndex == 3;
    public bool IsStage4Selected => SelectedStageIndex == 4;

    partial void OnSelectedStageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsStage0Selected));
        OnPropertyChanged(nameof(IsStage1Selected));
        OnPropertyChanged(nameof(IsStage2Selected));
        OnPropertyChanged(nameof(IsStage3Selected));
        OnPropertyChanged(nameof(IsStage4Selected));
    }

    // JetBrains-style Environment Overlay Modal (Sources + 110+ Platforms)
    [ObservableProperty] private bool _isEnvironmentModalOpen;

    // Unified Configuration Export / Import Center Overlay Modal
    [ObservableProperty] private bool _isConfigTransferModalOpen;

    // VS Code / Cursor Ctrl+K Global Command Palette
    [ObservableProperty] private bool _isCommandPaletteOpen;
    [ObservableProperty] private string _commandPaletteQuery = string.Empty;
    public ObservableCollection<CommandPaletteItem> FilteredCommandPaletteItems { get; } = [];
    [ObservableProperty] private CommandPaletteItem? _selectedCommandPaletteItem;

    partial void OnCommandPaletteQueryChanged(string value) => RebuildFilteredCommandPalette();

    partial void OnSelectedNavTagChanged(string value)
    {
        OnPropertyChanged(nameof(IsWorkbenchPage));
        OnPropertyChanged(nameof(IsKconfigPage));
        OnPropertyChanged(nameof(IsExtensionsPage));
        OnPropertyChanged(nameof(IsLogsPage));
        OnPropertyChanged(nameof(IsTerminalPage));
        OnPropertyChanged(nameof(IsDeployPage));
        OnPropertyChanged(nameof(IsSettingsPage));

        ActiveSideBarWidth = GetSavedSideBarWidth(value);

        if (!IsConnected) return;
        switch (value)
        {
            case "kconfig" when !Kconfig.IsLoaded && !Kconfig.IsBackgroundReloading:
                _ = Kconfig.OpenSessionAsync(false);
                break;
            case "extensions":
                _ = Packages.RefreshAllAsync();
                _ = Pipelines.RefreshAsync();
                break;
        }
    }

    // Connection & Header
    public ObservableCollection<ConnectionProfile> Profiles { get; } = [];
    [ObservableProperty] private ConnectionProfile? _selectedProfile;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _connectionStatusText = "未连接";
    [ObservableProperty] private IBrush _connectionDotBrush = BrushMuted;
    [ObservableProperty] private string _bannerMessage = string.Empty;
    [ObservableProperty] private string _bannerTitle = string.Empty;
    [ObservableProperty] private FAInfoBarSeverity _bannerSeverity = FAInfoBarSeverity.Informational;
    [ObservableProperty] private bool _hasBanner;
    [ObservableProperty] private bool _isExternalBuildActive;
    [ObservableProperty] private string _externalBuildBanner = string.Empty;
    public bool HasAnyBanner => HasBanner || IsExternalBuildActive;

    partial void OnHasBannerChanged(bool value) => OnPropertyChanged(nameof(HasAnyBanner));

    // Host Metrics (Status Bar)
    [ObservableProperty] private string _metricsSummaryText = "CPU -- · RAM -- · Disk --";
    [ObservableProperty] private string _metricsDetailText = "等待服务端遥测…";

    // Workspace Status
    [ObservableProperty] private string _currentOwbmTarget = "未选择";
    [ObservableProperty] private string _currentOwrtTarget = "未选择";
    [ObservableProperty] private string _srcDirText = string.Empty;
    [ObservableProperty] private string _configStateText = "未知";
    [ObservableProperty] private bool _isConfigDirty;
    [ObservableProperty] private string _gitSummaryText = "未读取";
    [ObservableProperty] private string _platformCountSummary = "0 / 0";
    [ObservableProperty] private string _latestFirmwarePath = string.Empty;
    [ObservableProperty] private string _latestFirmwareName = "尚未生成固件";
    public bool HasLatestFirmware => !string.IsNullOrWhiteSpace(LatestFirmwarePath);

    partial void OnLatestFirmwarePathChanged(string value) => OnPropertyChanged(nameof(HasLatestFirmware));

    // Source Targets & Platforms (Inside Environment Modal)
    public ObservableCollection<SourceTargetDto> SourceTargets { get; } = [];
    [ObservableProperty] private SourceTargetDto? _selectedSourceTarget;
    [ObservableProperty] private string _newTargetName = string.Empty;
    [ObservableProperty] private string _newTargetUrl = string.Empty;
    [ObservableProperty] private string _newTargetRevision = "master";
    [ObservableProperty] private string _backupPathInput = "backup/owbm-export";

    public ObservableCollection<PlatformDto> Platforms { get; } = [];
    [ObservableProperty] private PlatformDto? _selectedPlatform;
    [ObservableProperty] private string _platformFilter = string.Empty;
    [ObservableProperty] private bool _archivedPlatformsOnly;
    [ObservableProperty] private bool _switchSaveIfDirty = true;

    partial void OnPlatformFilterChanged(string value) => ApplyPlatformLocalFilter();
    partial void OnArchivedPlatformsOnlyChanged(bool value) => ApplyPlatformLocalFilter();

    // Build Stages
    [ObservableProperty] private string _stageSourceStatus = "未检测";
    [ObservableProperty] private string _stageFeedsStatus = "未检测";
    [ObservableProperty] private string _stageConfigStatus = "未检测";
    [ObservableProperty] private string _stageDownloadStatus = "未检测";
    [ObservableProperty] private string _stageCompileStatus = "未检测";
    [ObservableProperty] private IBrush _stageSourceDotBrush = BrushMuted;
    [ObservableProperty] private IBrush _stageFeedsDotBrush = BrushMuted;
    [ObservableProperty] private IBrush _stageConfigDotBrush = BrushMuted;
    [ObservableProperty] private IBrush _stageDownloadDotBrush = BrushMuted;
    [ObservableProperty] private IBrush _stageCompileDotBrush = BrushMuted;
    [ObservableProperty] private string _downloadArgsInput = "-j8 V=s";
    [ObservableProperty] private string _compileArgsInput = string.Empty;
    [ObservableProperty] private bool _runBuildHooks = true;
    [ObservableProperty] private bool _autoScrollLiveLog = true;
    [ObservableProperty] private bool _wrapLiveLog = true;
    [ObservableProperty] private bool _wrapArchivedLog = true;

    public TextWrapping LiveLogTextWrapping => WrapLiveLog ? TextWrapping.Wrap : TextWrapping.NoWrap;
    public ScrollBarVisibility LiveLogHScroll => WrapLiveLog ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    public TextWrapping ArchivedLogTextWrapping => WrapArchivedLog ? TextWrapping.Wrap : TextWrapping.NoWrap;
    public ScrollBarVisibility ArchivedLogHScroll => WrapArchivedLog ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;

    partial void OnWrapLiveLogChanged(bool value)
    {
        OnPropertyChanged(nameof(LiveLogTextWrapping));
        OnPropertyChanged(nameof(LiveLogHScroll));
        Settings.WrapLogs = value;
        SaveSettingsSilent();
    }

    partial void OnWrapArchivedLogChanged(bool value)
    {
        OnPropertyChanged(nameof(ArchivedLogTextWrapping));
        OnPropertyChanged(nameof(ArchivedLogHScroll));
        Settings.WrapLogs = value;
        SaveSettingsSilent();
    }

    [RelayCommand]
    public void ToggleWrapLiveLog() => WrapLiveLog = !WrapLiveLog;

    [RelayCommand]
    public void ToggleWrapArchivedLog() => WrapArchivedLog = !WrapArchivedLog;

    // Active Task & Live Output (Pinned Tab in Terminal Workspace)
    [ObservableProperty] private TaskSummary? _activeTask;
    public bool HasActiveTask => ActiveTask is not null;
    public bool CanMutateWorkspace => IsConnected && !HasActiveTask && !IsExternalBuildActive;
    [ObservableProperty] private string _activeTaskTitle = "空闲";
    public bool HasLiveLogLines => LiveLogLines.Count > 0;
    public bool IsLiveLogEmpty => LiveLogLines.Count == 0;
    [ObservableProperty] private int _liveErrorCount;
    [ObservableProperty] private int _liveWarnCount;
    [ObservableProperty] private string _liveLogSearchKeyword = string.Empty;
    public ObservableCollection<LiveLogLine> LiveLogLines { get; } = [];
    public IBrush LiveErrorStatusBrush => LiveErrorCount > 0 ? BrushLogError : BrushMuted;
    public IBrush LiveWarnStatusBrush => LiveWarnCount > 0 ? BrushLogWarn : BrushMuted;

    partial void OnLiveErrorCountChanged(int value) => OnPropertyChanged(nameof(LiveErrorStatusBrush));
    partial void OnLiveWarnCountChanged(int value) => OnPropertyChanged(nameof(LiveWarnStatusBrush));

    partial void OnActiveTaskChanged(TaskSummary? value)
    {
        OnPropertyChanged(nameof(HasActiveTask));
        OnPropertyChanged(nameof(CanMutateWorkspace));
        ActiveTaskTitle = value is null
            ? "空闲"
            : $"运行中: {value.Title}";
        TrayStatusChanged?.Invoke(value is null ? "空闲" : $"运行中: {value.Title}");
    }

    partial void OnIsConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanMutateWorkspace));
        OnPropertyChanged(nameof(HasWorkspaceLoaded));
    }

    partial void OnIsExternalBuildActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(CanMutateWorkspace));
        OnPropertyChanged(nameof(HasAnyBanner));
    }

    public bool HasWorkspaceLoaded => IsConnected && CurrentOwbmTarget != "未选择";
    partial void OnCurrentOwbmTargetChanged(string value) => OnPropertyChanged(nameof(HasWorkspaceLoaded));

    // Client Archived Logs & Artifacts
    public ObservableCollection<ArchivedRunRow> ArchivedRuns { get; } = [];
    public ObservableCollection<ArchivedRunRow> RecentArchivedRuns { get; } = [];
    [ObservableProperty] private ArchivedRunRow? _selectedArchivedRun;
    [ObservableProperty] private string _logSearchKeyword = string.Empty;
    [ObservableProperty] private string _logLevelFilter = "all";
    [ObservableProperty] private int _selectedArchivedLogIndex = -1;
    [ObservableProperty] private double _logFontSize = 12.0;
    public string LogFontSizeText => $"{LogFontSize:0}px";
    public bool IsLogFilterAll => LogLevelFilter == "all";
    public bool IsLogFilterWarn => LogLevelFilter == "warn";
    public bool IsLogFilterError => LogLevelFilter == "error";
    public ObservableCollection<string> SelectedArchivedLogLines { get; } = [];
    public ObservableCollection<ArtifactDto> Artifacts { get; } = [];

    partial void OnLogFontSizeChanged(double value)
    {
        OnPropertyChanged(nameof(LogFontSizeText));
        Settings.LogFontSize = value;
        SaveSettingsSilent();
    }

    // Settings Form Fields
    [ObservableProperty] private int _selectedCloseBehaviorIndex;
    [ObservableProperty] private int _selectedThemeIndex;
    [ObservableProperty] private string _settingsConfigDirectory = string.Empty;
    [ObservableProperty] private string _settingsLogsDirectory = string.Empty;
    [ObservableProperty] private int _settingsIdleTimeoutMinutes = 5;
    [ObservableProperty] private bool _settingsEnableToast = true;
    [ObservableProperty] private bool _settingsAutoSyncCliLogs = true;

    // New/Edit Profile Form
    [ObservableProperty] private string _editProfileName = string.Empty;
    [ObservableProperty] private bool _editProfileIsRemote;
    [ObservableProperty] private string _editProfileWslDistro = "openwrt";
    [ObservableProperty] private string _editProfileWorkspaceRoot = "/home/ikun/openwrt";
    [ObservableProperty] private string _editProfileHost = "127.0.0.1";
    [ObservableProperty] private int _editProfilePort = ProtocolConstants.DefaultPort;
    [ObservableProperty] private string _editProfileTokenPlain = string.Empty;

    public MainWindowViewModel()
    {
        Settings = _settingsStore.Load();
        _logArchive = new ClientLogArchive(Settings.LogsDirectory);
        _session = new OwbmConnectionSession(_logArchive);

        _isPrimarySideBarOpen = Settings.IsPrimarySideBarOpen;
        _activeSideBarWidth = GetSavedSideBarWidth(_selectedNavTag);
        _logFontSize = Math.Clamp(Settings.LogFontSize, 10.0, 22.0);
        _wrapLiveLog = Settings.WrapLogs;
        _wrapArchivedLog = Settings.WrapLogs;

        Kconfig = new KconfigViewModel(
            _session,
            () => CanMutateWorkspace,
            SetBanner,
            RefreshAllAsync,
            Settings.KconfigFontSize,
            size =>
            {
                Settings.KconfigFontSize = size;
                SaveSettingsSilent();
            },
            Settings.KconfigInspectorWidth,
            width =>
            {
                Settings.KconfigInspectorWidth = width;
                SaveSettingsSilent();
            });
        Pipelines = new PipelinesViewModel(_session, () => CanMutateWorkspace, SetBanner, OnChildTaskStarted);
        Packages = new PackagesViewModel(_session, () => CanMutateWorkspace, SetBanner, OnChildTaskStarted);
        RouterDeploy = new RouterDeployViewModel(Settings, _settingsStore, _session, SetBanner);
        Terminal = new TerminalDrawerViewModel(
            _session,
            SetBanner,
            Settings.TerminalFontSize,
            size =>
            {
                Settings.TerminalFontSize = size;
                SaveSettingsSilent();
            });
        ConfigTransfer = new ConfigTransferViewModel(
            _session,
            _settingsStore,
            () => Settings,
            () => SelectedProfile,
            () => IsConnected,
            () => CanMutateWorkspace,
            SetBanner,
            async selectedTarget =>
            {
                await RefreshAllAsync();
                _ = Packages.RefreshAllAsync();
                _ = Pipelines.RefreshAsync();
                TriggerAutoKconfigReload(selectedTarget ?? CurrentOwrtTarget);
            },
            async platformId =>
            {
                await RefreshAllAsync();
                TriggerAutoKconfigReload(platformId);
            },
            ApplyImportedClientSettings);

        foreach (var p in Settings.Profiles)
            Profiles.Add(p);
        _selectedProfile = Settings.GetActiveProfile();

        _downloadArgsInput = Settings.DefaultDownloadArgs;
        _compileArgsInput = Settings.DefaultMakeArgs;
        _settingsConfigDirectory = _settingsStore.DataDirectory;
        _settingsLogsDirectory = Settings.LogsDirectory;
        _settingsIdleTimeoutMinutes = (int)Math.Max(0, (_selectedProfile?.IdleTimeoutSeconds ?? 300) / 60);
        _settingsEnableToast = Settings.EnableToastNotifications;
        _settingsAutoSyncCliLogs = Settings.AutoSyncAndPruneCliLogs;
        _selectedCloseBehaviorIndex = (int)Settings.CloseBehavior;
        _selectedThemeIndex = (int)Settings.Theme;
        LoadProfileIntoEditor(_selectedProfile);

        _session.ConnectionStateChanged += (state, msg) =>
            Dispatcher.UIThread.Post(() => HandleConnectionState(state, msg));
        _session.ServerEventReceived += ev =>
            Dispatcher.UIThread.Post(() => HandleServerEvent(ev));
        _session.RunArchived += rec =>
            Dispatcher.UIThread.Post(() =>
            {
                ReloadArchivedRuns();
                SetBanner($"日志已归档至 Windows 本地并通知服务端清理临时缓冲：{rec.RunId}");
            });

        ReloadArchivedRuns();
        LiveLogLines.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasLiveLogLines));
            OnPropertyChanged(nameof(IsLiveLogEmpty));
        };
    }

    public async Task InitializeAsync()
    {
        await ConnectSelectedProfileAsync();
    }

    public void SaveWindowLayout(double width, double height, bool maximized)
    {
        if (!maximized && width >= 1040 && height >= 680)
        {
            Settings.WindowWidth = Math.Round(width);
            Settings.WindowHeight = Math.Round(height);
        }
        Settings.IsWindowMaximized = maximized;
        SaveSettingsSilent();
    }

    private void SaveSettingsSilent()
    {
        try { _settingsStore.Save(Settings); } catch { }
    }

    [RelayCommand]
    public void ToggleSidebar() => IsPrimarySideBarOpen = !IsPrimarySideBarOpen;

    /// <summary>
    /// Exact VS Code Activity Bar click semantics:
    /// - Clicking an inactive icon switches to that workspace and ensures Primary Side Bar is open.
    /// - Clicking the ALREADY-ACTIVE icon toggles Primary Side Bar collapsed/expanded.
    /// </summary>
    [RelayCommand]
    public void SelectActivity(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        if (string.Equals(SelectedNavTag, tag, StringComparison.Ordinal))
        {
            IsPrimarySideBarOpen = !IsPrimarySideBarOpen;
            return;
        }
        SelectedNavTag = tag;
        if (!IsPrimarySideBarOpen)
            IsPrimarySideBarOpen = true;
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        Settings.Theme = Settings.Theme == ThemePreference.Light
            ? ThemePreference.Dark
            : ThemePreference.Light;
        SelectedThemeIndex = (int)Settings.Theme;
        SaveSettingsSilent();
        ThemeChanged?.Invoke(Settings.Theme);
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ThemeToggleLabel));
    }

    [RelayCommand]
    public void SelectExtensionsTab(string idx)
    {
        if (int.TryParse(idx, out var n))
            ExtensionsTabIndex = Math.Clamp(n, 0, 4);
    }

    [RelayCommand]
    public void SelectLogsTab(string idx)
    {
        if (int.TryParse(idx, out var n))
            LogsTabIndex = Math.Clamp(n, 0, 1);
    }

    [RelayCommand]
    public void SelectStage(string idx)
    {
        if (int.TryParse(idx, out var n))
            SelectedStageIndex = Math.Clamp(n, 0, 4);
    }

    [RelayCommand]
    public void OpenEnvironmentModal()
    {
        IsCommandPaletteOpen = false;
        IsConfigTransferModalOpen = false;
        IsEnvironmentModalOpen = true;
        if (IsConnected && _allPlatformsCache.Count == 0)
            _ = ReloadPlatformsAsync();
    }

    [RelayCommand]
    public void CloseEnvironmentModal() => IsEnvironmentModalOpen = false;

    [RelayCommand]
    public void OpenConfigTransferModal(string? tabParam = "0")
    {
        IsCommandPaletteOpen = false;
        IsEnvironmentModalOpen = false;
        int tab = int.TryParse(tabParam, out var idx) ? idx : 0;
        ConfigTransfer.PrepareOpen(tab);
        IsConfigTransferModalOpen = true;
    }

    [RelayCommand]
    public void OpenConfigTransferFromBackupInput()
    {
        IsCommandPaletteOpen = false;
        IsEnvironmentModalOpen = false;
        ConfigTransfer.PrepareOpen(0, BackupPathInput);
        IsConfigTransferModalOpen = true;
        if (IsConnected && !string.IsNullOrWhiteSpace(BackupPathInput))
            _ = ConfigTransfer.ScanImportPreviewAsync();
    }

    [RelayCommand]
    public void CloseConfigTransferModal() => IsConfigTransferModalOpen = false;

    [RelayCommand]
    public void OpenCommandPalette()
    {
        IsEnvironmentModalOpen = false;
        IsConfigTransferModalOpen = false;
        BuildCommandPaletteCatalog();
        CommandPaletteQuery = string.Empty;
        RebuildFilteredCommandPalette();
        IsCommandPaletteOpen = true;
    }

    [RelayCommand]
    public void CloseCommandPalette() => IsCommandPaletteOpen = false;

    [RelayCommand]
    public void ExecuteCommandPaletteItem(CommandPaletteItem? item)
    {
        var target = item ?? SelectedCommandPaletteItem;
        if (target is null) return;
        IsCommandPaletteOpen = false;
        target.Execute();
    }

    public void MoveCommandPaletteSelection(int delta)
    {
        if (FilteredCommandPaletteItems.Count == 0) return;
        int cur = SelectedCommandPaletteItem is null ? -1 : FilteredCommandPaletteItems.IndexOf(SelectedCommandPaletteItem);
        int next = cur < 0
            ? 0
            : (cur + delta + FilteredCommandPaletteItems.Count) % FilteredCommandPaletteItems.Count;
        SelectedCommandPaletteItem = FilteredCommandPaletteItems[next];
    }

    private void BuildCommandPaletteCatalog()
    {
        _allCommandPaletteItems.Clear();

        void Add(string id, string cat, string title, string sub, string kbd, Action act)
            => _allCommandPaletteItems.Add(new CommandPaletteItem(id, cat, title, sub, kbd, act));

        // Navigation
        Add("nav-workbench", "页面", "转到 构建工作台", "五阶段构建、环境状态与最新固件", "Ctrl+1", () => SelectedNavTag = "workbench");
        Add("nav-kconfig", "页面", "转到 配置菜单 (Kconfig)", "可视化内核与软件包配置树", "Ctrl+2", () => SelectedNavTag = "kconfig");
        Add("nav-ext-feeds", "页面", "转到 扩展与自动化 · 自定义包源", "管理 packages/feeds.config 与更新检查", "Ctrl+3", () => { SelectedNavTag = "extensions"; ExtensionsTabIndex = 0; });
        Add("nav-ext-list", "页面", "转到 扩展与自动化 · 包清单", "可视化/原文编辑 packagelist.txt", "", () => { SelectedNavTag = "extensions"; ExtensionsTabIndex = 1; });
        Add("nav-ext-installed", "页面", "转到 扩展与自动化 · 已安装包", "查看 package/custom/ 并重装覆盖", "", () => { SelectedNavTag = "extensions"; ExtensionsTabIndex = 2; });
        Add("nav-ext-pipelines", "页面", "转到 扩展与自动化 · 流水线编排", "多步骤自动化与构建钩子", "", () => { SelectedNavTag = "extensions"; ExtensionsTabIndex = 3; });
        Add("nav-ext-scripts", "页面", "转到 扩展与自动化 · 自定义脚本", "编辑与运行 custom/ 下脚本", "", () => { SelectedNavTag = "extensions"; ExtensionsTabIndex = 4; });
        Add("nav-logs", "页面", "转到 日志与产物 · 历史日志", "本地归档构建日志与错误跳转", "Ctrl+4", () => { SelectedNavTag = "logs"; LogsTabIndex = 0; });
        Add("nav-artifacts", "页面", "转到 日志与产物 · 固件产物", "查看 SHA256、复制到下载目录或部署", "", () => { SelectedNavTag = "logs"; LogsTabIndex = 1; });
        Add("nav-terminal", "页面", "转到 终端与输出", "实时任务输出流与多标签 WSL PTY 终端", "Ctrl+`", () => SelectedNavTag = "terminal");
        Add("nav-deploy", "页面", "转到 路由器部署", "SSH/SFTP 预检、校验与 sysupgrade 向导", "Ctrl+6", () => SelectedNavTag = "deploy");
        Add("nav-settings", "页面", "转到 系统设置", "Profile 连接、关闭策略、主题与集成", "Ctrl+,", () => SelectedNavTag = "settings");

        // Environment & Build Actions
        Add("env-modal", "环境", "打开 源码目标与硬件平台管理", $"当前: {CurrentOwbmTarget} / {CurrentOwrtTarget}", "Ctrl+E", OpenEnvironmentModal);
        Add("cfg-import-owbm", "配置", "导入 owbm 导出配置（目录 / .zip / .tar.gz）", "支持 Windows 路径选择、预览清单、按目标勾选与冲突合并", "", () => OpenConfigTransferModal("0"));
        Add("cfg-export-owbm", "配置", "导出当前 owbm 工作区配置", "导出为 .zip / .tar.gz 压缩包或目录备份", "", () => OpenConfigTransferModal("0"));
        Add("cfg-import-dotconfig", "配置", "导入 / 导出单平台 OpenWrt .config", "自动识别硬件平台并同步源码树/存档", "", () => OpenConfigTransferModal("1"));
        Add("cfg-client-settings", "配置", "导入 / 导出桌面客户端设置 (settings.json)", "支持脱敏导出、合并连接 Profile 与路由器配置", "", () => OpenConfigTransferModal("2"));
        if (CanMutateWorkspace)
        {
            Add("act-compile", "构建", "执行 快速编译固件", $"阶段 5 · 参数: {(string.IsNullOrWhiteSpace(CompileArgsInput) ? "全核默认" : CompileArgsInput)}", "", () => _ = RunStageCompileAsync());
            Add("act-compile-dbg", "构建", "执行 单核排错编译 (-j1 V=s)", "单线程详细输出以定位编译错误", "", () => _ = RunStageCompileSingleThreadDebugAsync());
            Add("act-src-update", "构建", "阶段 1 · 更新源码 (git pull)", "拉取最新上游 OpenWrt/ImmortalWrt 提交", "", () => _ = RunStageSourceUpdateAsync());
            Add("act-feeds", "构建", "阶段 2 · 拉取并安装 Feeds", "scripts/feeds update && install -a", "", () => _ = RunStageFeedsAsync());
            Add("act-defconfig", "构建", "阶段 3 · 补全配置 (make defconfig)", "校验并补齐 .config 依赖", "", () => _ = RunStageDefconfigAsync());
            Add("act-download", "构建", "阶段 4 · Download 依赖包", $"参数: {DownloadArgsInput}", "", () => _ = RunStageDownloadAsync());
            Add("act-save-arch", "环境", "保存当前平台配置存档", $"写入 targets/{CurrentOwbmTarget}/{CurrentOwrtTarget}", "", () => _ = SavePlatformArchiveAsync());
            Add("act-load-arch", "环境", "载入当前平台配置存档", "从存档恢复 .config", "", () => _ = LoadPlatformArchiveAsync());
        }
        if (HasActiveTask)
        {
            Add("act-stop", "构建", "停止当前运行中的任务", ActiveTask?.Title ?? "", "", () => _ = CancelActiveTaskAsync());
        }

        // Terminals & System
        if (IsConnected)
        {
            Add("term-ws", "终端", "新建 工作区交互终端 (PTY)", "在工作区根目录打开 WSL Shell", "Ctrl+Shift+T", () => _ = OpenWorkspaceTerminalInPageAsync());
            Add("term-src", "终端", "新建 源码目录交互终端 (PTY)", SrcDirText, "", () => _ = OpenSourceTerminalInPageAsync());
            Add("sys-refresh", "系统", "刷新工作区全部状态", "同步目标、平台、阶段、产物与遥测", "F5", () => _ = RefreshAllAsync());
        }
        Add("sys-reconnect", "系统", "重新连接 owbmd 服务端", SelectedProfile?.Name ?? "", "", () => _ = ConnectSelectedProfileAsync());
        Add("sys-theme", "外观", $"切换界面主题为 {(IsDarkTheme ? "浅色模式" : "深色模式")}", "碳黑深灰 ⇄ 清爽浅色", "", ToggleTheme);
        Add("sys-sidebar", "外观", IsPrimarySideBarOpen ? "折叠主侧边栏" : "展开主侧边栏", "切换 VS Code 风格左侧边栏可见性", "Ctrl+B", ToggleSidebar);

        // Quick switch source targets
        if (CanMutateWorkspace)
        {
            foreach (var t in SourceTargets)
            {
                if (t.IsCurrent) continue;
                var target = t;
                Add($"src-{t.Name}", "切源码", $"切换源码目标 → {t.Name}", $"已存档平台: {t.ArchivedPlatformCount}", "", () => _ = SelectSourceTargetAsync(target));
            }
            foreach (var p in _allPlatformsCache.Where(x => x.Archived && !x.IsCurrent).Take(16))
            {
                var plat = p;
                Add($"plat-{p.Id}", "切平台", $"切换硬件平台 → {p.Id}", "已存档平台（快速切换）", "", () => _ = UsePlatformAsync(plat));
            }
        }
    }

    private void RebuildFilteredCommandPalette()
    {
        var q = CommandPaletteQuery.Trim();
        FilteredCommandPaletteItems.Clear();

        IEnumerable<CommandPaletteItem> matches = _allCommandPaletteItems;
        if (!string.IsNullOrEmpty(q))
        {
            var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            matches = _allCommandPaletteItems.Where(item =>
                tokens.All(tok =>
                    item.Title.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || item.Subtitle.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || item.Category.Contains(tok, StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var m in matches.Take(24))
            FilteredCommandPaletteItems.Add(m);

        SelectedCommandPaletteItem = FilteredCommandPaletteItems.FirstOrDefault();
    }

    [RelayCommand]
    public void ZoomLogIn() => LogFontSize = Math.Clamp(LogFontSize + 1.0, 10.0, 22.0);

    [RelayCommand]
    public void ZoomLogOut() => LogFontSize = Math.Clamp(LogFontSize - 1.0, 10.0, 22.0);

    [RelayCommand]
    public void ZoomLogReset() => LogFontSize = 12.0;

    [RelayCommand]
    public async Task ConnectSelectedProfileAsync()
    {
        if (SelectedProfile is null) return;
        var attemptId = ++_connectAttemptId;
        var inFlight = true;
        HasBanner = false;
        Settings.ActiveProfileId = SelectedProfile.Id;
        SaveSettingsSilent();
        LoadProfileIntoEditor(SelectedProfile);

        var progress = new Progress<string>(msg =>
            Dispatcher.UIThread.Post(() =>
            {
                if (inFlight && attemptId == _connectAttemptId)
                    ConnectionStatusText = msg;
            }));

        try
        {
            await _session.ConnectAsync(SelectedProfile, progress);
            inFlight = false;
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            inFlight = false;
            if (attemptId == _connectAttemptId)
            {
                ConnectionStatusText = "连接失败";
                SetErrorBanner("连接 owbmd 失败", ex.Message);
            }
        }
    }

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        var api = _session.Api;
        if (api is null) return;

        try
        {
            var status = await api.GetStatusAsync();
            ApplyStatus(status);

            var sources = await api.GetSourceTargetsAsync();
            SourceTargets.Clear();
            foreach (var s in sources.Items) SourceTargets.Add(s);

            await ReloadPlatformsAsync();

            var stages = await api.GetBuildStagesAsync();
            ApplyStages(stages);

            var artifacts = await api.GetArtifactsAsync();
            Artifacts.Clear();
            foreach (var a in artifacts.Items) Artifacts.Add(a);
            RouterDeploy.SyncArtifacts(Artifacts);

            var metrics = await api.GetHostMetricsAsync();
            ApplyMetrics(metrics);

            if (Settings.AutoSyncAndPruneCliLogs && SelectedProfile is not null)
            {
                var tasks = await api.GetTasksAsync();
                foreach (var cliLog in tasks.CliLogs)
                {
                    if (cliLog.EndedEpoch > 0 && _logArchive.TryGetRecord(SelectedProfile.Id, cliLog.Id) is null)
                    {
                        try
                        {
                            await _logArchive.ArchiveCliLogAsync(api, SelectedProfile.Id, cliLog, deleteFromServer: true);
                        }
                        catch { }
                    }
                }
            }

            ReloadArchivedRuns();
        }
        catch (Exception ex)
        {
            SetBanner($"刷新工作区状态失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ReloadPlatformsAsync()
    {
        var api = _session.Api;
        if (api is null) return;
        try
        {
            var res = await api.GetPlatformsAsync(string.Empty, false);
            _allPlatformsCache.Clear();
            _allPlatformsCache.AddRange(res.Items);
            ApplyPlatformLocalFilter();
        }
        catch (Exception ex)
        {
            SetBanner($"加载硬件平台列表失败：{ex.Message}");
        }
    }

    private void ApplyPlatformLocalFilter()
    {
        var q = PlatformFilter.Trim();
        Platforms.Clear();
        foreach (var p in _allPlatformsCache)
        {
            if (ArchivedPlatformsOnly && !p.Archived) continue;
            if (!string.IsNullOrEmpty(q) && !p.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            Platforms.Add(p);
        }
    }

    [RelayCommand]
    public async Task SelectSourceTargetAsync(SourceTargetDto? target)
    {
        var api = _session.Api;
        if (api is null || target is null) return;
        try
        {
            var res = await api.SelectSourceTargetAsync(target.Name);
            SetBanner(res.Message);
            await RefreshAllAsync();
            _ = Packages.RefreshAllAsync();
            TriggerAutoKconfigReload($"{target.Name} / {CurrentOwrtTarget}");
        }
        catch (Exception ex)
        {
            SetBanner($"切换源码目标失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CreateSourceTargetAsync()
    {
        var api = _session.Api;
        if (api is null || string.IsNullOrWhiteSpace(NewTargetName)) return;
        try
        {
            SourceConfigDto? cfg = string.IsNullOrWhiteSpace(NewTargetUrl)
                ? null
                : new SourceConfigDto(NewTargetUrl.Trim(), string.IsNullOrWhiteSpace(NewTargetRevision) ? "master" : NewTargetRevision.Trim());
            var res = await api.CreateSourceTargetAsync(new CreateSourceTargetRequest(NewTargetName.Trim(), cfg));
            NewTargetName = string.Empty;
            SetBanner(res.Message);
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            SetBanner($"创建源码目标失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task DeleteSourceTargetAsync(SourceTargetDto? target)
    {
        var api = _session.Api;
        if (api is null || target is null || target.IsTemplate) return;
        try
        {
            var res = await api.DeleteSourceTargetAsync(target.Name, removeSrc: true);
            SetBanner(res.Message);
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            SetBanner($"删除源码目标失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task BrowseBackupPathFolderAsync()
    {
        if (RequestPickFolderAsync is null) return;
        var initial = Directory.Exists(BackupPathInput) ? BackupPathInput : null;
        var picked = await RequestPickFolderAsync("选择 owbm 配置导出/导入目录", initial);
        if (!string.IsNullOrWhiteSpace(picked))
            BackupPathInput = picked;
    }

    [RelayCommand]
    public async Task ExportTargetsAsync()
    {
        var api = _session.Api;
        if (api is null || string.IsNullOrWhiteSpace(BackupPathInput)) return;
        try
        {
            var raw = BackupPathInput.Trim();
            string serverPath = raw;
            if (SelectedProfile?.Kind == ConnectionKind.LocalWsl
                && WslPathHelper.TryWindowsToWslPath(raw, SelectedProfile.WslDistro, out var linuxPath))
            {
                serverPath = linuxPath;
            }
            var m = await api.ExportSourceTargetsAsync(serverPath);
            SetBanner(m.Message ?? $"已导出 {m.Targets.Count} 个源码目标配置到 {BackupPathInput}");
        }
        catch (Exception ex)
        {
            SetBanner($"导出配置失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ImportTargetsAsync()
    {
        // Route into unified ConfigTransfer preview modal so users always see manifest contents & conflict options
        OpenConfigTransferFromBackupInput();
        await Task.CompletedTask;
    }

    private void ApplyImportedClientSettings(AppSettings imported)
    {
        Settings.ActiveProfileId = imported.ActiveProfileId;
        Settings.Profiles.Clear();
        Settings.Profiles.AddRange(imported.Profiles);
        Settings.Routers.Clear();
        Settings.Routers.AddRange(imported.Routers);
        Settings.CloseBehavior = imported.CloseBehavior;
        Settings.Theme = imported.Theme;
        Settings.WindowWidth = imported.WindowWidth;
        Settings.WindowHeight = imported.WindowHeight;
        Settings.IsWindowMaximized = imported.IsWindowMaximized;
        Settings.IsSidebarCollapsed = imported.IsSidebarCollapsed;
        Settings.IsPrimarySideBarOpen = imported.IsPrimarySideBarOpen;
        Settings.WorkbenchSideBarWidth = imported.WorkbenchSideBarWidth;
        Settings.KconfigTreeWidth = imported.KconfigTreeWidth;
        Settings.KconfigInspectorWidth = imported.KconfigInspectorWidth;
        Settings.ExtensionsSideBarWidth = imported.ExtensionsSideBarWidth;
        Settings.LogsListWidth = imported.LogsListWidth;
        Settings.TerminalSideBarWidth = imported.TerminalSideBarWidth;
        Settings.DeployProfileWidth = imported.DeployProfileWidth;
        Settings.SettingsSideBarWidth = imported.SettingsSideBarWidth;
        Settings.LogFontSize = imported.LogFontSize;
        Settings.KconfigFontSize = imported.KconfigFontSize;
        Settings.TerminalFontSize = imported.TerminalFontSize;
        Settings.WrapLogs = imported.WrapLogs;
        Settings.LogsDirectory = imported.LogsDirectory;
        Settings.DefaultDownloadArgs = imported.DefaultDownloadArgs;
        Settings.DefaultMakeArgs = imported.DefaultMakeArgs;
        Settings.EnableToastNotifications = imported.EnableToastNotifications;
        Settings.AutoSyncAndPruneCliLogs = imported.AutoSyncAndPruneCliLogs;

        Profiles.Clear();
        foreach (var p in Settings.Profiles) Profiles.Add(p);
        SelectedProfile = Settings.GetActiveProfile();
        LoadProfileIntoEditor(SelectedProfile);
        RouterDeploy.ReloadRoutersFromSettings();

        SelectedCloseBehaviorIndex = (int)Settings.CloseBehavior;
        SelectedThemeIndex = (int)Settings.Theme;
        SettingsLogsDirectory = Settings.LogsDirectory;
        SettingsEnableToast = Settings.EnableToastNotifications;
        SettingsAutoSyncCliLogs = Settings.AutoSyncAndPruneCliLogs;
        DownloadArgsInput = Settings.DefaultDownloadArgs;
        CompileArgsInput = Settings.DefaultMakeArgs;
        ThemeChanged?.Invoke(Settings.Theme);
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ThemeToggleLabel));
    }

    [RelayCommand]
    public async Task UsePlatformAsync(PlatformDto? platform)
    {
        var api = _session.Api;
        if (api is null || platform is null) return;
        try
        {
            var decision = SwitchSaveIfDirty ? SwitchDecisionDto.Save : SwitchDecisionDto.Discard;
            var res = await api.UsePlatformAsync(new PlatformUseRequest(platform.Id, decision));
            IsEnvironmentModalOpen = false;
            SetBanner(res.Message);
            await RefreshAllAsync();
            _ = Packages.RefreshAllAsync();
            TriggerAutoKconfigReload(platform.Id);
        }
        catch (Exception ex)
        {
            SetBanner($"切换平台失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SavePlatformArchiveAsync()
    {
        var api = _session.Api;
        if (api is null) return;
        try
        {
            var res = await api.SavePlatformArchiveAsync();
            SetBanner(res.Message);
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            SetBanner($"保存存档失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task LoadPlatformArchiveAsync()
    {
        var api = _session.Api;
        if (api is null) return;
        try
        {
            var res = await api.LoadPlatformArchiveAsync(new PlatformLoadRequest(null, SwitchDecisionDto.Discard));
            SetBanner(res.Message);
            await RefreshAllAsync();
            TriggerAutoKconfigReload(CurrentOwrtTarget);
        }
        catch (Exception ex)
        {
            SetBanner($"载入存档失败：{ex.Message}");
        }
    }

    private void TriggerAutoKconfigReload(string? label = null)
    {
        if (!IsConnected) return;
        _lastExplicitKconfigReloadUtc = DateTimeOffset.UtcNow;
        _ = Kconfig.RequestAutoReloadAsync(string.IsNullOrWhiteSpace(label) ? CurrentOwrtTarget : label, forceReload: true);
    }

    private static bool ShouldAutoReloadKconfigForReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return false;
        return reason.StartsWith("platform_use:", StringComparison.Ordinal)
            || reason.StartsWith("source_target_selected:", StringComparison.Ordinal)
            || reason.StartsWith("platform_loaded:", StringComparison.Ordinal)
            || reason.StartsWith("platform_config_imported:", StringComparison.Ordinal)
            || reason.Equals("source_targets_imported", StringComparison.Ordinal)
            || reason.Equals("external_build_finished", StringComparison.Ordinal)
            || reason.Equals("packages_installed", StringComparison.Ordinal)
            || reason.StartsWith("package_removed:", StringComparison.Ordinal)
            || reason.Equals("task_finished:feeds", StringComparison.Ordinal)
            || reason.Equals("task_finished:defconfig", StringComparison.Ordinal)
            || reason.Equals("task_finished:source_init", StringComparison.Ordinal)
            || reason.Equals("task_finished:source_update", StringComparison.Ordinal)
            || reason.Equals("task_finished:source_reclone", StringComparison.Ordinal);
    }

    [RelayCommand]
    public Task RunStageSourceInitAsync() => RunStageAsync(BuildStageKind.SourceInit, []);

    [RelayCommand]
    public Task RunStageSourceUpdateAsync() => RunStageAsync(BuildStageKind.SourceUpdate, []);

    [RelayCommand]
    public async Task RunStageSourceRecloneAsync()
    {
        if (RequestConfirmAsync is not null)
        {
            bool ok = await RequestConfirmAsync(
                "高风险操作确认：重新克隆源码",
                $"将删除当前源码目录 {SrcDirText} 并按 source.json 重新浅克隆！\n未提交的源码本地改动会丢失（平台存档 targets/ 不受影响）。确认继续？");
            if (!ok) return;
        }
        await RunStageAsync(BuildStageKind.SourceReclone, []);
    }

    [RelayCommand]
    public Task RunStageFeedsAsync() => RunStageAsync(BuildStageKind.Feeds, []);

    [RelayCommand]
    public Task RunStageDefconfigAsync() => RunStageAsync(BuildStageKind.Defconfig, []);

    [RelayCommand]
    public Task RunStageDownloadAsync()
        => RunStageAsync(BuildStageKind.Download, SplitArgs(DownloadArgsInput));

    [RelayCommand]
    public Task RunStageCompileAsync()
        => RunStageAsync(BuildStageKind.Compile, SplitArgs(CompileArgsInput));

    [RelayCommand]
    public Task RunStageCompileSingleThreadDebugAsync()
        => RunStageAsync(BuildStageKind.Compile, ["-j1", "V=s"]);

    [RelayCommand]
    public async Task CancelActiveTaskAsync()
    {
        var api = _session.Api;
        if (api is null || ActiveTask is null) return;
        try
        {
            var res = await api.CancelTaskAsync(ActiveTask.RunId);
            SetBanner(res.Message);
        }
        catch (Exception ex)
        {
            SetBanner($"停止任务失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public void OpenTerminalPageForLiveOutput()
    {
        Terminal.SwitchToTaskLog();
        SelectedNavTag = "terminal";
    }

    [RelayCommand]
    public async Task OpenWorkspaceTerminalInPageAsync()
    {
        SelectedNavTag = "terminal";
        await Terminal.OpenWorkspaceTerminalAsync();
    }

    [RelayCommand]
    public async Task OpenSourceTerminalInPageAsync()
    {
        SelectedNavTag = "terminal";
        await Terminal.OpenSourceTerminalAsync();
    }

    [RelayCommand]
    public void SendArtifactToRouterDeploy(ArtifactDto? artifact)
    {
        if (artifact is not null)
            RouterDeploy.SelectedArtifact = artifact;
        SelectedNavTag = "deploy";
    }

    private void OnChildTaskStarted(TaskSummary summary)
    {
        LiveLogLines.Clear();
        LiveErrorCount = 0;
        LiveWarnCount = 0;
        ActiveTask = summary;
        Terminal.SwitchToTaskLog();
        SelectedNavTag = "terminal";
    }

    [RelayCommand]
    public void ClearLiveLog()
    {
        LiveLogLines.Clear();
        LiveErrorCount = 0;
        LiveWarnCount = 0;
    }

    [RelayCommand]
    public void ReloadArchivedRuns()
    {
        var keepId = SelectedArchivedRun?.RunId;
        var list = _logArchive.ListRuns(SelectedProfile?.Id);
        ArchivedRuns.Clear();
        RecentArchivedRuns.Clear();
        foreach (var r in list)
        {
            var row = new ArchivedRunRow(r);
            ArchivedRuns.Add(row);
            if (RecentArchivedRuns.Count < 8)
                RecentArchivedRuns.Add(row);
        }
        SelectedArchivedRun = ArchivedRuns.FirstOrDefault(x => x.RunId == keepId) ?? ArchivedRuns.FirstOrDefault();
    }

    partial void OnSelectedArchivedRunChanged(ArchivedRunRow? value) => RefreshSelectedArchivedLog();
    partial void OnLogSearchKeywordChanged(string value) => RefreshSelectedArchivedLog();

    [RelayCommand]
    public void NavigateTo(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        switch (tag)
        {
            case "overview" or "build":
                SelectedNavTag = "workbench";
                break;
            case "sources":
                OpenEnvironmentModal();
                break;
            case "packages":
                SelectedNavTag = "extensions";
                ExtensionsTabIndex = 0;
                break;
            case "pipelines":
                SelectedNavTag = "extensions";
                ExtensionsTabIndex = 3;
                break;
            default:
                SelectedNavTag = tag;
                break;
        }
    }

    [RelayCommand]
    public void OpenArchivedRunInLogs(ArchivedRunRow? run)
    {
        if (run is not null)
            SelectedArchivedRun = run;
        LogsTabIndex = 0;
        SelectedNavTag = "logs";
    }

    [RelayCommand]
    public void JumpToNextArchivedError()
    {
        if (SelectedArchivedLogLines.Count == 0) return;
        int start = Math.Max(0, SelectedArchivedLogIndex + 1);
        for (int offset = 0; offset < SelectedArchivedLogLines.Count; offset++)
        {
            int idx = (start + offset) % SelectedArchivedLogLines.Count;
            var l = StripAnsi(SelectedArchivedLogLines[idx]);
            if (l.Contains("error:", StringComparison.OrdinalIgnoreCase)
                || l.Contains("ERROR:", StringComparison.Ordinal)
                || (l.Contains("make[", StringComparison.Ordinal) && l.Contains("Error ", StringComparison.Ordinal))
                || l.Contains("failed", StringComparison.OrdinalIgnoreCase))
            {
                SelectedArchivedLogIndex = idx;
                return;
            }
        }
        SetBanner("当前筛选视图中未检测到明显的错误行。");
    }

    partial void OnLogLevelFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsLogFilterAll));
        OnPropertyChanged(nameof(IsLogFilterWarn));
        OnPropertyChanged(nameof(IsLogFilterError));
        RefreshSelectedArchivedLog();
    }

    [RelayCommand]
    public void SetLogLevelFilter(string level) => LogLevelFilter = level;

    [RelayCommand]
    public void RefreshSelectedArchivedLog()
    {
        SelectedArchivedLogLines.Clear();
        if (SelectedArchivedRun is null) return;
        var lines = _logArchive.ReadLogLines(
            SelectedArchivedRun.LogFilePath,
            LogSearchKeyword,
            LogLevelFilter);
        foreach (var l in lines)
            SelectedArchivedLogLines.Add(l);
    }

    [RelayCommand]
    public void DeleteSelectedArchivedRun()
    {
        if (SelectedArchivedRun is null) return;
        _logArchive.DeleteArchivedRun(SelectedArchivedRun.ProfileId, SelectedArchivedRun.RunId);
        SelectedArchivedRun = null;
        ReloadArchivedRuns();
    }

    [RelayCommand]
    public void OpenConfigDirectory()
    {
        string dir = string.IsNullOrWhiteSpace(SettingsConfigDirectory)
            ? _settingsStore.DataDirectory
            : SettingsConfigDirectory.Trim();
        try
        {
            Directory.CreateDirectory(dir);
            WindowsShellHelper.OpenDirectoryInExplorer(dir);
        }
        catch (Exception ex)
        {
            SetBanner($"打开配置目录失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task BrowseConfigDirectoryAsync()
    {
        if (RequestPickFolderAsync is null) return;
        var picked = await RequestPickFolderAsync("选择配置文件夹（用于存放 settings.json）", SettingsConfigDirectory);
        if (!string.IsNullOrWhiteSpace(picked))
            SettingsConfigDirectory = picked;
    }

    [RelayCommand]
    public void ResetConfigDirectoryToDefault()
    {
        SettingsConfigDirectory = AppSettings.GetProgramConfigDirectory();
    }

    [RelayCommand]
    public async Task BrowseLogsDirectoryAsync()
    {
        if (RequestPickFolderAsync is null) return;
        var picked = await RequestPickFolderAsync("选择本地构建日志归档目录", SettingsLogsDirectory);
        if (!string.IsNullOrWhiteSpace(picked))
            SettingsLogsDirectory = picked;
    }

    [RelayCommand]
    public void OpenLocalLogsDirectory()
    {
        Directory.CreateDirectory(Settings.LogsDirectory);
        WindowsShellHelper.OpenDirectoryInExplorer(Settings.LogsDirectory);
    }

    [RelayCommand]
    public void OpenFirmwareInWslExplorer(ArtifactDto? artifact)
    {
        if (SelectedProfile is null) return;
        var linuxPath = artifact?.FullPath ?? LatestFirmwarePath;
        if (string.IsNullOrWhiteSpace(linuxPath)) return;
        if (SelectedProfile.Kind != ConnectionKind.LocalWsl)
        {
            SetBanner("远端 Linux 主机请使用「复制到 Windows 本地」下载固件。");
            return;
        }
        var unc = WslPathHelper.ToWindowsUncPath(SelectedProfile.WslDistro, linuxPath);
        WindowsShellHelper.RevealFileInExplorer(unc);
    }

    [RelayCommand]
    public async Task CopyArtifactToWindowsDownloadsAsync(ArtifactDto? artifact)
    {
        var api = _session.Api;
        if (api is null || artifact is null) return;
        try
        {
            var dstDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "owbm-firmware");
            var dstFile = Path.Combine(dstDir, artifact.FileName);
            SetBanner($"正在下载固件到 {dstFile} …");
            await api.DownloadArtifactToFileAsync(artifact.Id, dstFile);
            SetBanner($"固件已保存到 {dstFile}（SHA256: {artifact.Sha256[..Math.Min(12, artifact.Sha256.Length)]}…）");
            WindowsShellHelper.RevealFileInExplorer(dstFile);
        }
        catch (Exception ex)
        {
            SetBanner($"复制固件失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveSettingsAsync()
    {
        string oldConfigDir = _settingsStore.DataDirectory;
        string oldDefaultLogsDir = Path.Combine(oldConfigDir, "logs");
        string desiredConfigDir = string.IsNullOrWhiteSpace(SettingsConfigDirectory)
            ? AppSettings.GetProgramConfigDirectory()
            : SettingsConfigDirectory.Trim();

        bool configDirRelocated = false;
        if (!string.Equals(
                Path.GetFullPath(oldConfigDir).TrimEnd('\\', '/'),
                Path.GetFullPath(desiredConfigDir).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                _settingsStore.RelocateDataDirectory(desiredConfigDir);
                SettingsConfigDirectory = _settingsStore.DataDirectory;
                configDirRelocated = true;

                // If logs were still under the previous default config\logs, follow the new config directory automatically
                if (string.IsNullOrWhiteSpace(SettingsLogsDirectory)
                    || string.Equals(
                        Path.GetFullPath(SettingsLogsDirectory.Trim()).TrimEnd('\\', '/'),
                        Path.GetFullPath(oldDefaultLogsDir).TrimEnd('\\', '/'),
                        StringComparison.OrdinalIgnoreCase))
                {
                    SettingsLogsDirectory = Path.Combine(_settingsStore.DataDirectory, "logs");
                }
            }
            catch (Exception ex)
            {
                SetErrorBanner("切换配置文件夹失败", ex.Message);
                return;
            }
        }

        Settings.CloseBehavior = (CloseBehavior)Math.Clamp(SelectedCloseBehaviorIndex, 0, 3);
        Settings.Theme = (ThemePreference)Math.Clamp(SelectedThemeIndex, 0, 2);
        Settings.LogsDirectory = string.IsNullOrWhiteSpace(SettingsLogsDirectory)
            ? AppSettings.GetDefaultLogsDirectory()
            : SettingsLogsDirectory.Trim();
        SettingsLogsDirectory = Settings.LogsDirectory;
        Settings.EnableToastNotifications = SettingsEnableToast;
        Settings.AutoSyncAndPruneCliLogs = SettingsAutoSyncCliLogs;
        Settings.DefaultDownloadArgs = DownloadArgsInput;
        Settings.DefaultMakeArgs = CompileArgsInput;

        var idleSecs = (ulong)Math.Max(0, SettingsIdleTimeoutMinutes) * 60;
        if (SelectedProfile is not null)
        {
            SelectedProfile.IdleTimeoutSeconds = idleSecs;
            SelectedProfile.Name = string.IsNullOrWhiteSpace(EditProfileName) ? SelectedProfile.Name : EditProfileName.Trim();
            SelectedProfile.Kind = EditProfileIsRemote ? ConnectionKind.RemoteLinux : ConnectionKind.LocalWsl;
            SelectedProfile.WslDistro = EditProfileWslDistro.Trim();
            SelectedProfile.WorkspaceRoot = EditProfileWorkspaceRoot.Trim();
            SelectedProfile.Host = EditProfileHost.Trim();
            SelectedProfile.Port = EditProfilePort;
            if (!string.IsNullOrWhiteSpace(EditProfileTokenPlain))
            {
                SelectedProfile.ProtectedToken = SecretProtector.Protect(EditProfileTokenPlain.Trim());
                EditProfileTokenPlain = string.Empty;
            }
        }

        _logArchive.UpdateBaseDirectory(Settings.LogsDirectory);
        _settingsStore.Save(Settings);
        ReloadArchivedRuns();
        ThemeChanged?.Invoke(Settings.Theme);
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ThemeToggleLabel));

        if (_session.Api is not null)
        {
            try
            {
                await _session.Api.UpdateDaemonConfigAsync(new UpdateDaemonConfigRequest(IdleTimeoutSecs: idleSecs));
            }
            catch { }
        }

        SetBanner(configDirRelocated
            ? $"已切换配置文件夹至 {_settingsStore.DataDirectory} 并保存全部设置。"
            : "设置已保存并同步。");
    }

    [RelayCommand]
    public void AddNewConnectionProfile()
    {
        var p = new ConnectionProfile
        {
            Name = $"远端 Linux #{Profiles.Count + 1}",
            Kind = ConnectionKind.RemoteLinux,
            Host = "127.0.0.1",
            Port = ProtocolConstants.DefaultPort,
            AutoStartWslDaemon = false
        };
        Settings.Profiles.Add(p);
        Profiles.Add(p);
        SelectedProfile = p;
        LoadProfileIntoEditor(p);
        SaveSettingsSilent();
    }

    [RelayCommand]
    public async Task StopRemoteDaemonNowAsync()
    {
        if (_session.Api is null) return;
        try
        {
            var res = await _session.Api.ShutdownDaemonAsync(new ShutdownRequest(ShutdownMode.Immediate, ForceEvenIfUnmanaged: true));
            SetBanner(res.Message);
        }
        catch (Exception ex)
        {
            SetBanner($"停止服务失败：{ex.Message}");
        }
    }

    public async Task PerformExitShutdownAsync(bool cancelActiveBuild)
    {
        await Terminal.CloseAllAsync();
        var api = _session.Api;
        if (api is not null)
        {
            try
            {
                if (cancelActiveBuild && ActiveTask is not null)
                {
                    await api.CancelTaskAsync(ActiveTask.RunId);
                    await Task.Delay(350);
                    await api.ShutdownDaemonAsync(new ShutdownRequest(ShutdownMode.Immediate));
                }
                else
                {
                    await api.ShutdownDaemonAsync(new ShutdownRequest(ShutdownMode.AfterActiveTask));
                }
            }
            catch { }
        }
        await _session.DisposeAsync();
    }

    private async Task RunStageAsync(BuildStageKind stage, IReadOnlyList<string> args)
    {
        var api = _session.Api;
        if (api is null) return;
        try
        {
            LiveLogLines.Clear();
            LiveErrorCount = 0;
            LiveWarnCount = 0;
            var summary = await api.RunBuildStageAsync(new RunStageRequest(stage, args, RunBuildHooks));
            ActiveTask = summary;
            Terminal.SwitchToTaskLog();
            SelectedNavTag = "terminal";
            SetBanner($"已启动阶段任务：{summary.Title}");
        }
        catch (Exception ex)
        {
            SetBanner($"启动任务失败：{ex.Message}");
        }
    }

    private void HandleConnectionState(ConnectionState state, string msg)
    {
        ConnectionStatusText = msg;
        IsConnected = state == ConnectionState.Connected;
        ConnectionDotBrush = state switch
        {
            ConnectionState.Connected => BrushSuccess,
            ConnectionState.Connecting or ConnectionState.Reconnecting => BrushWarning,
            ConnectionState.Error => BrushDanger,
            _ => BrushMuted
        };
    }

    private void HandleServerEvent(ServerEvent ev)
    {
        switch (ev)
        {
            case SnapshotEvent snap:
                ActiveTask = snap.ActiveTask;
                ApplyExternalLock(snap.ExternalLock);
                ApplyMetrics(snap.HostMetrics);
                break;

            case TaskStartedEvent started:
                ActiveTask = started.Task;
                Terminal.SwitchToTaskLog();
                break;

            case TaskStepChangedEvent stepEv:
                Pipelines.HandleStepChanged(stepEv);
                break;

            case TaskLogBatchEvent batch:
                foreach (var entry in batch.Entries)
                    AppendLiveLine(entry.Seq, entry.Text, entry.Level);
                break;

            case TaskFinishedEvent finished:
                ActiveTask = null;
                var statusLabel = finished.Task.Success ? "成功" : finished.Task.Interrupted ? "已停止" : "失败";
                SetBanner($"任务「{finished.Task.Title}」{statusLabel}（耗时 {finished.Task.DurationMs / 1000.0:F1}s）");
                if (Settings.EnableToastNotifications)
                {
                    WindowsShellHelper.ShowToastNotification(
                        $"owbm 任务{statusLabel}：{finished.Task.Title}",
                        $"{finished.Task.OwbmTarget} / {finished.Task.OwrtTarget} · 耗时 {finished.Task.DurationMs / 1000.0:F1}s");
                }
                _ = RefreshAllAsync();
                if (finished.Task.TaskKind is "pkg_sync" or "feeds")
                {
                    _ = Packages.RefreshAllAsync();
                }
                break;

            case ExternalBuildStatusEvent ext:
                ApplyExternalLock(ext.Active);
                break;

            case ExternalBuildLogBatchEvent extLogs:
                foreach (var l in extLogs.Lines)
                    AppendLiveLine(0, l, LogLevelDto.Info);
                break;

            case HostMetricsEvent hm:
                ApplyMetrics(hm.Metrics);
                break;

            case WorkspaceChangedEvent wc:
                _ = HandleWorkspaceChangedAsync(wc.Reason);
                break;

            case DaemonShuttingDownEvent sd:
                SetBanner($"服务端正在优雅关闭（{sd.Reason}）");
                break;
        }
    }

    private async Task HandleWorkspaceChangedAsync(string reason)
    {
        await RefreshAllAsync();
        if (reason.StartsWith("package", StringComparison.Ordinal)
            || reason.StartsWith("platform_use:", StringComparison.Ordinal)
            || reason.StartsWith("source_target_selected:", StringComparison.Ordinal)
            || reason.Equals("task_finished:pkg_sync", StringComparison.Ordinal))
        {
            _ = Packages.RefreshAllAsync();
        }
        if (ShouldAutoReloadKconfigForReason(reason))
        {
            if ((DateTimeOffset.UtcNow - _lastExplicitKconfigReloadUtc).TotalMilliseconds > 800)
            {
                string label = reason.Contains(':') ? reason[(reason.IndexOf(':') + 1)..] : CurrentOwrtTarget;
                if (reason.StartsWith("task_finished:", StringComparison.Ordinal)
                    || reason.Equals("packages_installed", StringComparison.Ordinal)
                    || reason.StartsWith("package_removed:", StringComparison.Ordinal))
                {
                    label = CurrentOwrtTarget;
                }
                _ = Kconfig.RequestAutoReloadAsync(label, forceReload: true);
            }
        }
    }

    private void AppendLiveLine(ulong seq, string text, LogLevelDto level)
    {
        if (level == LogLevelDto.Error) LiveErrorCount++;
        else if (level == LogLevelDto.Warn) LiveWarnCount++;

        var brush = level switch
        {
            LogLevelDto.Error => BrushLogError,
            LogLevelDto.Warn => BrushLogWarn,
            _ => BrushLogInfo
        };
        LiveLogLines.Add(new LiveLogLine(seq, text, level, brush));
        if (LiveLogLines.Count > MaxLiveLogLines)
            LiveLogLines.RemoveAt(0);
    }

    private void ApplyStatus(StatusResponse s)
    {
        string nextOwbm = string.IsNullOrWhiteSpace(s.OwbmTarget) ? "未选择" : s.OwbmTarget;
        string nextOwrt = string.IsNullOrWhiteSpace(s.OwrtTarget) ? "未选择" : s.OwrtTarget;

        bool targetOrPlatformChangedExternally =
            !string.IsNullOrEmpty(_lastAppliedOwbmTarget)
            && !string.IsNullOrEmpty(_lastAppliedOwrtTarget)
            && (!string.Equals(_lastAppliedOwbmTarget, nextOwbm, StringComparison.Ordinal)
                || !string.Equals(_lastAppliedOwrtTarget, nextOwrt, StringComparison.Ordinal));

        _lastAppliedOwbmTarget = nextOwbm;
        _lastAppliedOwrtTarget = nextOwrt;

        CurrentOwbmTarget = nextOwbm;
        CurrentOwrtTarget = nextOwrt;
        SrcDirText = s.SrcDir;
        IsConfigDirty = s.Dirty;
        ConfigStateText = !s.SrcExists ? "源码未初始化"
            : !s.SrcConfigExists ? "缺少 .config"
            : s.Dirty ? "有未存档修改"
            : "已与存档对齐";
        GitSummaryText = s.SourceGit.IsGitRepo
            ? $"{s.SourceGit.Branch} @ {s.SourceGit.HeadShort}" + (s.SourceGit.DirtyFiles > 0 ? $" · {s.SourceGit.DirtyFiles} 改动" : " · 干净")
            : "非 Git 仓库";
        PlatformCountSummary = $"已存档 {s.ArchivedPlatformCount} / 共 {s.TotalPlatformCount} 平台";
        LatestFirmwarePath = s.FirmwarePath;
        LatestFirmwareName = string.IsNullOrWhiteSpace(s.FirmwarePath)
            ? "尚未生成固件"
            : Path.GetFileName(s.FirmwarePath);
        ActiveTask = s.ActiveTask;
        ApplyExternalLock(s.ExternalLock);

        if (targetOrPlatformChangedExternally
            && (DateTimeOffset.UtcNow - _lastExplicitKconfigReloadUtc).TotalMilliseconds > 800)
        {
            _ = Kconfig.RequestAutoReloadAsync(nextOwrt, forceReload: true);
        }
    }

    private void ApplyStages(BuildStagesResponse st)
    {
        StageSourceStatus = st.SourceExists
            ? $"就绪 · {st.SourceConfig?.Revision ?? "local"}"
            : "尚未克隆源码";
        StageSourceDotBrush = st.SourceExists ? BrushSuccess : BrushWarning;

        StageFeedsStatus = st.FeedsReady ? "已更新并安装" : "待拉取 Feeds";
        StageFeedsDotBrush = st.FeedsReady ? BrushSuccess : BrushWarning;

        StageConfigStatus = !st.ConfigExists ? "未生成 .config" : st.ConfigDirty ? "已修改待存档" : "已对齐存档";
        StageConfigDotBrush = !st.ConfigExists ? BrushMuted : st.ConfigDirty ? BrushWarning : BrushSuccess;

        StageDownloadStatus = st.DlTinyCount > 0
            ? $"dl/ {st.DlFileCount} 个（{st.DlTinyCount} 个异常 <1KB）"
            : $"dl/ {st.DlFileCount} 个缓存";
        StageDownloadDotBrush = st.DlTinyCount > 0 ? BrushDanger : st.DlFileCount > 0 ? BrushSuccess : BrushMuted;

        StageCompileStatus = string.IsNullOrWhiteSpace(st.LatestFirmware)
            ? "待编译"
            : Path.GetFileName(st.LatestFirmware);
        StageCompileDotBrush = string.IsNullOrWhiteSpace(st.LatestFirmware) ? BrushMuted : BrushSuccess;
    }

    private void ApplyMetrics(HostMetricsDto m)
    {
        if (m.CpuCores <= 0) return;
        var memG = m.MemUsedMb / 1024.0;
        var memTotG = m.MemTotalMb / 1024.0;
        MetricsSummaryText = $"CPU {m.CpuPercent:F0}%  RAM {memG:F1}/{memTotG:F1}G  DISK {m.DiskFreeGb:F0}G";
        MetricsDetailText =
            $"CPU {m.CpuPercent:F1}% ({m.CpuCores}C, load {m.LoadAvg1m:F2}) · " +
            $"RAM {m.MemUsedMb}/{m.MemTotalMb} MB · Swap {m.SwapUsedMb}/{m.SwapTotalMb} MB · " +
            $"ZRAM {m.ZramUsedMb}/{m.ZramTotalMb} MB · Disk {m.DiskFreeGb:F1}/{m.DiskTotalGb:F1} GB";
    }

    private void ApplyExternalLock(ExternalLockInfo? ext)
    {
        IsExternalBuildActive = ext is not null && string.Equals(ext.Owner, "cli", StringComparison.OrdinalIgnoreCase);
        ExternalBuildBanner = ext is null
            ? string.Empty
            : $"检测到终端外部构建（PID {ext.Pid}）：{ext.Cmdline} — 源码写操作已自动锁定保护，前往「终端与输出」可查看实时输出。";
    }

    private void LoadProfileIntoEditor(ConnectionProfile? p)
    {
        if (p is null) return;
        EditProfileName = p.Name;
        EditProfileIsRemote = p.Kind == ConnectionKind.RemoteLinux;
        EditProfileWslDistro = p.WslDistro;
        EditProfileWorkspaceRoot = p.WorkspaceRoot;
        EditProfileHost = p.Host;
        EditProfilePort = p.Port;
        SettingsIdleTimeoutMinutes = (int)(p.IdleTimeoutSeconds / 60);
    }

    private void SetBanner(string msg)
    {
        BannerTitle = string.Empty;
        BannerSeverity = msg.Contains("失败") || msg.Contains("错误")
            ? FAInfoBarSeverity.Error
            : msg.Contains("成功") || msg.Contains("已保存") || msg.Contains("已归档")
                ? FAInfoBarSeverity.Success
                : FAInfoBarSeverity.Informational;
        BannerMessage = msg;
        HasBanner = !string.IsNullOrWhiteSpace(msg);
    }

    private void SetErrorBanner(string title, string msg)
    {
        BannerTitle = title;
        BannerSeverity = FAInfoBarSeverity.Error;
        BannerMessage = msg;
        HasBanner = !string.IsNullOrWhiteSpace(msg);
    }

    private static IReadOnlyList<string> SplitArgs(string raw)
        => string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string StripAnsi(string s)
        => string.IsNullOrEmpty(s) ? string.Empty : AnsiEscapeRegex.Replace(s, string.Empty);
}
