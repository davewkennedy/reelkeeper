using Avalonia.Controls;
using Reelkeeper.App.Shell.ViewModels;

namespace Reelkeeper.App.Shell.Views;

public partial class FilterBarView : UserControl
{
    public FilterBarView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { if (DataContext is FilterBarViewModel vm) vm.FocusSearch = () => { SearchBox.Focus(); SearchBox.SelectAll(); }; };
    }
}
