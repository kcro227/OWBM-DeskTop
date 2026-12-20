using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Owbm.Core.Client;
using Owbm.Core.Platform;
using Owbm.Core.Settings;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public sealed partial class ImportTargetCheckItem : ObservableObject
{
    [ObservableProperty] private bool _isSelected = true;

    public string Name { get; }
    public bool ExistsLocally { get; }
    public string ConflictBadge => ExistsLocally ? "本地已存在" : "新目标";
    public string SourceSummary { get; }
    public string PlatformsSummary { get; }
    public string ExtrasSummary { get; }

    public ImportTargetCheckItem(ImportTargetPreviewDto dto)
    {
        Name = dto.Name;
        ExistsLocally = dto.ExistsLocally;
        SourceSummary = dto.HasSourceJson && !string.IsNullOrWhiteSpace(dto.SourceUrl)
            ? $"{dto.SourceUrl} @ {dto.SourceRevision}"
            : "无 source.json";
        PlatformsSummary = dto.ArchivedPlatforms.Count > 0
            ? $"平台存档 ({dto.ArchivedPlatforms.Count}): {string.Join(", ", dto.ArchivedPlatforms)}"
            : "无平台存档";

        var extras = new List<string>();
        if (dto.CustomScripts.Count > 0)
            extras.Add($"脚本 {dto.CustomScripts.Count}");
        if (dto.PatchCount > 0)
            extras.Add($"补丁 {dto.PatchCount}");
        if (dto.HasPipelines)
            extras.Add("含流水线");
        ExtrasSummary = extras.Count > 0 ? string.Join(" · ", extras) : "无附加脚本/补丁";
    }
}

public sealed partial class ConfigTransferViewModel : ObservableObject
{
    private readonly OwbmConnectionSession _session;
    private readonly SettingsStore _settingsStore;
    private readonly Func<AppSettings> _getSettings;
    private readonly Func<ConnectionProfile?> _getActiveProfile;
    private readonly Func<bool> _isConnected;
    private readonly Func<bool> _canMutate;
    private readonly Action<string> _notify;
    private readonly Func<string?, Task> _onWorkspaceImportedAsync;
    private readonly Func<string, Task> _onDotConfigImportedAsync;
    private readonly Action<AppSettings> _onClientSettingsImported;

    // Platform dialog callbacks wired by MainWindow
    public Func<string, string?, Task<string?>>? RequestPickFolderAsync { get; set; }
    public Func<string, string, IReadOnlyList<string>, Task<string?>>? RequestPickOpenFileAsync { get; set; }
    public Func<string, string, string, IReadOnlyList<string>, Task<string?>>? RequestPickSaveFileAsync { get; set; }

    [ObservableProperty] private int _selectedTabIndex; // 0: owbm backup, 1: .config, 2: settings.json
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;

    public bool IsWorkspaceTab => SelectedTabIndex == 0;
    public bool IsDotConfigTab => SelectedTabIndex == 1;
    public bool IsClientSettingsTab => SelectedTabIndex == 2;
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsWorkspaceTab));
        OnPropertyChanged(nameof(IsDotConfigTab));
        OnPropertyChanged(nameof(IsClientSettingsTab));
    }

    partial void OnStatusMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatusMessage));
    }

    // ================= TAB 0: OWBM WORKSPACE BACKUP =================
    [ObservableProperty] private string _importSourceInput = "backup";
    [ObservableProperty] private string _exportDirInput = "backup/owbm-export";
    [ObservableProperty] private bool _hasWorkspacePreview;
    [ObservableProperty] private string _previewSourceBadge = string.Empty;
    [ObservableProperty] private string _previewResolvedPath = string.Empty;
    [ObservableProperty] private bool _previewHasFeedsConfig;
    [ObservableProperty] private string _previewFeedsSummary = string.Empty;
    [ObservableProperty] private bool _importFeeds = true;
    [ObservableProperty] private int _feedsConflictModeIndex; // 0: Merge, 1: Overwrite
    [ObservableProperty] private int _targetConflictModeIndex; // 0: Overwrite, 1: Merge, 2: Skip
    [ObservableProperty] private int _selectedAfterImportIndex;
    private string? _stagedUploadId;
    private string? _resolvedImportPath;

    public ObservableCollection<ImportTargetCheckItem> PreviewTargets { get; } = [];
    public ObservableCollection<string> SelectAfterImportOptions { get; } = ["保持当前目标不变"];

    // ================= TAB 1: SINGLE PLATFORM .CONFIG =================
    [ObservableProperty] private string _dotConfigFilePath = string.Empty;
    [ObservableProperty] private bool _hasDotConfigPreview;
    [ObservableProperty] private string _dotConfigStatsSummary = string.Empty;
    [ObservableProperty] private string _dotConfigDetectedBadge = string.Empty;
    [ObservableProperty] private string _dotConfigTargetPlatform = string.Empty;
    [ObservableProperty] private bool _dotConfigArchiveExists;
    [ObservableProperty] private bool _applyDotConfigToSrc = true;
    [ObservableProperty] private bool _saveDotConfigArchive = true;
    private string _loadedDotConfigContent = string.Empty;

    public ObservableCollection<string> DotConfigWarnings { get; } = [];
    public bool HasDotConfigWarnings => DotConfigWarnings.Count > 0;

    // ================= TAB 2: CLIENT SETTINGS.JSON =================
    [ObservableProperty] private bool _exportSettingsIncludeSecrets;
    [ObservableProperty] private string _settingsImportFilePath = string.Empty;
    [ObservableProperty] private bool _hasSettingsPreview;
    [ObservableProperty] private string _settingsPreviewSummary = string.Empty;
    [ObservableProperty] private string _settingsPreviewSecretBadge = string.Empty;
    [ObservableProperty] private int _settingsImportModeIndex; // 0: Merge, 1: ReplaceAll

    public ConfigTransferViewModel(
        OwbmConnectionSession session,
        SettingsStore settingsStore,
        Func<AppSettings> getSettings,
        Func<ConnectionProfile?> getActiveProfile,
        Func<bool> isConnected,
        Func<bool> canMutate,
        Action<string> notify,
        Func<string?, Task> onWorkspaceImportedAsync,
        Func<string, Task> onDotConfigImportedAsync,
        Action<AppSettings> onClientSettingsImported)
    {
        _session = session;
        _settingsStore = settingsStore;
        _getSettings = getSettings;
        _getActiveProfile = getActiveProfile;
        _isConnected = isConnected;
        _canMutate = canMutate;
        _notify = notify;
        _onWorkspaceImportedAsync = onWorkspaceImportedAsync;
        _onDotConfigImportedAsync = onDotConfigImportedAsync;
        _onClientSettingsImported = onClientSettingsImported;
    }

    public void PrepareOpen(int tabIndex, string? initialImportPath = null)
    {
        SelectedTabIndex = Math.Clamp(tabIndex, 0, 2);
        StatusMessage = string.Empty;
        IsStatusError = false;
        if (!string.IsNullOrWhiteSpace(initialImportPath))
            ImportSourceInput = initialImportPath.Trim();
    }

    private void SetStatus(string msg, bool isError = false)
    {
        StatusMessage = msg;
        IsStatusError = isError;
    }

    [RelayCommand]
    public void SwitchTab(string idx)
    {
        if (int.TryParse(idx, out var n))
            SelectedTabIndex = Math.Clamp(n, 0, 2);
    }

    // ----------------- TAB 0 COMMANDS -----------------

    [RelayCommand]
    public async Task BrowseImportFolderAsync()
    {
        if (RequestPickFolderAsync is null) return;
        var initial = ResolvePickerInitialDirectory(ImportSourceInput);
        var picked = await RequestPickFolderAsync("选择 owbm export 导出的配置目录（包含 manifest.json）", initial);
        if (string.IsNullOrWhiteSpace(picked)) return;
        ImportSourceInput = picked;
        await ScanImportPreviewAsync();
    }

    [RelayCommand]
    public async Task BrowseImportArchiveAsync()
    {
        if (RequestPickOpenFileAsync is null) return;
        var picked = await RequestPickOpenFileAsync(
            "选择 owbm 导出的压缩包或 manifest.json",
            "owbm 配置备份",
            ["*.zip", "*.tar.gz", "*.tgz", "*.gz", "manifest.json"]);
        if (string.IsNullOrWhiteSpace(picked)) return;
        ImportSourceInput = picked;
        await ScanImportPreviewAsync();
    }

    [RelayCommand]
    public async Task ScanImportPreviewAsync()
    {
        var api = _session.Api;
        if (api is null || !_isConnected())
        {
            SetStatus("尚未连接到 owbmd 服务端，请先连接后再扫描导入。", isError: true);
            return;
        }
        var raw = ImportSourceInput.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            SetStatus("请先输入路径或通过「选择文件夹 / 压缩包」选取备份源。", isError: true);
            return;
        }

        IsBusy = true;
        SetStatus("正在扫描并解析备份清单…");
        try
        {
            ImportPreviewResponse preview;
            var profile = _getActiveProfile();
            bool isLocalWsl = profile?.Kind == ConnectionKind.LocalWsl;
            bool isLocalWindowsFs = Directory.Exists(raw) || File.Exists(raw);

            if (isLocalWsl
                && WslPathHelper.TryWindowsToWslPath(raw, profile!.WslDistro, out var linuxPath))
            {
                preview = await api.PreviewImportSourceTargetsAsync(linuxPath);
            }
            else if (isLocalWindowsFs)
            {
                // Remote Linux server OR Windows UNC share (e.g. \\nas.lan\...) -> pack & upload via HTTP
                (string uploadFileName, byte[] bytes) = await Task.Run(() => PrepareUploadArchiveBytes(raw));
                SetStatus($"正在上传备份包 ({bytes.Length / 1024.0:F0} KB) 到服务端预览…");
                preview = await api.UploadPreviewImportSourceTargetsAsync(uploadFileName, bytes);
            }
            else
            {
                // Server-side path directly (e.g., relative `backup` or `/home/...` on remote Linux)
                preview = await api.PreviewImportSourceTargetsAsync(raw);
            }

            ApplyWorkspacePreview(preview);
            SetStatus($"预览就绪：发现 {preview.Targets.Count} 个源码目标与 {preview.FeedsCount} 个自定义包源。");
        }
        catch (Exception ex)
        {
            HasWorkspacePreview = false;
            PreviewTargets.Clear();
            SetStatus($"扫描备份失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static (string FileName, byte[] Bytes) PrepareUploadArchiveBytes(string localPath)
    {
        if (Directory.Exists(localPath))
        {
            var bytes = WslPathHelper.CreateZipBytesFromDirectory(localPath);
            var folderName = Path.GetFileName(localPath.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(folderName)) folderName = "owbm-backup";
            return ($"{folderName}.zip", bytes);
        }

        if (File.Exists(localPath))
        {
            var fname = Path.GetFileName(localPath);
            if (fname.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(localPath)
                    ?? throw new InvalidOperationException("无法确定 manifest.json 所在目录");
                return ("owbm-backup.zip", WslPathHelper.CreateZipBytesFromDirectory(parent));
            }
            return (fname, File.ReadAllBytes(localPath));
        }

        throw new FileNotFoundException($"路径不存在：{localPath}");
    }

    private void ApplyWorkspacePreview(ImportPreviewResponse p)
    {
        _stagedUploadId = p.UploadId;
        _resolvedImportPath = p.ResolvedPath;

        PreviewSourceBadge = p.UploadId is not null
            ? $"{p.SourceKind.ToUpperInvariant()} · 已上传暂存"
            : p.SourceKind switch
            {
                "zip" => "ZIP 压缩包",
                "tar.gz" => "TAR.GZ 压缩包",
                _ => "配置目录"
            };
        PreviewResolvedPath = p.ResolvedPath;
        PreviewHasFeedsConfig = p.HasFeedsConfig;
        ImportFeeds = p.HasFeedsConfig;
        PreviewFeedsSummary = !p.HasFeedsConfig
            ? "此备份不包含 packages/feeds.config"
            : p.FeedsDiffers
                ? $"共 {p.FeedsCount} 个包源（相对本地新增 {p.NewFeedsCount} 个，内容存在差异）"
                : $"共 {p.FeedsCount} 个包源（与本地完全一致）";
        FeedsConflictModeIndex = p.NewFeedsCount > 0 ? 0 : 1; // default Merge when adding new feeds

        PreviewTargets.Clear();
        SelectAfterImportOptions.Clear();
        SelectAfterImportOptions.Add("保持当前目标不变");
        foreach (var t in p.Targets)
        {
            PreviewTargets.Add(new ImportTargetCheckItem(t));
            SelectAfterImportOptions.Add(t.Name);
        }
        SelectedAfterImportIndex = 0;
        HasWorkspacePreview = true;
    }

    [RelayCommand]
    public void SelectAllPreviewTargets()
    {
        foreach (var t in PreviewTargets) t.IsSelected = true;
    }

    [RelayCommand]
    public void UnselectAllPreviewTargets()
    {
        foreach (var t in PreviewTargets) t.IsSelected = false;
    }

    [RelayCommand]
    public async Task ExecuteWorkspaceImportAsync()
    {
        var api = _session.Api;
        if (api is null || !_canMutate())
        {
            SetStatus("当前不可写入工作区（可能未连接或有编译任务正在运行）。", isError: true);
            return;
        }
        if (!HasWorkspacePreview)
        {
            await ScanImportPreviewAsync();
            if (!HasWorkspacePreview) return;
        }

        var selectedTargets = PreviewTargets.Where(t => t.IsSelected).Select(t => t.Name).ToList();
        if (selectedTargets.Count == 0 && !ImportFeeds)
        {
            SetStatus("请至少勾选一个源码目标或启用 feeds.config 导入。", isError: true);
            return;
        }

        IsBusy = true;
        SetStatus("正在导入选中的配置…");
        try
        {
            var feedsMode = FeedsConflictModeIndex == 0 ? FeedsConflictModeDto.Merge : FeedsConflictModeDto.Overwrite;
            var targetConflict = TargetConflictModeIndex switch
            {
                1 => TargetConflictModeDto.Merge,
                2 => TargetConflictModeDto.Skip,
                _ => TargetConflictModeDto.Overwrite
            };
            string? selectTarget = SelectedAfterImportIndex > 0 && SelectedAfterImportIndex < SelectAfterImportOptions.Count
                ? SelectAfterImportOptions[SelectedAfterImportIndex]
                : null;

            var req = new ImportTargetsRequest(
                Path: _stagedUploadId is null ? _resolvedImportPath : null,
                UploadId: _stagedUploadId,
                Targets: selectedTargets,
                ImportFeeds: ImportFeeds && PreviewHasFeedsConfig,
                FeedsMode: feedsMode,
                TargetConflict: targetConflict,
                SelectTarget: selectTarget);

            var res = await api.ImportSourceTargetsAsync(req);
            _stagedUploadId = null; // consumed on server
            var msg = string.IsNullOrWhiteSpace(res.Message)
                ? $"已成功导入 {res.Targets.Count} 个源码目标配置。"
                : res.Message;
            SetStatus(msg);
            _notify(msg);
            await _onWorkspaceImportedAsync(res.SelectedTarget);
        }
        catch (Exception ex)
        {
            SetStatus($"导入失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task BrowseExportDirectoryAsync()
    {
        if (RequestPickFolderAsync is null) return;
        var initial = ResolvePickerInitialDirectory(ExportDirInput);
        var picked = await RequestPickFolderAsync("选择导出目标文件夹（将写入 manifest.json、packages/、targets/）", initial);
        if (!string.IsNullOrWhiteSpace(picked))
            ExportDirInput = picked;
    }

    [RelayCommand]
    public async Task ExportWorkspaceToDirectoryAsync()
    {
        var api = _session.Api;
        if (api is null || !_isConnected())
        {
            SetStatus("尚未连接到 owbmd 服务端。", isError: true);
            return;
        }
        var raw = ExportDirInput.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            SetStatus("请填写导出目录路径。", isError: true);
            return;
        }
        IsBusy = true;
        SetStatus("正在导出配置目录…");
        try
        {
            var profile = _getActiveProfile();
            string serverPath = raw;
            if (profile?.Kind == ConnectionKind.LocalWsl
                && WslPathHelper.TryWindowsToWslPath(raw, profile.WslDistro, out var linuxPath))
            {
                serverPath = linuxPath;
            }
            var m = await api.ExportSourceTargetsAsync(serverPath);
            var msg = m.Message ?? $"已导出 {m.Targets.Count} 个源码目标到 {serverPath}";
            SetStatus(msg);
            _notify(msg);
        }
        catch (Exception ex)
        {
            SetStatus($"导出目录失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExportWorkspaceToZipAsync() => await ExportWorkspaceArchiveAsync("zip", ".zip");

    [RelayCommand]
    public async Task ExportWorkspaceToTarGzAsync() => await ExportWorkspaceArchiveAsync("tar.gz", ".tar.gz");

    private async Task ExportWorkspaceArchiveAsync(string format, string extension)
    {
        var api = _session.Api;
        if (api is null || !_isConnected() || RequestPickSaveFileAsync is null)
        {
            SetStatus("尚未连接到 owbmd 服务端。", isError: true);
            return;
        }
        var suggested = $"owbm-backup-{DateTime.Now:yyyyMMdd-HHmm}{extension}";
        var dest = await RequestPickSaveFileAsync(
            $"导出 owbm 配置为 {format.ToUpperInvariant()} 压缩包",
            suggested,
            $"{format.ToUpperInvariant()} 压缩包",
            [$"*{extension}"]);
        if (string.IsNullOrWhiteSpace(dest)) return;

        IsBusy = true;
        SetStatus($"正在打包并下载 {format} 压缩包…");
        try
        {
            await api.DownloadExportArchiveAsync(format, dest);
            var msg = $"已导出 owbm 完整配置压缩包到 {dest}";
            SetStatus(msg);
            _notify(msg);
        }
        catch (Exception ex)
        {
            SetStatus($"导出压缩包失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ----------------- TAB 1 COMMANDS (OPENWRT .CONFIG) -----------------

    [RelayCommand]
    public async Task BrowseDotConfigFileAsync()
    {
        var api = _session.Api;
        if (api is null || !_isConnected() || RequestPickOpenFileAsync is null)
        {
            SetStatus("请先连接到 owbmd 服务端再导入 .config。", isError: true);
            return;
        }
        var picked = await RequestPickOpenFileAsync(
            "选择 OpenWrt .config 或 diffconfig 文件",
            "OpenWrt 配置文件",
            ["*.config", ".config", "*.cfg", "*.txt", "*.*"]);
        if (string.IsNullOrWhiteSpace(picked)) return;

        IsBusy = true;
        SetStatus("正在解析 .config 文件…");
        try
        {
            var text = await File.ReadAllTextAsync(picked);
            _loadedDotConfigContent = text;
            DotConfigFilePath = picked;
            var p = await api.PreviewDotConfigAsync(text);

            DotConfigStatsSummary = $"共 {p.LineCount} 行 · 已启用 (=y) {p.EnabledYCount} 项 · 模块 (=m) {p.ModuleMCount} 项 · 源码目标 {p.CurrentOwbmTarget}";
            DotConfigDetectedBadge = !string.IsNullOrWhiteSpace(p.DetectedPlatform)
                ? $"自动识别平台：{p.DetectedPlatform}"
                : "未自动识别平台（请手动指定）";
            DotConfigTargetPlatform = p.DetectedPlatform ?? p.CurrentPlatform ?? string.Empty;
            DotConfigArchiveExists = p.ArchiveExists;

            DotConfigWarnings.Clear();
            foreach (var w in p.Warnings) DotConfigWarnings.Add(w);
            OnPropertyChanged(nameof(HasDotConfigWarnings));
            HasDotConfigPreview = true;
            SetStatus(p.IsValidConfig
                ? $"解析成功：{DotConfigDetectedBadge}"
                : "警告：文件未包含有效 CONFIG_* 项，请检查后确认。",
                isError: !p.IsValidConfig);
        }
        catch (Exception ex)
        {
            HasDotConfigPreview = false;
            SetStatus($"读取或解析 .config 失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExecuteDotConfigImportAsync()
    {
        var api = _session.Api;
        if (api is null || !_canMutate())
        {
            SetStatus("当前不可写入工作区（可能未连接或有编译任务正在运行）。", isError: true);
            return;
        }
        if (string.IsNullOrWhiteSpace(_loadedDotConfigContent))
        {
            SetStatus("请先选择要导入的 .config 文件。", isError: true);
            return;
        }

        IsBusy = true;
        SetStatus("正在写入 .config 并更新平台存档…");
        try
        {
            var res = await api.ImportDotConfigAsync(new ImportDotConfigRequest(
                Content: _loadedDotConfigContent,
                TargetPlatform: string.IsNullOrWhiteSpace(DotConfigTargetPlatform) ? null : DotConfigTargetPlatform.Trim(),
                ApplyToSrc: ApplyDotConfigToSrc,
                SaveArchive: SaveDotConfigArchive));

            SetStatus(res.Message);
            _notify(res.Message);
            await _onDotConfigImportedAsync(res.Platform);
        }
        catch (Exception ex)
        {
            SetStatus($"导入 .config 失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public Task ExportActiveDotConfigAsync() => ExportDotConfigCoreAsync(fromSource: true);

    [RelayCommand]
    public Task ExportArchiveDotConfigAsync() => ExportDotConfigCoreAsync(fromSource: false);

    private async Task ExportDotConfigCoreAsync(bool fromSource)
    {
        var api = _session.Api;
        if (api is null || !_isConnected() || RequestPickSaveFileAsync is null)
        {
            SetStatus("尚未连接到 owbmd 服务端。", isError: true);
            return;
        }
        IsBusy = true;
        SetStatus("正在读取服务端 .config…");
        try
        {
            var (suggested, content) = await api.ExportDotConfigAsync(fromSource: fromSource);
            var dest = await RequestPickSaveFileAsync(
                fromSource ? "导出当前源码树 .config" : "导出当前平台存档 .config",
                suggested,
                "OpenWrt 配置文件",
                ["*.config", "*.*"]);
            if (string.IsNullOrWhiteSpace(dest))
            {
                SetStatus(string.Empty);
                return;
            }
            await File.WriteAllTextAsync(dest, content);
            var msg = $"已导出 .config 到 {dest}";
            SetStatus(msg);
            _notify(msg);
        }
        catch (Exception ex)
        {
            SetStatus($"导出 .config 失败：{ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ----------------- TAB 2 COMMANDS (CLIENT SETTINGS.JSON) -----------------

    [RelayCommand]
    public async Task ExportClientSettingsAsync()
    {
        if (RequestPickSaveFileAsync is null) return;
        var suggested = $"owbm-desktop-settings-{DateTime.Now:yyyyMMdd}.json";
        var dest = await RequestPickSaveFileAsync(
            "导出桌面客户端设置 (settings.json)",
            suggested,
            "JSON 配置文件",
            ["*.json"]);
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            SettingsBackupService.ExportToFile(_getSettings(), dest, ExportSettingsIncludeSecrets);
            var msg = ExportSettingsIncludeSecrets
                ? $"已导出客户端设置（含本机加密凭据）到 {dest}"
                : $"已导出脱敏客户端设置到 {dest}";
            SetStatus(msg);
            _notify(msg);
        }
        catch (Exception ex)
        {
            SetStatus($"导出客户端设置失败：{ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    public async Task BrowseClientSettingsFileAsync()
    {
        if (RequestPickOpenFileAsync is null) return;
        var picked = await RequestPickOpenFileAsync(
            "选择要导入的客户端 settings.json",
            "JSON 配置文件",
            ["*.json"]);
        if (string.IsNullOrWhiteSpace(picked)) return;
        try
        {
            var prev = SettingsBackupService.PreviewFile(picked);
            SettingsImportFilePath = prev.FilePath;
            SettingsPreviewSummary = $"连接 Profile：{prev.ProfileCount} 个 · 路由器配置：{prev.RouterCount} 个 · 主题：{prev.Theme} · 关闭策略：{prev.CloseBehavior}";
            SettingsPreviewSecretBadge = prev.ContainsEncryptedSecrets ? "包含本机 DPAPI 加密凭据" : "不含加密凭据（已脱敏）";
            HasSettingsPreview = true;
            SetStatus("已解析客户端设置文件，请选择合并或替换后确认导入。");
        }
        catch (Exception ex)
        {
            HasSettingsPreview = false;
            SetStatus($"解析 settings.json 失败：{ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    public void ExecuteClientSettingsImport()
    {
        if (!HasSettingsPreview || string.IsNullOrWhiteSpace(SettingsImportFilePath))
        {
            SetStatus("请先选择要导入的 settings.json 文件。", isError: true);
            return;
        }
        try
        {
            var mode = SettingsImportModeIndex == 0
                ? SettingsImportMode.MergeProfilesAndRouters
                : SettingsImportMode.ReplaceAll;
            var outcome = SettingsBackupService.ImportFromFile(
                _settingsStore,
                _getSettings(),
                SettingsImportFilePath,
                mode);
            _onClientSettingsImported(outcome.Settings);
            SetStatus(outcome.Message);
            _notify(outcome.Message);
        }
        catch (Exception ex)
        {
            SetStatus($"导入客户端设置失败：{ex.Message}", isError: true);
        }
    }

    private string? ResolvePickerInitialDirectory(string currentInput)
    {
        if (Directory.Exists(currentInput))
            return currentInput;
        var profile = _getActiveProfile();
        if (profile?.Kind == ConnectionKind.LocalWsl && !string.IsNullOrWhiteSpace(profile.WorkspaceRoot))
        {
            var unc = WslPathHelper.ToWindowsUncPath(profile.WslDistro, profile.WorkspaceRoot);
            if (Directory.Exists(unc))
                return unc;
        }
        return null;
    }
}
