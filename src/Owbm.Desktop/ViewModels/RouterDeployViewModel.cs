using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Owbm.Core.Client;
using Owbm.Core.Deploy;
using Owbm.Core.Security;
using Owbm.Core.Settings;
using Owbm.Desktop.Platform.Windows;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public partial class RouterDeployViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly OwbmConnectionSession _conn;
    private readonly RouterDeployService _deployService = new();
    private readonly Action<string> _notify;

    public Func<string, string, Task<bool>>? RequestFlashConfirmationAsync { get; set; }

    public ObservableCollection<RouterProfile> Routers { get; } = [];
    [ObservableProperty] private RouterProfile? _selectedRouter;

    // Router editor fields
    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string _editHost = "192.168.110.1";
    [ObservableProperty] private int _editPort = 22;
    [ObservableProperty] private string _editUsername = "root";
    [ObservableProperty] private int _editAuthTypeIndex; // 0: Password, 1: PrivateKey
    [ObservableProperty] private string _editSecretPlain = string.Empty;
    [ObservableProperty] private string _editPrivateKeyPath = string.Empty;
    [ObservableProperty] private string _editExpectedBoard = string.Empty;
    [ObservableProperty] private string _editRemoteTmpDir = "/tmp";
    [ObservableProperty] private int _editUploadModeIndex; // 0: Auto, 1: SFTP, 2: SCP, 3: SSH Pipe

    public bool IsPrivateKeyAuth => EditAuthTypeIndex == 1;
    partial void OnEditAuthTypeIndexChanged(int value) => OnPropertyChanged(nameof(IsPrivateKeyAuth));

    // Deployment wizard state
    public ObservableCollection<ArtifactDto> AvailableArtifacts { get; } = [];
    [ObservableProperty] private ArtifactDto? _selectedArtifact;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _progressMessage = "请先选择目标路由器与固件，再执行 Step 1 预检。";

    // Step 1: Preflight
    [ObservableProperty] private RouterPreflightReport? _preflightReport;
    [ObservableProperty] private string _preflightSummary = "尚未执行预检";
    [ObservableProperty] private string _preflightWarningsText = string.Empty;
    [ObservableProperty] private bool _hasPreflightWarnings;

    // Step 2/3: Upload + SHA256
    [ObservableProperty] private string _uploadedRemotePath = string.Empty;
    [ObservableProperty] private bool _isUploadVerified;
    [ObservableProperty] private string _verifySummary = "尚未上传固件";

    // Step 4: Sysupgrade options
    [ObservableProperty] private bool _keepConfig = true;
    [ObservableProperty] private bool _testOnlyDryRun = true;
    [ObservableProperty] private bool _showAdvancedForceOption;
    [ObservableProperty] private bool _forceFlashFlag;
    [ObservableProperty] private bool _waitForRebootRecovery = true;
    public ObservableCollection<string> DeployLogs { get; } = [];

    public RouterDeployViewModel(
        AppSettings settings,
        SettingsStore settingsStore,
        OwbmConnectionSession conn,
        Action<string> notify)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        _conn = conn;
        _notify = notify;

        foreach (var r in _settings.Routers)
            Routers.Add(r);
        SelectedRouter = Routers.FirstOrDefault();
    }

    partial void OnSelectedRouterChanged(RouterProfile? value)
    {
        if (value is null) return;
        EditName = value.Name;
        EditHost = value.Host;
        EditPort = value.Port;
        EditUsername = value.Username;
        EditAuthTypeIndex = (int)value.AuthType;
        EditSecretPlain = string.Empty;
        EditPrivateKeyPath = value.PrivateKeyPath ?? string.Empty;
        EditExpectedBoard = value.ExpectedBoardPattern;
        EditRemoteTmpDir = value.RemoteTmpDir;
        EditUploadModeIndex = (int)value.UploadMode;
        PreflightReport = null;
        PreflightSummary = "尚未执行预检";
        HasPreflightWarnings = false;
        IsUploadVerified = false;
        UploadedRemotePath = string.Empty;
        VerifySummary = "尚未上传固件";
    }

    partial void OnSelectedArtifactChanged(ArtifactDto? oldValue, ArtifactDto? newValue)
    {
        if (string.Equals(oldValue?.Id, newValue?.Id, StringComparison.Ordinal))
            return;

        // Safety safeguard: switching firmware must invalidate previous remote upload/verify state
        if (IsUploadVerified || !string.IsNullOrEmpty(UploadedRemotePath))
        {
            IsUploadVerified = false;
            UploadedRemotePath = string.Empty;
            VerifySummary = newValue is null
                ? "尚未上传固件"
                : "已切换待部署固件，请重新上传并校验 SHA256";
        }

        // Re-evaluate board/space warnings against the newly chosen artifact if preflight already ran
        if (PreflightReport is not null && SelectedRouter is not null)
        {
            var warnings = RouterDeployService.EvaluatePreflightWarnings(
                SelectedRouter,
                PreflightReport.BoardName,
                PreflightReport.TmpFreeMb,
                newValue);
            HasPreflightWarnings = warnings.Count > 0;
            PreflightWarningsText = string.Join(Environment.NewLine, warnings);
        }
    }

    public void SyncArtifacts(IEnumerable<ArtifactDto> artifacts)
    {
        var keepId = SelectedArtifact?.Id;
        AvailableArtifacts.Clear();
        foreach (var a in artifacts)
            AvailableArtifacts.Add(a);
        SelectedArtifact = AvailableArtifacts.FirstOrDefault(a => a.Id == keepId) ?? AvailableArtifacts.FirstOrDefault();
    }

    public void ReloadRoutersFromSettings()
    {
        var keepId = SelectedRouter?.Id;
        Routers.Clear();
        foreach (var r in _settings.Routers)
            Routers.Add(r);
        SelectedRouter = Routers.FirstOrDefault(r => r.Id == keepId) ?? Routers.FirstOrDefault();
    }

    [RelayCommand]
    public void AddRouterProfile()
    {
        var r = new RouterProfile
        {
            Name = $"新路由器 #{Routers.Count + 1}",
            Host = "192.168.1.1"
        };
        _settings.Routers.Add(r);
        Routers.Add(r);
        SelectedRouter = r;
        _settingsStore.Save(_settings);
    }

    [RelayCommand]
    public void SaveRouterProfile()
    {
        if (SelectedRouter is null) return;
        SelectedRouter.Name = string.IsNullOrWhiteSpace(EditName) ? SelectedRouter.Host : EditName.Trim();
        SelectedRouter.Host = EditHost.Trim();
        SelectedRouter.Port = Math.Clamp(EditPort, 1, 65535);
        SelectedRouter.Username = string.IsNullOrWhiteSpace(EditUsername) ? "root" : EditUsername.Trim();
        SelectedRouter.AuthType = (RouterAuthType)Math.Clamp(EditAuthTypeIndex, 0, 1);
        SelectedRouter.PrivateKeyPath = string.IsNullOrWhiteSpace(EditPrivateKeyPath) ? null : EditPrivateKeyPath.Trim();
        SelectedRouter.ExpectedBoardPattern = EditExpectedBoard.Trim();
        SelectedRouter.RemoteTmpDir = string.IsNullOrWhiteSpace(EditRemoteTmpDir) ? "/tmp" : EditRemoteTmpDir.Trim();
        SelectedRouter.UploadMode = (RouterUploadMode)Math.Clamp(EditUploadModeIndex, 0, 3);
        if (!string.IsNullOrWhiteSpace(EditSecretPlain))
        {
            SelectedRouter.ProtectedSecret = SecretProtector.Protect(EditSecretPlain);
            EditSecretPlain = string.Empty;
        }
        _settingsStore.Save(_settings);
        _notify($"路由器配置「{SelectedRouter.Name}」已保存（凭据经 Windows DPAPI 加密存储）。");
    }

    [RelayCommand]
    public void DeleteRouterProfile()
    {
        if (SelectedRouter is null || Routers.Count <= 1) return;
        var toDel = SelectedRouter;
        _settings.Routers.Remove(toDel);
        Routers.Remove(toDel);
        SelectedRouter = Routers.FirstOrDefault();
        _settingsStore.Save(_settings);
    }

    [RelayCommand]
    public async Task RunPreflightAsync()
    {
        if (SelectedRouter is null) return;
        SaveRouterProfile();

        IsBusy = true;
        ProgressPercent = 10;
        ProgressMessage = $"正在直连路由器 SSH {SelectedRouter.Host}:{SelectedRouter.Port} 执行预检…";
        AppendLog($">>> [Step 1] 连接 {SelectedRouter.Username}@{SelectedRouter.Host}:{SelectedRouter.Port} 预检设备信息…");
        try
        {
            var report = await _deployService.PreflightAsync(SelectedRouter, SelectedArtifact);
            PreflightReport = report;
            PreflightSummary =
                $"机型：{report.ModelName} ({report.BoardName}) | 系统：{report.OpenWrtRelease} | 内核：{report.KernelInfo} | {SelectedRouter.RemoteTmpDir} 可用：{report.TmpFreeMb} / {report.TmpTotalMb} MB";
            HasPreflightWarnings = report.HasBlockingWarning;
            PreflightWarningsText = string.Join(Environment.NewLine, report.Warnings);
            ProgressPercent = 25;
            ProgressMessage = report.HasBlockingWarning
                ? "预检完成，但存在高风险警告，请仔细核对后再上传！"
                : "预检通过：路由器在线且 /tmp 空间与机型检查正常。";
            AppendLog($"✓ 预检结果：{PreflightSummary}");
            foreach (var w in report.Warnings)
                AppendLog($"⚠ 警告：{w}");
        }
        catch (Exception ex)
        {
            PreflightSummary = $"预检失败：{ex.Message}";
            ProgressMessage = PreflightSummary;
            AppendLog($"✗ 预检失败：{ex.Message}");
            _notify($"连接路由器预检失败：{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task UploadAndVerifyAsync()
    {
        if (SelectedRouter is null || SelectedArtifact is null || _conn.Api is null || _conn.CurrentProfile is null)
        {
            _notify("请先连接构建服务并选择目标路由器与固件产物。");
            return;
        }
        SaveRouterProfile();

        IsBusy = true;
        IsUploadVerified = false;
        UploadedRemotePath = string.Empty;
        AppendLog($">>> [Step 2-3] 开始上传并校验 {SelectedArtifact.FileName} ({SelectedArtifact.SizeBytes / 1024 / 1024.0:F2} MB)…");

        var progress = new Progress<DeployProgress>(p => Dispatcher.UIThread.Post(() =>
        {
            ProgressPercent = p.Percent;
            ProgressMessage = p.Message;
        }));
        var traceLog = new Progress<string>(line => Dispatcher.UIThread.Post(() => AppendLog(line)));

        try
        {
            var res = await _deployService.UploadAndVerifyAsync(
                SelectedRouter,
                _conn.CurrentProfile,
                _conn.Api,
                SelectedArtifact,
                progress,
                traceLog);

            IsUploadVerified = res.Success;
            UploadedRemotePath = res.Success ? res.RemotePath : string.Empty;
            VerifySummary = res.Message;
            AppendLog(res.Success ? $"✓ {res.Message}" : $"✗ {res.Message}");
            _notify(res.Message);
        }
        catch (Exception ex)
        {
            VerifySummary = $"上传或校验失败：{ex.Message}";
            AppendLog($"✗ {VerifySummary}");
            _notify(VerifySummary);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExecuteSysupgradeAsync()
    {
        if (SelectedRouter is null || !IsUploadVerified || string.IsNullOrWhiteSpace(UploadedRemotePath))
        {
            _notify("请先完成 Step 2-3 上传与 SHA256 强校验。");
            return;
        }

        var opts = new SysupgradeOptions(
            KeepConfig: KeepConfig,
            TestOnly: TestOnlyDryRun,
            ForceFlash: ShowAdvancedForceOption && ForceFlashFlag,
            WaitForRebootRecovery: WaitForRebootRecovery);

        string previewCmd = RouterDeployService.BuildSysupgradeCommand(UploadedRemotePath, opts);

        // Mandatory modal double-confirmation before actual firmware flashing!
        if (!opts.TestOnly && RequestFlashConfirmationAsync is not null)
        {
            string warnBody =
                $"即将对路由器 {SelectedRouter.Name} ({SelectedRouter.Host}) 执行不可逆固件刷写！\n\n" +
                $"执行命令：{previewCmd}\n" +
                $"保留配置：{(opts.KeepConfig ? "是" : "否（-n 清除配置）")}\n" +
                $"强制刷机 (-F)：{(opts.ForceFlash ? "是（高风险）" : "否")}\n" +
                (HasPreflightWarnings ? $"\n⚠ 存在预检警告：\n{PreflightWarningsText}\n" : string.Empty) +
                "\n请确认刷机期间不要断电！是否继续？";
            bool confirmed = await RequestFlashConfirmationAsync("二次确认：执行路由器刷机 (sysupgrade)", warnBody);
            if (!confirmed)
            {
                AppendLog(">>> 用户取消了刷机操作。");
                return;
            }
        }

        IsBusy = true;
        ProgressMessage = opts.TestOnly ? "正在执行 sysupgrade -T 干跑测试…" : "正在刷写固件并等待路由器重启…";
        var logProg = new Progress<string>(line => Dispatcher.UIThread.Post(() => AppendLog(line)));

        try
        {
            var res = await _deployService.ExecuteSysupgradeAsync(SelectedRouter, UploadedRemotePath, opts, logProg);
            ProgressMessage = res.Message;
            AppendLog(res.CommandSucceeded ? $"✓ {res.Message}" : $"✗ {res.Message}");
            _notify(res.Message);

            if (!opts.TestOnly && res.RouterRecovered && _settings.EnableToastNotifications)
            {
                WindowsShellHelper.ShowToastNotification(
                    $"路由器刷机完成并已上线：{SelectedRouter.Name}",
                    $"{SelectedRouter.Host} 已重新恢复 SSH 响应。");
            }
        }
        catch (Exception ex)
        {
            ProgressMessage = $"执行刷机失败：{ex.Message}";
            AppendLog($"✗ {ProgressMessage}");
            _notify(ProgressMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void AppendLog(string line)
    {
        DeployLogs.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
        if (DeployLogs.Count > 500)
            DeployLogs.RemoveAt(0);
    }
}
