using System.ComponentModel;
using Avalonia.Controls;
using Owbm.Desktop.ViewModels;

namespace Owbm.Desktop.Views;

public partial class PackagesView : UserControl
{
    private PackagesViewModel? _boundVm;
    private double _lastRawEditorWidth = 380.0;

    public PackagesView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm is not null)
            _boundVm.PropertyChanged -= OnVmPropertyChanged;

        _boundVm = DataContext as PackagesViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnVmPropertyChanged;
            UpdateRawEditorColumn(_boundVm.ShowRawFeedsEditor);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PackagesViewModel.ShowRawFeedsEditor) && _boundVm is not null)
        {
            UpdateRawEditorColumn(_boundVm.ShowRawFeedsEditor);
        }
    }

    private void UpdateRawEditorColumn(bool open)
    {
        if (FeedsSplitGrid.ColumnDefinitions.Count < 3) return;
        if (open)
        {
            FeedsSplitGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            FeedsSplitGrid.ColumnDefinitions[2].Width = new GridLength(Math.Clamp(_lastRawEditorWidth, 260, 560), GridUnitType.Pixel);
        }
        else
        {
            double cur = FeedsSplitGrid.ColumnDefinitions[2].ActualWidth;
            if (cur >= 220) _lastRawEditorWidth = cur;
            FeedsSplitGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            FeedsSplitGrid.ColumnDefinitions[2].Width = new GridLength(0, GridUnitType.Pixel);
        }
    }
}
