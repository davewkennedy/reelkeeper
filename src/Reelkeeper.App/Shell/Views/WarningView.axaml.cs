using Avalonia.Controls;
using Avalonia.Interactivity;
using Reelkeeper.App.Shell.ViewModels;

namespace Reelkeeper.App.Shell.Views;

public partial class WarningView : UserControl
{
    public WarningView() => InitializeComponent();
    private void OnDismiss(object? s, RoutedEventArgs e) => (DataContext as WarningViewModel)?.Dismiss();
}
