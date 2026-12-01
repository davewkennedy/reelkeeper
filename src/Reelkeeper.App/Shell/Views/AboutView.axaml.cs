using Avalonia.Controls;
using Avalonia.Interactivity;
using Reelkeeper.App.Shell.ViewModels;

namespace Reelkeeper.App.Shell.Views;

public partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();
    private void OnClose(object? sender, RoutedEventArgs e) => (DataContext as AboutViewModel)?.CloseDialog();
}
