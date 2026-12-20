using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Owbm.Core.Settings;
using Owbm.Desktop.ViewModels;
using Owbm.Desktop.Views;

namespace Owbm.Desktop;

public partial class App : Application
{
    private MainWindow? _mainWindow;
    private MainWindowViewModel? _vm;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _vm = new MainWindowViewModel();
            ApplyTheme(_vm.Settings.Theme);
            _vm.ThemeChanged += ApplyTheme;
            _vm.TrayStatusChanged += UpdateTrayTooltip;

            _mainWindow = new MainWindow
            {
                DataContext = _vm
            };
            desktop.MainWindow = _mainWindow;
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;

            _ = _vm.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void ApplyTheme(ThemePreference pref)
    {
        RequestedThemeVariant = pref switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    private void UpdateTrayTooltip(string statusText)
    {
        var icons = Avalonia.Controls.TrayIcon.GetIcons(this);
        if (icons is { Count: > 0 })
        {
            icons[0].ToolTipText = $"owbm 工作台 · {statusText}";
        }
    }

    private void OnTrayIconClicked(object? sender, EventArgs e) => RestoreMainWindow();
    private void OnShowWindowClicked(object? sender, EventArgs e) => RestoreMainWindow();

    private void RestoreMainWindow()
    {
        if (_mainWindow is null) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == Avalonia.Controls.WindowState.Minimized)
            _mainWindow.WindowState = Avalonia.Controls.WindowState.Normal;
        _mainWindow.Activate();
    }

    private async void OnExitAppClicked(object? sender, EventArgs e)
    {
        if (_mainWindow is not null)
        {
            await _mainWindow.ForceExitAsync();
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
