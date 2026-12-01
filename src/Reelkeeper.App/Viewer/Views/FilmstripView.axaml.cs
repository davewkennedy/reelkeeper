using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Reelkeeper.App.Viewer.ViewModels;

namespace Reelkeeper.App.Viewer.Views;

public partial class FilmstripView : UserControl
{
    public FilmstripView()
    {
        InitializeComponent();
        // A click opens the item; arrow keys only while the filmstrip has focus (SDD 4.12).
        Strip.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is FilmstripItem it) Vm?.OpenCommand.Execute(it);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Strip.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Vm is null) return;
            if (e.Key == Key.Right) { _ = Vm.Move(+1); e.Handled = true; }
            else if (e.Key == Key.Left) { _ = Vm.Move(-1); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        Strip.SelectionChanged += (_, _) => { if (Strip.SelectedItem is { } s) Strip.ScrollIntoView(s); };
    }

    FilmstripViewModel? Vm => DataContext as FilmstripViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm) vm.Post = a => Dispatcher.UIThread.Post(a);
    }
}
