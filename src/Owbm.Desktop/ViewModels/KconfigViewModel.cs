using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Owbm.Core.Client;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public static class KconfigPromptParser
{
    // Matches OpenWrt ncurses dot-leaders, e.g. "base-files........ Base filesystem" or "ar3k-firmware.. Firmware for ..."
    private static readonly Regex DotLeaderRegex = new(@"^(?<title>.+?)\s*(?:\.{3,}\s*|\.{2}\s+)(?<desc>.+)$", RegexOptions.Compiled);
    private static readonly Regex TrailingDotsRegex = new(@"\s*\.{2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex MenuDashWrapRegex = new(@"^-{2,}\s*(.+?)\s*-{2,}$", RegexOptions.Compiled);

    public static (string Title, string Description) Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return (string.Empty, string.Empty);

        var trimmed = raw.Trim();
        var m = DotLeaderRegex.Match(trimmed);
        if (m.Success)
        {
            var title = m.Groups["title"].Value.Trim();
            var desc = m.Groups["desc"].Value.Trim();
            if (!string.IsNullOrEmpty(title))
                return (title, desc);
        }

        var clean = TrailingDotsRegex.Replace(trimmed, string.Empty).Trim();
        var dash = MenuDashWrapRegex.Match(clean);
        if (dash.Success)
            clean = dash.Groups[1].Value.Trim();

        return (clean, string.Empty);
    }

    public static string CleanTitle(string? raw)
    {
        var (t, d) = Parse(raw);
        return string.IsNullOrEmpty(t) ? (d ?? string.Empty) : t;
    }
}

public sealed partial class KconfigTreeNodeViewModel : ObservableObject
{
    private readonly Func<KconfigTreeNodeViewModel, Task>? _onExpand;

    public string MenuId { get; }
    public bool IsPlaceholder { get; }
    public bool HasServerChildren { get; }

    [ObservableProperty] private string _title;
    [ObservableProperty] private int _enabledItemCount;
    [ObservableProperty] private int _visibleItemCount;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _childrenLoaded;

    public bool HasEnabledBadge => !IsPlaceholder && EnabledItemCount > 0;
    public bool IsFolderClosed => !IsPlaceholder && HasServerChildren && !IsExpanded;
    public bool IsFolderOpen => !IsPlaceholder && HasServerChildren && IsExpanded;
    public bool IsLeafFile => !IsPlaceholder && !HasServerChildren;
    public ObservableCollection<KconfigTreeNodeViewModel> Children { get; } = [];

    private KconfigTreeNodeViewModel()
    {
        MenuId = "__placeholder__";
        _title = "加载中…";
        IsPlaceholder = true;
    }

    public static KconfigTreeNodeViewModel CreatePlaceholder() => new();

    public KconfigTreeNodeViewModel(
        KconfigMenuNodeDto dto,
        Func<KconfigTreeNodeViewModel, Task> onExpand)
    {
        _onExpand = onExpand;
        MenuId = dto.MenuId;
        HasServerChildren = dto.HasChildren;
        _title = KconfigPromptParser.CleanTitle(dto.Title);
        _enabledItemCount = dto.EnabledItemCount;
        _visibleItemCount = dto.VisibleItemCount;

        if (dto.HasChildren)
        {
            Children.Add(CreatePlaceholder());
        }
        else
        {
            _childrenLoaded = true;
        }
    }

    partial void OnEnabledItemCountChanged(int value) => OnPropertyChanged(nameof(HasEnabledBadge));

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsFolderClosed));
        OnPropertyChanged(nameof(IsFolderOpen));
        if (value && !ChildrenLoaded && !IsPlaceholder && _onExpand is not null)
        {
            _ = _onExpand(this);
        }
    }
}

public sealed record KconfigRowItem(
    KconfigItemDto Dto,
    string DisplayTitle,
    string DisplayDescription,
    bool IsScalar,
    bool IsSessionModified)
{
    public string Symbol => Dto.Symbol;
    public string FullSymbol => $"CONFIG_{Dto.Symbol}";
    public string Prompt => Dto.Prompt;
    public bool HasDescription => !string.IsNullOrWhiteSpace(DisplayDescription);
    public string Badge => Dto.Badge;
    public string Kind => Dto.Kind;
    public string Value => Dto.Value;
    public bool Locked => Dto.Locked;
    public string? LockReason => Dto.LockReason;
    public string MenuPathText => Dto.MenuPath.Count > 0 ? string.Join(" › ", Dto.MenuPath) : "主配置菜单";

    public bool IsLocked => Dto.Locked;
    public bool IsBuiltIn => !Dto.Locked && !IsScalar && Dto.Tri == "y";
    public bool IsModule => !Dto.Locked && !IsScalar && Dto.Tri == "m";
    public bool IsOff => !Dto.Locked && !IsScalar && Dto.Tri != "y" && Dto.Tri != "m";
    public bool IsEnabledState => Dto.Tri is "y" or "m" || (IsScalar && !string.IsNullOrWhiteSpace(Dto.Value.Trim('"')));

    public string StateLabel
    {
        get
        {
            if (IsLocked) return Dto.Tri == "y" ? "锁定 *" : Dto.Tri == "m" ? "锁定 M" : "已锁定";
            if (IsScalar)
            {
                var v = Dto.Value.Trim('"');
                if (string.IsNullOrEmpty(v)) return "(空)";
                return v.Length > 14 ? v[..13] + "…" : v;
            }
            return Dto.Tri switch
            {
                "y" => "内置 *",
                "m" => "模块 M",
                _ => "关闭"
            };
        }
    }

    public string PillToolTip => IsLocked && !string.IsNullOrWhiteSpace(LockReason)
        ? $"依赖锁定：{LockReason}"
        : IsScalar
            ? $"标量配置（{Kind}），点击选中并在下方编辑值"
            : $"点击切换三态（当前：{StateLabel}）";
}

public sealed record KconfigSubmenuTile(
    string MenuId,
    string Title,
    int EnabledItemCount,
    int VisibleItemCount)
{
    public string CountText => VisibleItemCount > 0 ? $"{EnabledItemCount} / {VisibleItemCount}" : "子目录";
}

public sealed partial class KconfigToastItem : ObservableObject
{
    private CancellationTokenSource? _dismissCts;

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string? DedupeKey { get; }
    public bool IsHovered { get; set; }

    [ObservableProperty] private string _title;
    [ObservableProperty] private string _message;
    [ObservableProperty] private string _kind; // "success" | "info" | "warning" | "error"

    public bool IsSuccess => Kind == "success";
    public bool IsInfo => Kind == "info";
    public bool IsWarning => Kind == "warning";
    public bool IsError => Kind == "error";
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public KconfigToastItem(string title, string message, string kind, string? dedupeKey = null)
    {
        _title = title;
        _message = message;
        _kind = kind;
        DedupeKey = dedupeKey;
    }

    partial void OnKindChanged(string value)
    {
        OnPropertyChanged(nameof(IsSuccess));
        OnPropertyChanged(nameof(IsInfo));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(IsError));
    }

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));

    public CancellationToken ResetTimer()
    {
        _dismissCts?.Cancel();
        _dismissCts?.Dispose();
        _dismissCts = new CancellationTokenSource();
        return _dismissCts.Token;
    }

    public void CancelTimer()
    {
        _dismissCts?.Cancel();
        _dismissCts?.Dispose();
        _dismissCts = null;
    }
}

public partial class KconfigViewModel : ObservableObject
{
    private const int MaxVisibleToasts = 3;

    private readonly OwbmConnectionSession _conn;
    private readonly Func<bool> _canMutate;
    private readonly Action<string> _notify;
    private readonly Func<Task> _refreshParentStatus;
    private readonly Action<double>? _onFontSizeChanged;
    private readonly Action<double>? _onInspectorWidthChanged;

    private readonly List<KconfigRowItem> _allCurrentItems = [];
    private readonly HashSet<string> _sessionModifiedSymbols = new(StringComparer.Ordinal);
    private CancellationTokenSource? _searchDebounceCts;
    private bool _suppressTreeSelectionNav;
    private int _reloadGeneration;
    private bool _pendingForceReload;
    private string? _pendingPlatformLabel;
    private bool _reloadLoopActive;

    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isBackgroundReloading;
    [ObservableProperty] private string _backgroundReloadStatusText = string.Empty;
    [ObservableProperty] private double _inspectorWidth = 330.0;
    [ObservableProperty] private string _sessionSummary = "尚未加载 Kconfig 菜单树（点击「加载」解析当前源码树）";
    [ObservableProperty] private string _currentMenuId = "root";
    [ObservableProperty] private string _currentMenuTitle = "主配置菜单";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _activeHighlightTerm = string.Empty;
    [ObservableProperty] private bool _isSearchMode;
    [ObservableProperty] private bool _includeHiddenInSearch;
    [ObservableProperty] private double _fontSize = 12.0;

    public ObservableCollection<KconfigToastItem> Toasts { get; } = [];

    // Filter Mode: "all" | "enabled" | "modified"
    [ObservableProperty] private string _filterMode = "all";
    public bool IsFilterAll => FilterMode == "all";
    public bool IsFilterEnabled => FilterMode == "enabled";
    public bool IsFilterModified => FilterMode == "modified";
    public int ModifiedCount => _sessionModifiedSymbols.Count;
    public string ModifiedFilterLabel => ModifiedCount > 0 ? $"已修改 ({ModifiedCount})" : "已修改";

    public double SymbolFontSize => Math.Max(10.0, FontSize - 1.0);
    public string FontSizeText => $"{FontSize:0}px";

    partial void OnFontSizeChanged(double value)
    {
        OnPropertyChanged(nameof(SymbolFontSize));
        OnPropertyChanged(nameof(FontSizeText));
        _onFontSizeChanged?.Invoke(value);
    }

    partial void OnFilterModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterEnabled));
        OnPropertyChanged(nameof(IsFilterModified));
        ApplyItemFilter();
    }

    partial void OnSearchQueryChanged(string value)
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = null;

        if (!IsLoaded) return;

        var trimmed = value.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            if (IsSearchMode)
                _ = NavigateMenuAsync(CurrentMenuId);
            return;
        }
        if (trimmed.Length < 2) return;

        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;
        _ = DebouncedSearchAsync(trimmed, cts.Token);
    }

    private async Task DebouncedSearchAsync(string expectedQuery, CancellationToken ct)
    {
        try
        {
            await Task.Delay(280, ct);
            if (!ct.IsCancellationRequested && string.Equals(SearchQuery.Trim(), expectedQuery, StringComparison.Ordinal))
                await SearchAsync();
        }
        catch (OperationCanceledException) { }
    }

    // TreeView & Center Items
    public ObservableCollection<KconfigTreeNodeViewModel> TreeRoots { get; } = [];
    [ObservableProperty] private KconfigTreeNodeViewModel? _selectedTreeNode;

    public ObservableCollection<KconfigBreadcrumbDto> Breadcrumbs { get; } = [];
    public ObservableCollection<KconfigSubmenuTile> CurrentSubmenus { get; } = [];
    public ObservableCollection<KconfigRowItem> VisibleItems { get; } = [];
    [ObservableProperty] private KconfigRowItem? _selectedItem;
    [ObservableProperty] private string _scalarEditValue = string.Empty;

    public bool ShowFolderSubmenuCards => !IsSearchMode && VisibleItems.Count == 0 && CurrentSubmenus.Count > 0;
    public bool ShowCompactSubmenuStrip => !IsSearchMode && CurrentMenuId != "root" && VisibleItems.Count > 0 && CurrentSubmenus.Count > 0;
    public bool IsEmptyFilteredList => VisibleItems.Count == 0 && CurrentSubmenus.Count == 0;

    // Inspector
    [ObservableProperty] private KconfigSymbolDetailDto? _inspectorDetail;

    public bool HasInspectorDetail => InspectorDetail is not null;
    public string InspectorTitle => KconfigPromptParser.Parse(InspectorDetail?.Item.Prompt).Title;
    public string InspectorDescription => KconfigPromptParser.Parse(InspectorDetail?.Item.Prompt).Description;
    public bool HasInspectorDescription => !string.IsNullOrWhiteSpace(InspectorDescription);
    public string InspectorFullSymbol => InspectorDetail is null ? string.Empty : $"CONFIG_{InspectorDetail.Item.Symbol}";
    public string InspectorStateLabel => InspectorDetail is null ? string.Empty : ToRowItem(InspectorDetail.Item).StateLabel;
    public bool InspectorIsBuiltIn => InspectorDetail is { Item: { Locked: false, Tri: "y" } };
    public bool InspectorIsModule => InspectorDetail is { Item: { Locked: false, Tri: "m" } };
    public bool InspectorIsLocked => InspectorDetail?.Item.Locked == true;
    public bool InspectorIsOff => InspectorDetail is not null && !InspectorIsBuiltIn && !InspectorIsModule && !InspectorIsLocked;

    public bool HasDependsText => !string.IsNullOrWhiteSpace(InspectorDetail?.DependsText);
    public IReadOnlyList<string> DependsTokens => SplitDependsTokens(InspectorDetail?.DependsText);
    public string FormattedHelpText => FormatHelpText(InspectorDetail?.Help);
    public bool HasLockReason => !string.IsNullOrWhiteSpace(InspectorDetail?.Item.LockReason);
    public bool IsSelectedScalar => SelectedItem?.IsScalar == true;
    public bool HasActiveSelectors => InspectorDetail?.ActiveSelectors.Count > 0;
    public bool HasSelects => InspectorDetail?.Selects.Count > 0;
    public bool HasRevSelects => InspectorDetail?.RevSelects.Count > 0;

    public KconfigViewModel(
        OwbmConnectionSession conn,
        Func<bool> canMutate,
        Action<string> notify,
        Func<Task> refreshParentStatus,
        double initialFontSize = 12.0,
        Action<double>? onFontSizeChanged = null,
        double initialInspectorWidth = 330.0,
        Action<double>? onInspectorWidthChanged = null)
    {
        _conn = conn;
        _canMutate = canMutate;
        _notify = notify;
        _refreshParentStatus = refreshParentStatus;
        _fontSize = Math.Round(Math.Clamp(initialFontSize, 10.0, 22.0));
        _onFontSizeChanged = onFontSizeChanged;
        _inspectorWidth = Math.Round(Math.Clamp(initialInspectorWidth, 240.0, 620.0));
        _onInspectorWidthChanged = onInspectorWidthChanged;
    }

    public void CommitInspectorWidth(double width)
    {
        double clamped = Math.Round(Math.Clamp(width, 240.0, 620.0));
        if (Math.Abs(InspectorWidth - clamped) >= 1.0)
        {
            InspectorWidth = clamped;
            _onInspectorWidthChanged?.Invoke(clamped);
        }
    }

    [RelayCommand]
    public void ZoomIn() => FontSize = Math.Clamp(Math.Round(FontSize) + 1.0, 10.0, 22.0);

    [RelayCommand]
    public void ZoomOut() => FontSize = Math.Clamp(Math.Round(FontSize) - 1.0, 10.0, 22.0);

    [RelayCommand]
    public void ZoomReset() => FontSize = 12.0;

    [RelayCommand]
    public void SetFilterMode(string mode) => FilterMode = mode;

    [RelayCommand]
    public void CollapseAllTree()
    {
        static void CollapseRecursive(IEnumerable<KconfigTreeNodeViewModel> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.IsExpanded) n.IsExpanded = false;
                if (n.Children.Count > 0) CollapseRecursive(n.Children);
            }
        }
        CollapseRecursive(TreeRoots);
    }

    public void NotifySymbolCopied(string fullSymbol)
    {
        ShowToast("已复制配置符号", fullSymbol, kind: "info", durationMs: 1800, dedupeKey: "copy");
    }

    public void ShowToast(
        string title,
        string message,
        string kind = "success",
        int durationMs = 2800,
        string? dedupeKey = null)
    {
        KconfigToastItem? item = null;
        if (!string.IsNullOrEmpty(dedupeKey))
        {
            item = Toasts.FirstOrDefault(t => string.Equals(t.DedupeKey, dedupeKey, StringComparison.Ordinal));
        }

        if (item is not null)
        {
            item.Title = title;
            item.Message = message;
            item.Kind = kind;
            int idx = Toasts.IndexOf(item);
            if (idx >= 0 && idx < Toasts.Count - 1)
                Toasts.Move(idx, Toasts.Count - 1);
        }
        else
        {
            while (Toasts.Count >= MaxVisibleToasts)
            {
                var oldest = Toasts[0];
                oldest.CancelTimer();
                Toasts.RemoveAt(0);
            }
            item = new KconfigToastItem(title, message, kind, dedupeKey);
            Toasts.Add(item);
        }

        var ct = item.ResetTimer();
        _ = AutoDismissToastAsync(item, durationMs, ct);
    }

    [RelayCommand]
    public void DismissToast(KconfigToastItem? item)
    {
        if (item is null) return;
        item.CancelTimer();
        item.IsHovered = false;
        Toasts.Remove(item);
    }

    private async Task AutoDismissToastAsync(KconfigToastItem item, int durationMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(durationMs, ct);
            while (item.IsHovered && !ct.IsCancellationRequested)
            {
                await Task.Delay(250, ct);
                if (!item.IsHovered && !ct.IsCancellationRequested)
                    await Task.Delay(900, ct);
            }
            if (!ct.IsCancellationRequested)
            {
                item.CancelTimer();
                Toasts.Remove(item);
            }
        }
        catch (OperationCanceledException) { }
    }

    partial void OnSelectedTreeNodeChanged(KconfigTreeNodeViewModel? value)
    {
        if (_suppressTreeSelectionNav || value is null || value.IsPlaceholder)
            return;
        _ = NavigateMenuAsync(value.MenuId);
    }

    partial void OnInspectorDetailChanged(KconfigSymbolDetailDto? value)
    {
        OnPropertyChanged(nameof(HasInspectorDetail));
        OnPropertyChanged(nameof(InspectorTitle));
        OnPropertyChanged(nameof(InspectorDescription));
        OnPropertyChanged(nameof(HasInspectorDescription));
        OnPropertyChanged(nameof(InspectorFullSymbol));
        OnPropertyChanged(nameof(InspectorStateLabel));
        OnPropertyChanged(nameof(InspectorIsBuiltIn));
        OnPropertyChanged(nameof(InspectorIsModule));
        OnPropertyChanged(nameof(InspectorIsLocked));
        OnPropertyChanged(nameof(InspectorIsOff));
        OnPropertyChanged(nameof(HasDependsText));
        OnPropertyChanged(nameof(DependsTokens));
        OnPropertyChanged(nameof(FormattedHelpText));
        OnPropertyChanged(nameof(HasLockReason));
        OnPropertyChanged(nameof(HasActiveSelectors));
        OnPropertyChanged(nameof(HasSelects));
        OnPropertyChanged(nameof(HasRevSelects));
    }

    partial void OnSelectedItemChanged(KconfigRowItem? value)
    {
        OnPropertyChanged(nameof(IsSelectedScalar));
        ScalarEditValue = value is null ? string.Empty : value.Value.Trim('"');
        if (value is not null)
        {
            _ = LoadSymbolInspectorAsync(value.Symbol);
        }
    }

    [RelayCommand]
    public Task OpenSessionAsync(bool forceReload = false)
        => RequestReloadInternalAsync(platformLabel: null, forceReload: forceReload, notifyOnError: true);

    [RelayCommand]
    public Task ReloadSessionForceAsync()
        => RequestReloadInternalAsync(platformLabel: null, forceReload: true, notifyOnError: true);

    /// <summary>
    /// Coalesced background Kconfig re-parse triggered when hardware platform, source target,
    /// config archive, feeds, or defconfig changes. Safe against rapid repeated switches.
    /// </summary>
    public Task RequestAutoReloadAsync(string? platformLabel = null, bool forceReload = true)
        => RequestReloadInternalAsync(platformLabel, forceReload, notifyOnError: false);

    private async Task RequestReloadInternalAsync(string? platformLabel, bool forceReload, bool notifyOnError)
    {
        if (_conn.Api is null) return;

        _reloadGeneration++;
        _pendingForceReload |= forceReload;
        if (!string.IsNullOrWhiteSpace(platformLabel))
            _pendingPlatformLabel = platformLabel;

        string targetLabel = string.IsNullOrWhiteSpace(_pendingPlatformLabel) ? "当前平台" : _pendingPlatformLabel;
        BackgroundReloadStatusText = $"正在为 {targetLabel} 解析 Kconfig…";
        IsBackgroundReloading = true;

        if (_reloadLoopActive)
            return;

        _reloadLoopActive = true;
        try
        {
            while (true)
            {
                var api = _conn.Api;
                if (api is null) break;

                int myGen = _reloadGeneration;
                bool doForce = _pendingForceReload;
                string label = string.IsNullOrWhiteSpace(_pendingPlatformLabel) ? "当前平台" : _pendingPlatformLabel;
                _pendingForceReload = false;

                IsBusy = true;
                IsBackgroundReloading = true;
                BackgroundReloadStatusText = $"正在为 {label} 解析 Kconfig…";
                SessionSummary = $"正在为 {label} 解析 OpenWrt Kconfig 依赖图…";

                try
                {
                    var info = await api.OpenKconfigSessionAsync(doForce);

                    // If another platform switch arrived mid-flight, discard stale result and loop immediately
                    if (myGen != _reloadGeneration)
                        continue;

                    _sessionModifiedSymbols.Clear();
                    OnPropertyChanged(nameof(ModifiedCount));
                    OnPropertyChanged(nameof(ModifiedFilterLabel));
                    InspectorDetail = null;
                    SelectedItem = null;

                    IsLoaded = true;
                    IsDirty = info.Dirty;
                    SessionSummary = $"{info.OwbmTarget} / {info.OwrtTarget} · {info.VisibleItems} 可见项 ({info.TotalItems} 符号, {info.TotalMenus} 菜单)";

                    _suppressTreeSelectionNav = true;
                    TreeRoots.Clear();
                    foreach (var m in info.RootMenus)
                        TreeRoots.Add(new KconfigTreeNodeViewModel(m, EnsureTreeNodeChildrenLoadedAsync));
                    _suppressTreeSelectionNav = false;

                    await NavigateMenuAsync("root");
                }
                catch (Exception ex)
                {
                    if (myGen != _reloadGeneration)
                        continue;

                    IsLoaded = false;
                    SessionSummary = $"加载 Kconfig 失败：{ex.Message}";
                    if (notifyOnError)
                        ShowToast("打开 Kconfig 会话失败", ex.Message, kind: "error", durationMs: 4200, dedupeKey: "session");
                }

                if (myGen == _reloadGeneration)
                    break;
            }
        }
        finally
        {
            _reloadLoopActive = false;
            _pendingPlatformLabel = null;
            IsBusy = false;
            IsBackgroundReloading = false;
            BackgroundReloadStatusText = string.Empty;
        }
    }

    private async Task EnsureTreeNodeChildrenLoadedAsync(KconfigTreeNodeViewModel node)
    {
        var api = _conn.Api;
        if (api is null || node.ChildrenLoaded || node.IsPlaceholder) return;

        try
        {
            var content = await api.GetKconfigMenuAsync(node.MenuId);
            node.Children.Clear();
            foreach (var sm in content.Submenus)
            {
                node.Children.Add(new KconfigTreeNodeViewModel(sm, EnsureTreeNodeChildrenLoadedAsync));
            }
            node.ChildrenLoaded = true;
        }
        catch
        {
            node.Children.Clear();
            node.ChildrenLoaded = true;
        }
    }

    [RelayCommand]
    public async Task NavigateMenuAsync(string? menuId)
    {
        var api = _conn.Api;
        if (api is null || string.IsNullOrWhiteSpace(menuId)) return;

        try
        {
            IsSearchMode = false;
            ActiveHighlightTerm = string.Empty;
            var content = await api.GetKconfigMenuAsync(menuId);
            CurrentMenuId = content.MenuId;
            CurrentMenuTitle = KconfigPromptParser.CleanTitle(content.Title);

            Breadcrumbs.Clear();
            foreach (var b in content.Breadcrumbs)
                Breadcrumbs.Add(new KconfigBreadcrumbDto(b.MenuId, KconfigPromptParser.CleanTitle(b.Title)));

            CurrentSubmenus.Clear();
            foreach (var sm in content.Submenus)
            {
                CurrentSubmenus.Add(new KconfigSubmenuTile(
                    sm.MenuId,
                    KconfigPromptParser.CleanTitle(sm.Title),
                    sm.EnabledItemCount,
                    sm.VisibleItemCount));
            }

            // Populate matching tree node children if already present in TreeView
            var treeNode = FindTreeNode(TreeRoots, content.MenuId);
            if (treeNode is not null)
            {
                if (!treeNode.ChildrenLoaded && content.Submenus.Count > 0)
                {
                    treeNode.Children.Clear();
                    foreach (var sm in content.Submenus)
                        treeNode.Children.Add(new KconfigTreeNodeViewModel(sm, EnsureTreeNodeChildrenLoadedAsync));
                    treeNode.ChildrenLoaded = true;
                }
                if (content.Submenus.Count > 0 && !treeNode.IsExpanded)
                    treeNode.IsExpanded = true;

                _suppressTreeSelectionNav = true;
                SelectedTreeNode = treeNode;
                _suppressTreeSelectionNav = false;
            }

            _allCurrentItems.Clear();
            foreach (var it in content.Items)
                _allCurrentItems.Add(ToRowItem(it));

            ApplyItemFilter();
        }
        catch (Exception ex)
        {
            ShowToast("加载菜单失败", ex.Message, kind: "error", durationMs: 3800, dedupeKey: "nav");
        }
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        _searchDebounceCts?.Cancel();
        var api = _conn.Api;
        if (api is null) return;
        if (string.IsNullOrWhiteSpace(SearchQuery))
        {
            await ClearSearchAsync();
            return;
        }
        if (!IsLoaded)
            await OpenSessionAsync(false);

        try
        {
            var res = await api.SearchKconfigAsync(SearchQuery.Trim(), limit: 150, includeHidden: IncludeHiddenInSearch);
            IsSearchMode = true;
            ActiveHighlightTerm = res.Query;
            CurrentMenuTitle = $"搜索「{res.Query}」· 命中 {res.TotalMatches} 项";
            CurrentSubmenus.Clear();

            _allCurrentItems.Clear();
            foreach (var it in res.Items)
                _allCurrentItems.Add(ToRowItem(it));

            ApplyItemFilter();
        }
        catch (Exception ex)
        {
            ShowToast("搜索配置项失败", ex.Message, kind: "error", durationMs: 3800, dedupeKey: "search");
        }
    }

    [RelayCommand]
    public async Task ClearSearchAsync()
    {
        SearchQuery = string.Empty;
        ActiveHighlightTerm = string.Empty;
        if (IsSearchMode && IsLoaded)
            await NavigateMenuAsync(CurrentMenuId);
    }

    private void ApplyItemFilter()
    {
        var keepSymbol = SelectedItem?.Symbol;
        VisibleItems.Clear();

        foreach (var item in _allCurrentItems)
        {
            bool include = FilterMode switch
            {
                "enabled" => item.IsEnabledState,
                "modified" => item.IsSessionModified,
                _ => true
            };
            if (include)
                VisibleItems.Add(item);
        }

        SelectedItem = VisibleItems.FirstOrDefault(x => x.Symbol == keepSymbol) ?? VisibleItems.FirstOrDefault();
        OnPropertyChanged(nameof(ShowFolderSubmenuCards));
        OnPropertyChanged(nameof(ShowCompactSubmenuStrip));
        OnPropertyChanged(nameof(IsEmptyFilteredList));
    }

    [RelayCommand]
    public async Task ToggleItemAsync(KconfigRowItem? row)
    {
        var api = _conn.Api;
        var target = row ?? SelectedItem;
        if (api is null || target is null) return;
        if (!_canMutate())
        {
            ShowToast("工作区已锁定", "当前有构建/写任务正在运行，Kconfig 处于只读保护状态。", kind: "warning", durationMs: 3600, dedupeKey: "lock");
            return;
        }
        if (target.IsScalar)
        {
            SelectedItem = target;
            return;
        }
        if (target.IsLocked)
        {
            SelectedItem = target;
            var reason = string.IsNullOrWhiteSpace(target.LockReason)
                ? "当前配置项受依赖约束锁定，可在右侧 Inspector 查看反向依赖源。"
                : target.LockReason;
            ShowToast($"依赖锁定 · CONFIG_{target.Symbol}", reason, kind: "warning", durationMs: 3600, dedupeKey: $"sym:{target.Symbol}");
            return;
        }

        try
        {
            var res = await api.ToggleKconfigSymbolAsync(target.Symbol);
            await ApplyChangeFeedbackAsync(res);
        }
        catch (Exception ex)
        {
            bool isConstraint = ex.Message.Contains("单选组", StringComparison.Ordinal)
                                || ex.Message.Contains("无法取消", StringComparison.Ordinal)
                                || ex.Message.Contains("不可切换", StringComparison.Ordinal)
                                || ex.Message.Contains("受依赖", StringComparison.Ordinal);
            ShowToast(
                isConstraint ? $"无法切换 · CONFIG_{target.Symbol}" : $"切换 CONFIG_{target.Symbol} 失败",
                ex.Message,
                kind: isConstraint ? "warning" : "error",
                durationMs: 3800,
                dedupeKey: $"sym:{target.Symbol}");
        }
    }

    [RelayCommand]
    public async Task ApplyScalarValueAsync()
    {
        var api = _conn.Api;
        if (api is null || SelectedItem is null) return;
        if (!_canMutate())
        {
            ShowToast("工作区已锁定", "当前工作区被锁定，无法修改配置。", kind: "warning", durationMs: 3600, dedupeKey: "lock");
            return;
        }
        try
        {
            var res = await api.SetKconfigValueAsync(SelectedItem.Symbol, ScalarEditValue);
            await ApplyChangeFeedbackAsync(res);
        }
        catch (Exception ex)
        {
            ShowToast($"设置 CONFIG_{SelectedItem.Symbol} 失败", ex.Message, kind: "error", durationMs: 4200, dedupeKey: $"sym:{SelectedItem.Symbol}");
        }
    }

    [RelayCommand]
    public async Task JumpToSymbolRefAsync(KconfigSymbolRefDto? symRef)
    {
        if (symRef is null) return;
        await NavigateMenuAsync(symRef.MenuId);
        var match = VisibleItems.FirstOrDefault(x => x.Symbol == symRef.Symbol);
        if (match is not null)
        {
            SelectedItem = match;
        }
        else
        {
            await LoadSymbolInspectorAsync(symRef.Symbol);
        }
    }

    [RelayCommand]
    public async Task SyncOlddefconfigAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        IsBusy = true;
        try
        {
            var res = await api.SyncKconfigOlddefconfigAsync();
            IsDirty = res.Dirty;
            ShowToast("已完成 olddefconfig 同步", res.Message, kind: "success", durationMs: 3200, dedupeKey: "sync");
            await OpenSessionAsync(false);
        }
        catch (Exception ex)
        {
            ShowToast("执行 olddefconfig 同步失败", ex.Message, kind: "error", durationMs: 4200, dedupeKey: "sync");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SaveArchiveAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        try
        {
            var res = await api.SaveKconfigArchiveAsync();
            IsDirty = false;
            _sessionModifiedSymbols.Clear();
            OnPropertyChanged(nameof(ModifiedCount));
            OnPropertyChanged(nameof(ModifiedFilterLabel));
            ShowToast("已保存平台配置存档", res.Message, kind: "success", durationMs: 3000, dedupeKey: "save");
            await _refreshParentStatus();
        }
        catch (Exception ex)
        {
            ShowToast("保存配置存档失败", ex.Message, kind: "error", durationMs: 4200, dedupeKey: "save");
        }
    }

    [RelayCommand]
    public async Task DiscardChangesAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        try
        {
            var res = await api.DiscardKconfigChangesAsync();
            IsDirty = false;
            _sessionModifiedSymbols.Clear();
            OnPropertyChanged(nameof(ModifiedCount));
            OnPropertyChanged(nameof(ModifiedFilterLabel));
            ShowToast("已放弃未存档修改", res.Message, kind: "info", durationMs: 2800, dedupeKey: "discard");
            await OpenSessionAsync(false);
            await _refreshParentStatus();
        }
        catch (Exception ex)
        {
            ShowToast("放弃修改失败", ex.Message, kind: "error", durationMs: 4200, dedupeKey: "discard");
        }
    }

    private async Task ApplyChangeFeedbackAsync(KconfigChangeResponse res)
    {
        IsDirty = res.Dirty;
        _sessionModifiedSymbols.Add(res.Symbol);
        foreach (var sym in res.AutoEnabled) _sessionModifiedSymbols.Add(sym);
        foreach (var sym in res.AutoDisabled) _sessionModifiedSymbols.Add(sym);
        OnPropertyChanged(nameof(ModifiedCount));
        OnPropertyChanged(nameof(ModifiedFilterLabel));

        var (stateVerb, toastKind) = res.NewValue switch
        {
            "y" => ("已内置启用 (*)", "success"),
            "m" => ("已设为模块 (M)", "info"),
            "n" => ("已取消勾选 (n)", "info"),
            _ => ($"已设为 {res.NewValue}", "success")
        };

        var detailParts = new List<string>();
        if (res.AutoEnabled.Count > 0)
            detailParts.Add($"联动启用 {res.AutoEnabled.Count} 项 ({string.Join(", ", res.AutoEnabled.Take(3))}{(res.AutoEnabled.Count > 3 ? "…" : "")})");
        if (res.AutoDisabled.Count > 0)
            detailParts.Add($"联动取消 {res.AutoDisabled.Count} 项 ({string.Join(", ", res.AutoDisabled.Take(3))}{(res.AutoDisabled.Count > 3 ? "…" : "")})");
        detailParts.Add("已写入源码 .config");

        int duration = (res.AutoEnabled.Count + res.AutoDisabled.Count) > 0 ? 3600 : 2500;
        ShowToast(
            $"{stateVerb} · CONFIG_{res.Symbol}",
            string.Join(" · ", detailParts),
            toastKind,
            duration,
            dedupeKey: $"sym:{res.Symbol}");

        var keepSymbol = res.Symbol;
        if (IsSearchMode)
            await SearchAsync();
        else
            await NavigateMenuAsync(CurrentMenuId);

        var matched = VisibleItems.FirstOrDefault(x => x.Symbol == keepSymbol);
        if (matched is not null)
        {
            SelectedItem = matched;
        }
        else
        {
            _ = LoadSymbolInspectorAsync(keepSymbol);
        }

        // Refresh workbench parent status asynchronously so rapid consecutive module toggles are never blocked.
        _ = RefreshParentStatusSafeAsync();
    }

    private async Task RefreshParentStatusSafeAsync()
    {
        try
        {
            await _refreshParentStatus();
        }
        catch { }
    }

    private async Task LoadSymbolInspectorAsync(string symbol)
    {
        var api = _conn.Api;
        if (api is null || string.IsNullOrWhiteSpace(symbol)) return;
        try
        {
            InspectorDetail = await api.GetKconfigSymbolAsync(symbol);
        }
        catch { }
    }

    private KconfigRowItem ToRowItem(KconfigItemDto dto)
    {
        bool scalar = dto.Kind is "string" or "int" or "hex";
        var (title, desc) = KconfigPromptParser.Parse(dto.Prompt);
        if (string.IsNullOrEmpty(title))
            title = dto.Symbol;
        bool modified = _sessionModifiedSymbols.Contains(dto.Symbol);
        return new KconfigRowItem(dto, title, desc, scalar, modified);
    }

    private static KconfigTreeNodeViewModel? FindTreeNode(IEnumerable<KconfigTreeNodeViewModel> nodes, string menuId)
    {
        foreach (var n in nodes)
        {
            if (n.IsPlaceholder) continue;
            if (n.MenuId == menuId) return n;
            var hit = FindTreeNode(n.Children, menuId);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static IReadOnlyList<string> SplitDependsTokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int depth = 0;
        int start = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;
            else if (depth == 0 && c == '&' && i + 1 < raw.Length && raw[i + 1] == '&')
            {
                var part = raw[start..i].Trim();
                if (!string.IsNullOrEmpty(part) && seen.Add(part))
                    tokens.Add(part);
                start = i + 2;
                i++;
            }
        }
        var last = raw[start..].Trim();
        if (!string.IsNullOrEmpty(last) && seen.Add(last))
            tokens.Add(last);
        return tokens;
    }

    private static string FormatHelpText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "无附加帮助说明。";
        var normalized = raw.Replace("\r\n", "\n").Trim();
        var paragraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < paragraphs.Length; i++)
        {
            var lines = paragraphs[i]
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim());
            paragraphs[i] = string.Join(" ", lines);
        }
        return string.Join("\n\n", paragraphs);
    }
}
