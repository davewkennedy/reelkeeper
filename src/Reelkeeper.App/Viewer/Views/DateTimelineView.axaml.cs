using Avalonia.Controls;
using Avalonia.Threading;
using Reelkeeper.App.Viewer.ViewModels;

namespace Reelkeeper.App.Viewer.Views;

public partial class DateTimelineView : UserControl
{
    public DateTimelineView()
    {
        InitializeComponent();
        Chart.Hover += b => { if (DataContext is DateTimelineViewModel vm) vm.Hovered = b; };
        Chart.Chosen += (b, extend) => (DataContext as DateTimelineViewModel)?.Choose(b, extend);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DateTimelineViewModel vm) { vm.Post = a => Dispatcher.UIThread.Post(a); vm.Refresh(); }
    }
}
