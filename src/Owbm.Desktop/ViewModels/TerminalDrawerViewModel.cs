using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Owbm.Core.Client;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public sealed partial class TerminalTabItem : ObservableObject
{
    public string PtyId => Session.PtyId;
    public PtyWebSocketSession Session { get; }

    [ObservableProperty] private string _title;
    [ObservableProperty] private string _cwd;
    [ObservableProperty] private bool _isExited;
    [ObservableProperty] private bool _isSelected;

    public TerminalTabItem(string title, PtyWebSocketSession session)
    {
        _title = title;
        _cwd = session.WorkingDirectory;
        Session = session;
    }
}

public partial class TerminalDrawerViewModel : ObservableObject
{
    private readonly OwbmConnectionSession _conn;
    private readonly Action<string> _notify;
    private readonly Action<double>? _onFontSizeChanged;
    private int _tabSeq;

    public ObservableCollection<TerminalTabItem> Tabs { get; } = [];
    [ObservableProperty] private TerminalTabItem? _selectedTab;
    [ObservableProperty] private bool _isTerminalMode;
    [ObservableProperty] private double _terminalFontSize = 13.0;

    public bool IsTaskLogMode => !IsTerminalMode;
    public bool HasTabs => Tabs.Count > 0;
    public string TerminalFontSizeText => $"{TerminalFontSize:0}px";

    partial void OnIsTerminalModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTaskLogMode));
        SyncSelectedFlags();
    }

    partial void OnSelectedTabChanged(TerminalTabItem? value)
    {
        SyncSelectedFlags();
    }

    partial void OnTerminalFontSizeChanged(double value)
    {
        OnPropertyChanged(nameof(TerminalFontSizeText));
        _onFontSizeChanged?.Invoke(value);
    }

    private void SyncSelectedFlags()
    {
        foreach (var t in Tabs)
            t.IsSelected = IsTerminalMode && ReferenceEquals(t, SelectedTab);
    }

    public TerminalDrawerViewModel(
        OwbmConnectionSession conn,
        Action<string> notify,
        double initialFontSize = 13.0,
        Action<double>? onFontSizeChanged = null)
    {
        _conn = conn;
        _notify = notify;
        _terminalFontSize = Math.Clamp(initialFontSize, 10.0, 24.0);
        _onFontSizeChanged = onFontSizeChanged;
    }

    [RelayCommand]
    public void ZoomIn() => TerminalFontSize = Math.Clamp(TerminalFontSize + 1.0, 10.0, 24.0);

    [RelayCommand]
    public void ZoomOut() => TerminalFontSize = Math.Clamp(TerminalFontSize - 1.0, 10.0, 24.0);

    [RelayCommand]
    public void ZoomReset() => TerminalFontSize = 13.0;

    [RelayCommand]
    public void SelectTab(TerminalTabItem? tab)
    {
        if (tab is null) return;
        SelectedTab = tab;
        IsTerminalMode = true;
    }

    [RelayCommand]
    public void SwitchToTaskLog() => IsTerminalMode = false;

    [RelayCommand]
    public void SwitchToTerminal() => IsTerminalMode = true;

    [RelayCommand]
    public Task OpenWorkspaceTerminalAsync() => OpenTerminalAsync("workspace");

    [RelayCommand]
    public Task OpenSourceTerminalAsync() => OpenTerminalAsync("source");

    public async Task OpenTerminalAsync(string cwdMode)
    {
        var api = _conn.Api;
        var profile = _conn.CurrentProfile;
        var token = _conn.CurrentToken;
        if (api is null || profile is null || string.IsNullOrWhiteSpace(token))
        {
            _notify("尚未连接到 owbmd 服务端，无法打开终端。");
            return;
        }

        try
        {
            var created = await api.CreatePtyAsync(new CreatePtyRequest(cwdMode, 110, 26));
            var pty = new PtyWebSocketSession(created.PtyId, created.Cwd, 110, 26);
            await pty.ConnectAsync(profile.Host, profile.Port, token);

            var num = ++_tabSeq;
            var shortDir = created.Cwd.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "shell";
            var tab = new TerminalTabItem($"{num} · {shortDir}", pty);
            pty.Exited += _ => Dispatcher.UIThread.Post(() =>
            {
                tab.IsExited = true;
            });

            Tabs.Add(tab);
            SelectedTab = tab;
            IsTerminalMode = true;
            SyncSelectedFlags();
            OnPropertyChanged(nameof(HasTabs));
        }
        catch (Exception ex)
        {
            _notify($"打开 PTY 终端失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CloseTabAsync(TerminalTabItem? tab)
    {
        if (tab is null) return;
        Tabs.Remove(tab);
        if (SelectedTab == tab)
            SelectedTab = Tabs.LastOrDefault();
        OnPropertyChanged(nameof(HasTabs));
        if (Tabs.Count == 0)
            IsTerminalMode = false;

        try { await tab.Session.DisposeAsync(); } catch { }
        try
        {
            if (_conn.Api is not null)
                await _conn.Api.DeletePtyAsync(tab.PtyId);
        }
        catch { }
    }

    public async Task CloseAllAsync()
    {
        var copy = Tabs.ToList();
        Tabs.Clear();
        SelectedTab = null;
        IsTerminalMode = false;
        OnPropertyChanged(nameof(HasTabs));
        foreach (var tab in copy)
        {
            try { await tab.Session.DisposeAsync(); } catch { }
        }
    }
}
