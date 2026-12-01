using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Reelkeeper.App.Viewer.ViewModels;

namespace Reelkeeper.App.Viewer.Views;

public partial class RightPanelView : UserControl
{
    public RightPanelView()
    {
        InitializeComponent();
        // Title/caption commit on leaving the box or Enter (caption: Ctrl+Enter, since Enter is a new line).
        TitleBox.LostFocus += (_, _) => Vm?.Metadata.CommitTitleCommand.Execute(null);
        CaptionBox.LostFocus += (_, _) => Vm?.Metadata.CommitCaptionCommand.Execute(null);
        TitleBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Vm?.Metadata.CommitTitleCommand.Execute(null); e.Handled = true; } };
        CaptionBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Vm?.Metadata.CommitCaptionCommand.Execute(null); e.Handled = true; }
        };
        KeywordBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Vm?.Keywords.AddCommand.Execute(null); e.Handled = true; } };
    }

    RightPanelViewModel? Vm => DataContext as RightPanelViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.Metadata.Post = a => Dispatcher.UIThread.Post(a);
            vm.Keywords.Post = a => Dispatcher.UIThread.Post(a);
        }
    }
}
