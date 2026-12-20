using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Owbm.Core.Client;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public sealed partial class FeedRowViewModel : ObservableObject
{
    public FeedStatusDto Dto { get; }
    public string Name => Dto.Name;
    public string Url => string.IsNullOrWhiteSpace(Dto.Url) ? Dto.RemoteUrl : Dto.Url;
    public string BranchAndCommit => !Dto.DirExists
        ? "未下载"
        : Dto.IsGit
            ? $"{Dto.LocalBranch} @ {Dto.LocalShort} ({Dto.LocalDate})"
            : "本地目录（非 Git）";
    public string StatusBadges
    {
        get
        {
            var tags = new List<string>();
            if (Dto.InstalledInCustom) tags.Add(Dto.CustomOutdated ? "已安装(有更新)" : "已安装");
            if (Dto.ListState == PackageListStateDto.Enabled) tags.Add("清单启用");
            else if (Dto.ListState == PackageListStateDto.Commented) tags.Add("清单注释");
            if (Dto.DirtyCount > 0) tags.Add($"脏文件:{Dto.DirtyCount}");
            if (Dto.RemoteMismatch) tags.Add("URL不一致");
            return tags.Count > 0 ? string.Join(" · ", tags) : "未加入清单";
        }
    }

    private static readonly IBrush SuccessBrush = new SolidColorBrush(Color.Parse("#4ADE80"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly IBrush DangerBrush = new SolidColorBrush(Color.Parse("#F87171"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#6B7487"));

    public bool IsInstalled => Dto.InstalledInCustom;
    public bool IsOutdated => Dto.InstalledInCustom && Dto.CustomOutdated;
    public bool IsNotDownloaded => !Dto.DirExists;
    public bool IsListEnabled => Dto.ListState == PackageListStateDto.Enabled;
    public bool IsListCommented => Dto.ListState == PackageListStateDto.Commented;
    public bool HasDirtyFiles => Dto.DirtyCount > 0;
    public string DirtyBadgeText => $"脏文件:{Dto.DirtyCount}";
    public bool HasRemoteMismatch => Dto.RemoteMismatch;
    public bool CanDeleteFromConfig => Dto.InFeedsConfig;

    [ObservableProperty] private string _updateStatusText = "未检查远端";
    [ObservableProperty] private IBrush _updateStatusBrush = MutedBrush;

    public FeedRowViewModel(FeedStatusDto dto)
    {
        Dto = dto;
    }

    public void ApplyUpdateResult(FeedUpdateResultDto r)
    {
        switch (r.Status)
        {
            case FeedUpdateStatusDto.UpToDate:
                UpdateStatusText = $"已最新 ({r.LocalShort})";
                UpdateStatusBrush = SuccessBrush;
                break;
            case FeedUpdateStatusDto.UpdateAvailable:
                UpdateStatusText = $"有新提交 ({r.LocalShort} → {r.RemoteShort})";
                UpdateStatusBrush = WarningBrush;
                break;
            case FeedUpdateStatusDto.NotDownloaded:
                UpdateStatusText = "尚未下载";
                UpdateStatusBrush = MutedBrush;
                break;
            case FeedUpdateStatusDto.Error:
                UpdateStatusText = $"检查失败: {r.Error}";
                UpdateStatusBrush = DangerBrush;
                break;
        }
    }
}

public sealed record InstalledPackageRow(InstalledCustomPkgDto Dto)
{
    public string Name => Dto.Name;
    public int FileCount => Dto.FileCount;
    public bool Outdated => Dto.Outdated;
    public bool HasSource => !string.IsNullOrWhiteSpace(Dto.SourceInPackages);
    public string SourceText => HasSource ? $"来源 packages/{Dto.SourceInPackages}" : "来源：本地手动放入";
    public bool IsListEnabled => Dto.ListState == PackageListStateDto.Enabled;
    public bool IsListCommented => Dto.ListState == PackageListStateDto.Commented;
    public bool IsListAbsent => Dto.ListState == PackageListStateDto.Absent;
}

public partial class PackagesViewModel : ObservableObject
{
    private readonly OwbmConnectionSession _conn;
    private readonly Func<bool> _canMutate;
    private readonly Action<string> _notify;
    private readonly Action<TaskSummary> _onTaskStarted;

    [ObservableProperty] private int _selectedTabIndex; // 0: Feeds, 1: Packagelist, 2: Installed
    public bool IsFeedsTab => SelectedTabIndex == 0;
    public bool IsListTab => SelectedTabIndex == 1;
    public bool IsInstalledTab => SelectedTabIndex == 2;

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsFeedsTab));
        OnPropertyChanged(nameof(IsListTab));
        OnPropertyChanged(nameof(IsInstalledTab));
    }

    // Tab 1: Custom Package Feeds
    private readonly Dictionary<string, (string LocalCommit, FeedUpdateResultDto Result)> _updateResultCache =
        new(StringComparer.OrdinalIgnoreCase);
    private string _savedFeedsRawConfig = string.Empty;

    public ObservableCollection<FeedRowViewModel> Feeds { get; } = [];
    public ObservableCollection<FeedRowViewModel> FilteredFeeds { get; } = [];
    [ObservableProperty] private string _feedFilterQuery = string.Empty;
    [ObservableProperty] private string _feedsConfigPath = string.Empty;
    [ObservableProperty] private string _feedsRawConfig = string.Empty;
    [ObservableProperty] private bool _isFeedsRawDirty;
    [ObservableProperty] private bool _showRawFeedsEditor;
    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _newFeedName = string.Empty;
    [ObservableProperty] private string _newFeedUrl = string.Empty;
    [ObservableProperty] private string _newFeedRevision = string.Empty;

    // Tab 2: Platform packagelist.txt (Visual + Raw dual view)
    public ObservableCollection<PackageListEntryDto> PackageListEntries { get; } = [];
    [ObservableProperty] private string _packageListFilePath = string.Empty;
    [ObservableProperty] private string _packageListRawDraft = string.Empty;
    [ObservableProperty] private bool _isPackageListRawDirty;
    [ObservableProperty] private string _addPackageNameInput = string.Empty;
    [ObservableProperty] private string _syncCheckSummary = string.Empty;
    [ObservableProperty] private bool _hasMissingPackages;
    private string _savedPackageListRaw = string.Empty;

    // Tab 3: Installed custom packages in srcs/<target>/package/custom/
    public ObservableCollection<InstalledPackageRow> InstalledPackages { get; } = [];

    public PackagesViewModel(
        OwbmConnectionSession conn,
        Func<bool> canMutate,
        Action<string> notify,
        Action<TaskSummary> onTaskStarted)
    {
        _conn = conn;
        _canMutate = canMutate;
        _notify = notify;
        _onTaskStarted = onTaskStarted;
    }

    partial void OnPackageListRawDraftChanged(string value)
    {
        IsPackageListRawDirty = !string.Equals(value, _savedPackageListRaw, StringComparison.Ordinal);
    }

    partial void OnFeedsRawConfigChanged(string value)
    {
        IsFeedsRawDirty = !string.Equals(value, _savedFeedsRawConfig, StringComparison.Ordinal);
    }

    partial void OnFeedFilterQueryChanged(string value) => RebuildFilteredFeeds();

    private void RebuildFilteredFeeds()
    {
        var q = FeedFilterQuery.Trim();
        FilteredFeeds.Clear();
        foreach (var f in Feeds)
        {
            if (string.IsNullOrEmpty(q)
                || f.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || f.Url.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredFeeds.Add(f);
            }
        }
    }

    private void ApplyFeedsResponse(PackageFeedsResponse feedsResp)
    {
        FeedsConfigPath = feedsResp.ConfigPath;
        _savedFeedsRawConfig = feedsResp.RawConfig;
        FeedsRawConfig = feedsResp.RawConfig;
        IsFeedsRawDirty = false;
        Feeds.Clear();
        foreach (var f in feedsResp.Feeds)
        {
            var row = new FeedRowViewModel(f);
            if (_updateResultCache.TryGetValue(f.Name, out var cached)
                && string.Equals(cached.LocalCommit, f.LocalCommit, StringComparison.Ordinal))
            {
                row.ApplyUpdateResult(cached.Result);
            }
            Feeds.Add(row);
        }
        RebuildFilteredFeeds();
    }

    [RelayCommand]
    public void SwitchTab(string idx)
    {
        if (int.TryParse(idx, out var n))
            SelectedTabIndex = n;
    }

    [RelayCommand]
    public void ToggleRawFeedsEditor() => ShowRawFeedsEditor = !ShowRawFeedsEditor;

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        var api = _conn.Api;
        if (api is null) return;
        try
        {
            var feedsResp = await api.GetPackageFeedsAsync();
            ApplyFeedsResponse(feedsResp);

            var listResp = await api.GetPackageListAsync();
            ApplyPackageListResponse(listResp);

            var instResp = await api.GetInstalledPackagesAsync();
            InstalledPackages.Clear();
            foreach (var it in instResp.Items)
                InstalledPackages.Add(new InstalledPackageRow(it));
        }
        catch (Exception ex)
        {
            _notify($"加载软件包中心失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task AddFeedAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || string.IsNullOrWhiteSpace(NewFeedName) || string.IsNullOrWhiteSpace(NewFeedUrl))
            return;
        try
        {
            var resp = await api.AddPackageFeedAsync(new AddPackageFeedRequest(
                "src-git",
                NewFeedName.Trim(),
                NewFeedUrl.Trim(),
                string.IsNullOrWhiteSpace(NewFeedRevision) ? null : NewFeedRevision.Trim()));
            NewFeedName = string.Empty;
            NewFeedUrl = string.Empty;
            NewFeedRevision = string.Empty;
            ApplyFeedsResponse(resp);
            _notify("已添加自定义包源到 feeds.config（点击「同步」即可拉取仓库）。");
        }
        catch (Exception ex)
        {
            _notify($"添加包源失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task DeleteFeedAsync(FeedRowViewModel? feed)
    {
        var api = _conn.Api;
        if (api is null || feed is null || !feed.CanDeleteFromConfig || !_canMutate()) return;
        try
        {
            var resp = await api.DeletePackageFeedAsync(feed.Name);
            _updateResultCache.Remove(feed.Name);
            ApplyFeedsResponse(resp);
            _notify($"已从 feeds.config 移除包源「{feed.Name}」（本地 packages/{feed.Name} 目录保留不变）。");
        }
        catch (Exception ex)
        {
            _notify($"移除包源失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveFeedsRawConfigAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        try
        {
            var resp = await api.SavePackageFeedsRawAsync(FeedsRawConfig);
            ApplyFeedsResponse(resp);
            _notify("已保存 feeds.config 原文。");
        }
        catch (Exception ex)
        {
            _notify($"保存 feeds.config 失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CheckAllFeedUpdatesAsync()
    {
        var api = _conn.Api;
        if (api is null) return;
        IsCheckingUpdates = true;
        try
        {
            var res = await api.CheckFeedUpdatesAsync();
            var map = res.Results.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var row in Feeds)
            {
                if (map.TryGetValue(row.Name, out var item))
                {
                    _updateResultCache[row.Name] = (row.Dto.LocalCommit, item);
                    row.ApplyUpdateResult(item);
                }
            }
            int avail = res.Results.Count(r => r.Status == FeedUpdateStatusDto.UpdateAvailable);
            int errs = res.Results.Count(r => r.Status == FeedUpdateStatusDto.Error);
            _notify(errs > 0
                ? $"已完成 {res.Results.Count} 个包源检查：{avail} 个有新提交，{errs} 个检查失败。"
                : $"已完成 {res.Results.Count} 个包源的远端检查，其中 {avail} 个有新提交可更新。");
        }
        catch (Exception ex)
        {
            _notify($"检查包源更新失败：{ex.Message}");
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    public async Task SyncSingleFeedAsync(FeedRowViewModel? feed)
    {
        if (feed is null) return;
        await SyncFeedsCoreAsync([feed.Name]);
    }

    [RelayCommand]
    public Task SyncAllFeedsAsync() => SyncFeedsCoreAsync([]);

    private async Task SyncFeedsCoreAsync(IReadOnlyList<string> names)
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        try
        {
            var summary = await api.SyncFeedsAsync(names);
            _onTaskStarted(summary);
            _notify($"已启动包源同步任务：{summary.Title}");
        }
        catch (Exception ex)
        {
            _notify($"启动包源同步失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ToggleFeedInPackagelistAsync(FeedRowViewModel? feed)
    {
        var api = _conn.Api;
        if (api is null || feed is null || !_canMutate()) return;
        bool nextEnable = feed.Dto.ListState != PackageListStateDto.Enabled;
        try
        {
            var resp = await api.SavePackageListAsync(new SavePackageListRequest(
                SetPackage: new SetPackageListItemRequest(feed.Name, nextEnable)));
            ApplyPackageListResponse(resp);
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _notify($"更新清单失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task TogglePackageListEntryAsync(PackageListEntryDto? entry)
    {
        var api = _conn.Api;
        if (api is null || entry is null || !_canMutate()) return;
        try
        {
            var resp = await api.SavePackageListAsync(new SavePackageListRequest(ToggleLine: entry.LineIdx));
            ApplyPackageListResponse(resp);
            await RefreshFeedsAndInstalledSilentAsync();
        }
        catch (Exception ex)
        {
            _notify($"切换包启用状态失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RemovePackageListEntryAsync(PackageListEntryDto? entry)
    {
        var api = _conn.Api;
        if (api is null || entry is null || !_canMutate()) return;
        try
        {
            var resp = await api.SavePackageListAsync(new SavePackageListRequest(RemoveLine: entry.LineIdx));
            ApplyPackageListResponse(resp);
            await RefreshFeedsAndInstalledSilentAsync();
        }
        catch (Exception ex)
        {
            _notify($"移除清单项失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task AddPackageToListAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || string.IsNullOrWhiteSpace(AddPackageNameInput)) return;
        try
        {
            var resp = await api.SavePackageListAsync(new SavePackageListRequest(
                SetPackage: new SetPackageListItemRequest(AddPackageNameInput.Trim(), true)));
            AddPackageNameInput = string.Empty;
            ApplyPackageListResponse(resp);
            await RefreshFeedsAndInstalledSilentAsync();
        }
        catch (Exception ex)
        {
            _notify($"添加到清单失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SavePackageListRawAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        try
        {
            var resp = await api.SavePackageListAsync(new SavePackageListRequest(RawText: PackageListRawDraft));
            ApplyPackageListResponse(resp);
            await RefreshFeedsAndInstalledSilentAsync();
            _notify("已保存平台 packagelist.txt。");
        }
        catch (Exception ex)
        {
            _notify($"保存 packagelist.txt 失败：{ex.Message}");
        }
    }

    private async Task RefreshFeedsAndInstalledSilentAsync()
    {
        var api = _conn.Api;
        if (api is null) return;
        try
        {
            ApplyFeedsResponse(await api.GetPackageFeedsAsync());
            var instResp = await api.GetInstalledPackagesAsync();
            InstalledPackages.Clear();
            foreach (var it in instResp.Items)
                InstalledPackages.Add(new InstalledPackageRow(it));
        }
        catch { }
    }

    [RelayCommand]
    public async Task RunSyncCheckAsync()
    {
        var api = _conn.Api;
        if (api is null) return;
        try
        {
            var res = await api.GetPackageSyncCheckAsync();
            HasMissingPackages = res.Missing.Count > 0;
            SyncCheckSummary = res.Missing.Count == 0
                ? "清单中全部软件包在 packages/ 或 srcs/ 中均已就绪。"
                : $"发现 {res.Missing.Count} 个缺失包：{string.Join(", ", res.Missing)}";
        }
        catch (Exception ex)
        {
            _notify($"缺包检查失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task InstallAllFromListAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || IsBusy) return;
        IsBusy = true;
        try
        {
            var res = await api.InstallPackagesAsync([]);
            _notify(res.Errors.Count == 0
                ? $"已成功安装 {res.Installed.Count} 个自定义包到源码 package/custom/。"
                : $"已安装 {res.Installed.Count} 个，失败 {res.Errors.Count} 个：{string.Join("; ", res.Errors.Take(2))}");
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _notify($"安装自定义包失败：{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task InstallSinglePackageAsync(string? name)
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || IsBusy || string.IsNullOrWhiteSpace(name)) return;
        IsBusy = true;
        try
        {
            var res = await api.InstallPackagesAsync([name]);
            _notify(res.Errors.Count == 0
                ? $"已安装 {name} 到源码 package/custom/。"
                : $"安装 {name} 失败：{res.Errors[0]}");
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _notify($"安装 {name} 失败：{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RemoveInstalledPackageAsync(InstalledPackageRow? pkg)
    {
        var api = _conn.Api;
        if (api is null || pkg is null || !_canMutate() || IsBusy) return;
        IsBusy = true;
        try
        {
            var res = await api.RemoveInstalledPackageAsync(pkg.Name);
            _notify(res.Message);
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _notify($"移除 {pkg.Name} 失败：{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyPackageListResponse(PackageListResponse resp)
    {
        PackageListFilePath = resp.FilePath;
        _savedPackageListRaw = resp.RawText;
        PackageListRawDraft = resp.RawText;
        IsPackageListRawDirty = false;
        PackageListEntries.Clear();
        foreach (var e in resp.Entries)
            PackageListEntries.Add(e);
    }
}
