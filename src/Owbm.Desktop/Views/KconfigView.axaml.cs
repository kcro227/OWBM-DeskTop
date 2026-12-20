using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Owbm.Desktop.ViewModels;

namespace Owbm.Desktop.Views;

public partial class KconfigView : UserControl
{
    public KconfigView()
    {
        InitializeComponent();
        SearchBox.AddHandler(KeyDownEvent, OnSearchBoxKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
    }

    private KconfigViewModel? Vm => DataContext as KconfigViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (Vm is not null && KconfigContentGrid.ColumnDefinitions.Count >= 3)
        {
            KconfigContentGrid.ColumnDefinitions[2].Width = new GridLength(Vm.InspectorWidth, GridUnitType.Pixel);
        }
    }

    private void OnToastCardAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Visual card) return;
        Dispatcher.UIThread.Post(() => PlayToastEnterAnimation(card), DispatcherPriority.Render);
    }

    private static void PlayToastEnterAnimation(Visual card)
    {
        var anim = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(160),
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
                        new Setter(TranslateTransform.YProperty, 10.0)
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
        card.RenderTransform = new TranslateTransform(0, 10.0);
        _ = anim.RunAsync(card);
    }

    private void OnToastPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: KconfigToastItem item })
            item.IsHovered = true;
    }

    private void OnToastPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: KconfigToastItem item })
            item.IsHovered = false;
    }

    private void OnInspectorSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        if (Vm is not null && KconfigContentGrid.ColumnDefinitions.Count >= 3)
        {
            double actual = KconfigContentGrid.ColumnDefinitions[2].ActualWidth;
            if (actual > 100)
                Vm.CommitInspectorWidth(actual);
        }
    }

    private void OnKconfigKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.S)
        {
            _ = Vm.SaveArchiveCommand.ExecuteAsync(null);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key is Key.OemPlus or Key.Add)
        {
            Vm.ZoomInCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key is Key.OemMinus or Key.Subtract)
        {
            Vm.ZoomOutCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key is Key.D0 or Key.NumPad0)
        {
            Vm.ZoomResetCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.OemQuestion && !SearchBox.IsFocused)
        {
            SearchBox.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Vm.IsSearchMode)
        {
            _ = Vm.ClearSearchCommand.ExecuteAsync(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && !SearchBox.IsFocused && Vm.SelectedItem is not null && !Vm.SelectedItem.IsScalar)
        {
            _ = Vm.ToggleItemCommand.ExecuteAsync(Vm.SelectedItem);
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null) return;
        if (e.Key == Key.Enter)
        {
            Vm.SearchQuery = SearchBox.Text ?? string.Empty;
            _ = Vm.SearchCommand.ExecuteAsync(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _ = Vm.ClearSearchCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private void OnOptionDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm?.SelectedItem is { IsScalar: false } row)
        {
            _ = Vm.ToggleItemCommand.ExecuteAsync(row);
        }
    }

    private async void OnCopyRowSymbolClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Control { DataContext: KconfigRowItem row }) return;
        e.Handled = true;
        await CopyTextAsync(row.FullSymbol);
    }

    private async void OnCopyInspectorSymbolClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || string.IsNullOrEmpty(Vm.InspectorFullSymbol)) return;
        await CopyTextAsync(Vm.InspectorFullSymbol);
    }

    private async Task CopyTextAsync(string text)
    {
        try
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip is not null)
            {
                await clip.SetTextAsync(text);
                Vm?.NotifySymbolCopied(text);
            }
        }
        catch (Exception ex)
        {
            Vm?.ShowToast("复制失败", ex.Message, kind: "error", durationMs: 3000, dedupeKey: "copy");
        }
    }
}
