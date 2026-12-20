using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Owbm.Core.Logs;
using Owbm.Core.Settings;
using Owbm.Desktop.ViewModels;

namespace Owbm.Desktop.Views;

public partial class MainWindow : Window
{
    private bool _allowClose;
    private bool _handlingClose;
    private bool _isDraggingSideBarSash;
    private double _sashDragStartWindowX;
    private double _sashDragStartWidth;
    private Transitions? _savedSideBarTransitions;

    public MainWindow()
    {
        InitializeComponent();
        Focusable = true;
        Closing += OnWindowClosing;
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnMainWindowKeyDown, RoutingStrategies.Tunnel);
        PropertyChanged += OnWindowPropertyChanged;
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty || e.Property == OffScreenMarginProperty)
        {
            UpdateMaximizedChrome();
        }
    }

    private void UpdateMaximizedChrome()
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootFrame.Padding = maximized ? OffScreenMargin : new Thickness(0);
        MaximizeIcon.IsVisible = !maximized;
        RestoreIcon.IsVisible = maximized;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (Vm is null) return;
        Vm.RequestConfirmAsync = ShowConfirmModalAsync;
        Vm.RequestPickFolderAsync = PickFolderAsync;
        Vm.ConfigTransfer.RequestPickFolderAsync = PickFolderAsync;
        Vm.ConfigTransfer.RequestPickOpenFileAsync = PickOpenFileAsync;
        Vm.ConfigTransfer.RequestPickSaveFileAsync = PickSaveFileAsync;
        Vm.RouterDeploy.RequestFlashConfirmationAsync = ShowConfirmModalAsync;

        // Restore persisted window geometry
        if (Vm.Settings.WindowWidth >= 1040 && Vm.Settings.WindowHeight >= 680)
        {
            Width = Vm.Settings.WindowWidth;
            Height = Vm.Settings.WindowHeight;
        }
        if (Vm.Settings.IsWindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
        UpdateMaximizedChrome();

        Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.SelectedNavTag)
                or nameof(MainWindowViewModel.ExtensionsTabIndex)
                or nameof(MainWindowViewModel.LogsTabIndex))
            {
                PlayEnterAnimation(WorkspaceContentHost, offsetY: 5.0, durationMs: 150);
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.SelectedStageIndex))
            {
                PlayEnterAnimation(StageDetailCard, offsetY: 4.0, durationMs: 130);
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.SelectedArchivedLogIndex))
            {
                if (Vm.SelectedArchivedLogIndex >= 0 && Vm.SelectedArchivedLogIndex < Vm.SelectedArchivedLogLines.Count)
                    ArchivedLogListBox.ScrollIntoView(Vm.SelectedArchivedLogIndex);
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.IsCommandPaletteOpen))
            {
                if (Vm.IsCommandPaletteOpen)
                {
                    PlayModalPopIn(CommandPaletteOverlay, CommandPaletteCard, durationMs: 145);
                    Dispatcher.UIThread.Post(() =>
                    {
                        CommandPaletteInput.Focus();
                        CommandPaletteInput.SelectAll();
                    }, DispatcherPriority.Input);
                }
                else
                {
                    Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Input);
                }
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.IsEnvironmentModalOpen))
            {
                if (Vm.IsEnvironmentModalOpen)
                {
                    PlayModalPopIn(EnvModalOverlay, EnvModalCard, durationMs: 155);
                    Dispatcher.UIThread.Post(() =>
                    {
                        EnvPlatformFilterBox.Focus();
                    }, DispatcherPriority.Input);
                }
                else
                {
                    Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Input);
                }
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.IsConfigTransferModalOpen))
            {
                if (Vm.IsConfigTransferModalOpen)
                {
                    PlayModalPopIn(ConfigTransferOverlay, ConfigTransferCard, durationMs: 155);
                }
                else
                {
                    Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Input);
                }
            }
        };

        Vm.LiveLogLines.CollectionChanged += (_, _) =>
        {
            if (Vm.AutoScrollLiveLog && Vm.LiveLogLines.Count > 0 && Vm.IsTerminalPage && Vm.Terminal.IsTaskLogMode)
            {
                LiveLogListBox.ScrollIntoView(Vm.LiveLogLines[^1]);
            }
        };
    }

    private static void PlayEnterAnimation(Visual target, double offsetY, int durationMs)
    {
        var anim = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(OpacityProperty, 0.0),
                        new Setter(TranslateTransform.YProperty, offsetY)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(OpacityProperty, 1.0),
                        new Setter(TranslateTransform.YProperty, 0.0)
                    }
                }
            }
        };
        target.RenderTransform = new TranslateTransform(0, offsetY);
        _ = anim.RunAsync(target);
    }

    private static void PlayModalPopIn(Visual backdrop, Visual card, int durationMs)
    {
        var bgAnim = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0.0), Setters = { new Setter(OpacityProperty, 0.0) } },
                new KeyFrame { Cue = new Cue(1.0), Setters = { new Setter(OpacityProperty, 1.0) } }
            }
        };
        _ = bgAnim.RunAsync(backdrop);

        var cardAnim = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(OpacityProperty, 0.0),
                        new Setter(ScaleTransform.ScaleXProperty, 0.97),
                        new Setter(ScaleTransform.ScaleYProperty, 0.97)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(OpacityProperty, 1.0),
                        new Setter(ScaleTransform.ScaleXProperty, 1.0),
                        new Setter(ScaleTransform.ScaleYProperty, 1.0)
                    }
                }
            }
        };
        card.RenderTransform = new ScaleTransform(0.97, 0.97);
        _ = cardAnim.RunAsync(card);
    }

    private async Task<string?> PickFolderAsync(string title, string? initialPath)
    {
        IStorageFolder? startLocation = null;
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
        {
            try
            {
                startLocation = await StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(initialPath)));
            }
            catch { }
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = startLocation
        });

        var picked = folders.FirstOrDefault();
        return picked?.TryGetLocalPath();
    }

    private async Task<string?> PickOpenFileAsync(string title, string filterName, IReadOnlyList<string> patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName) { Patterns = patterns },
                FilePickerFileTypes.All
            ]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickSaveFileAsync(
        string title,
        string suggestedFileName,
        string filterName,
        IReadOnlyList<string> patterns)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices =
            [
                new FilePickerFileType(filterName) { Patterns = patterns },
                FilePickerFileTypes.All
            ]
        });
        return file?.TryGetLocalPath();
    }

    private async Task<bool> ShowConfirmModalAsync(string title, string message)
    {
        var dlg = new FAContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = "确认执行",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Close
        };
        var res = await dlg.ShowAsync(this);
        return res == FAContentDialogResult.Primary;
    }

    // Custom Integrated Titlebar Drag & Caption Controls
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // Ignore clicks originating inside interactive buttons/inputs
        if (e.Source is Control src && HasInteractiveAncestor(src))
            return;

        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    private static bool HasInteractiveAncestor(Control control)
    {
        Visual? current = control;
        while (current is not null)
        {
            if (current is Button or ComboBox or TextBox)
                return true;
            current = current.GetVisualParent();
        }
        return false;
    }

    private void OnMinimizeClicked(object? sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClicked(object? sender, RoutedEventArgs e)
        => ToggleMaximizeRestore();

    private void ToggleMaximizeRestore()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClicked(object? sender, RoutedEventArgs e)
        => Close();

    // Global IDE Keyboard Shortcuts
    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // When Command Palette is open, intercept navigation keys first
        if (Vm.IsCommandPaletteOpen)
        {
            if (e.Key == Key.Down)
            {
                Vm.MoveCommandPaletteSelection(1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up)
            {
                Vm.MoveCommandPaletteSelection(-1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                Vm.ExecuteCommandPaletteItemCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                Vm.CloseCommandPaletteCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // Escape dismisses open overlays first
        if (e.Key == Key.Escape)
        {
            if (Vm.IsConfigTransferModalOpen)
            {
                Vm.CloseConfigTransferModalCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (Vm.IsEnvironmentModalOpen)
            {
                Vm.CloseEnvironmentModalCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // Let focused PTY terminal keep plain Ctrl+A..Z except Ctrl+Shift+P and Ctrl+=/-/0
        if (TerminalControl.IsFocused && ctrl && !shift && e.Key is >= Key.A and <= Key.Z)
            return;

        // Ctrl+K or Ctrl+Shift+P -> Global Command Palette
        if ((ctrl && !shift && e.Key == Key.K) || (ctrl && shift && e.Key == Key.P))
        {
            if (Vm.IsCommandPaletteOpen)
                Vm.CloseCommandPaletteCommand.Execute(null);
            else
                Vm.OpenCommandPaletteCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+E -> Environment (Sources & Platforms) Modal
        if (ctrl && !shift && e.Key == Key.E)
        {
            if (Vm.IsEnvironmentModalOpen)
                Vm.CloseEnvironmentModalCommand.Execute(null);
            else
                Vm.OpenEnvironmentModalCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+B -> Toggle Sidebar
        if (ctrl && !shift && e.Key == Key.B)
        {
            Vm.ToggleSidebarCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+` -> Jump to Terminal & Live Output workspace
        if (ctrl && !shift && e.Key == Key.OemTilde)
        {
            Vm.OpenTerminalPageForLiveOutputCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+T -> Open new Workspace PTY Terminal tab
        if (ctrl && shift && e.Key == Key.T && Vm.IsConnected)
        {
            _ = Vm.OpenWorkspaceTerminalInPageCommand.ExecuteAsync(null);
            e.Handled = true;
            return;
        }

        // Ctrl+1..6 & Ctrl+, -> Workspace switching
        if (ctrl && !shift)
        {
            string? nav = e.Key switch
            {
                Key.D1 => "workbench",
                Key.D2 => "kconfig",
                Key.D3 => "extensions",
                Key.D4 => "logs",
                Key.D5 => "terminal",
                Key.D6 => "deploy",
                Key.OemComma => "settings",
                _ => null
            };
            if (nav is not null)
            {
                Vm.NavigateToCommand.Execute(nav);
                e.Handled = true;
                return;
            }
        }

        // Context-aware Font Zoom: Ctrl+= / Ctrl+- / Ctrl+0 (Logs & Terminal; Kconfig handles its own)
        if (ctrl && !shift && e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0)
        {
            if (Vm.IsLogsPage)
            {
                if (e.Key is Key.OemPlus or Key.Add) Vm.ZoomLogInCommand.Execute(null);
                else if (e.Key is Key.OemMinus or Key.Subtract) Vm.ZoomLogOutCommand.Execute(null);
                else Vm.ZoomLogResetCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (Vm.IsTerminalPage)
            {
                if (e.Key is Key.OemPlus or Key.Add) Vm.Terminal.ZoomInCommand.Execute(null);
                else if (e.Key is Key.OemMinus or Key.Subtract) Vm.Terminal.ZoomOutCommand.Execute(null);
                else Vm.Terminal.ZoomResetCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // F5 -> Refresh workspace
        if (e.Key == Key.F5 && Vm.IsConnected)
        {
            _ = Vm.RefreshAllCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private void OnCommandPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null) return;
        if (e.Key == Key.Down)
        {
            Vm.MoveCommandPaletteSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            Vm.MoveCommandPaletteSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Vm.ExecuteCommandPaletteItemCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Vm.CloseCommandPaletteCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnCommandPaletteItemActivated(object? sender, TappedEventArgs e)
    {
        Vm?.ExecuteCommandPaletteItemCommand.Execute(null);
    }

    private void OnEnvBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        Vm?.CloseEnvironmentModalCommand.Execute(null);
    }

    private void OnConfigTransferBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        Vm?.CloseConfigTransferModalCommand.Execute(null);
    }

    private void OnPaletteBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        Vm?.CloseCommandPaletteCommand.Execute(null);
    }

    private void OnModalSurfacePressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnSelectTerminalTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is Control { DataContext: TerminalTabItem tab })
        {
            Vm.Terminal.SelectTabCommand.Execute(tab);
        }
    }

    private void OnRecentRunDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is not null && sender is ListBox { SelectedItem: ArchivedRunRow run })
        {
            Vm.OpenArchivedRunInLogsCommand.Execute(run);
        }
    }

    private void OnRefreshExtensionsClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || !Vm.IsConnected) return;
        _ = Vm.Packages.RefreshAllAsync();
        _ = Vm.Pipelines.RefreshAsync();
    }

    private void OnSideBarSashPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _isDraggingSideBarSash = true;
        _sashDragStartWindowX = e.GetPosition(this).X;
        _sashDragStartWidth = Vm.IsPrimarySideBarOpen ? Vm.ActiveSideBarWidth : 0.0;

        // Pause width transition during drag so resizing feels 1:1 instant at 60fps like VS Code
        _savedSideBarTransitions = PrimarySideBarHost.Transitions;
        PrimarySideBarHost.Transitions = null;
        PrimarySideBarSash.Classes.Add("dragging");
        e.Pointer.Capture(PrimarySideBarSash);
        e.Handled = true;
    }

    private void OnSideBarSashPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingSideBarSash || Vm is null)
            return;

        double delta = e.GetPosition(this).X - _sashDragStartWindowX;
        double desired = _sashDragStartWidth + delta;
        double maxWidth = Math.Max(260.0, Math.Min(520.0, Bounds.Width * 0.45));

        // VS Code snap-to-collapse when dragged below threshold (<105px)
        if (desired < 105.0)
        {
            Vm.SetSideBarDraggingCollapsed();
        }
        else
        {
            Vm.SetSideBarDraggingWidth(Math.Clamp(desired, 170.0, maxWidth));
        }
        e.Handled = true;
    }

    private void OnSideBarSashPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingSideBarSash)
            return;

        _isDraggingSideBarSash = false;
        e.Pointer.Capture(null);
        PrimarySideBarSash.Classes.Remove("dragging");
        PrimarySideBarHost.Transitions = _savedSideBarTransitions ?? new Transitions
        {
            new DoubleTransition
            {
                Property = Layoutable.WidthProperty,
                Duration = TimeSpan.FromMilliseconds(160),
                Easing = new CubicEaseOut()
            }
        };
        Vm?.CommitSideBarLayout();
        e.Handled = true;
    }

    private void OnSideBarSashDoubleTapped(object? sender, TappedEventArgs e)
    {
        Vm?.ResetCurrentSideBarWidth();
        e.Handled = true;
    }

    private void OnProfileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Vm is null || !IsLoaded) return;
        if (e.AddedItems.Count > 0)
        {
            _ = Vm.ConnectSelectedProfileAsync();
        }
    }

    private void PersistCurrentWindowGeometry()
    {
        if (Vm is null) return;
        Vm.SaveWindowLayout(Bounds.Width, Bounds.Height, WindowState == WindowState.Maximized);
    }

    public async Task ForceExitAsync()
    {
        if (_allowClose) return;
        PersistCurrentWindowGeometry();
        if (Vm is not null)
        {
            var cancel = Vm.Settings.CloseBehavior == CloseBehavior.ExitCancelBuildImmediately;
            await Vm.PerformExitShutdownAsync(cancelActiveBuild: cancel);
        }
        _allowClose = true;
        Close();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
            return;

        PersistCurrentWindowGeometry();
        e.Cancel = true;
        if (_handlingClose || Vm is null)
            return;

        _handlingClose = true;
        try
        {
            var behavior = Vm.Settings.CloseBehavior;
            if (behavior == CloseBehavior.MinimizeToTray)
            {
                Hide();
                return;
            }

            if (behavior == CloseBehavior.AskWhenBuilding && Vm.HasActiveTask)
            {
                var dialog = new FAContentDialog
                {
                    Title = "当前有正在进行的编译任务",
                    Content = $"任务「{Vm.ActiveTask?.Title}」仍在运行。你希望如何处理？",
                    PrimaryButtonText = "后台跑完再关 owbmd",
                    SecondaryButtonText = "立即终止编译并退出",
                    CloseButtonText = "最小化到托盘",
                    DefaultButton = FAContentDialogButton.Close
                };
                var res = await dialog.ShowAsync(this);
                if (res == FAContentDialogResult.None)
                {
                    Hide();
                    return;
                }
                var cancelNow = res == FAContentDialogResult.Secondary;
                await Vm.PerformExitShutdownAsync(cancelActiveBuild: cancelNow);
            }
            else
            {
                var cancelNow = behavior == CloseBehavior.ExitCancelBuildImmediately;
                await Vm.PerformExitShutdownAsync(cancelActiveBuild: cancelNow);
            }

            _allowClose = true;
            Close();
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
        }
        finally
        {
            _handlingClose = false;
        }
    }
}
