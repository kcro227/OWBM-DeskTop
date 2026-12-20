using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Owbm.Desktop.ViewModels;

namespace Owbm.Desktop.Views;

public partial class KconfigTreeSideBar : UserControl
{
    public KconfigTreeSideBar()
    {
        InitializeComponent();
        MenuTree.AddHandler(PointerPressedEvent, OnMenuTreePointerPressed, RoutingStrategies.Tunnel);
    }

    private KconfigViewModel? Vm => DataContext as KconfigViewModel;

    private void OnMenuTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Visual src)
        {
            if (src is ToggleButton || src.FindAncestorOfType<ToggleButton>() is not null)
                return;

            var item = src is TreeViewItem tvi ? tvi : src.FindAncestorOfType<TreeViewItem>();
            if (item?.DataContext is KconfigTreeNodeViewModel { HasServerChildren: true, IsPlaceholder: false } node)
            {
                bool wasAlreadySelected = ReferenceEquals(Vm.SelectedTreeNode, node);
                if (!node.IsExpanded)
                {
                    node.IsExpanded = true;
                }
                else if (wasAlreadySelected)
                {
                    node.IsExpanded = false;
                }
            }
        }
    }
}
