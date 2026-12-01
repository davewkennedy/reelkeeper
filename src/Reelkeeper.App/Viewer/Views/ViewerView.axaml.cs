using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.App.Viewer.ViewModels;

namespace Reelkeeper.App.Viewer.Views;

public partial class ViewerView : UserControl
{
    readonly DispatcherTimer _timer;
    ViewerViewModel? _vm;

    public ViewerView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => _vm?.Tick());
        Timeline.SeekRequested += at => _vm?.SeekTo(at);
        Timeline.MomentClicked += m => _vm?.SelectMoment(m, seek: true);
        MomentList.SelectionChanged += (_, e) =>
        {
            if (_vm is not null && MomentList.SelectedItem is MomentMark m && m != _vm.SelectedMoment) _vm.SelectMoment(m, seek: true);
        };
        LocateButton.Click += (_, _) => LocateRequested?.Invoke(_vm?.Clip);
        // Tunnel so the viewer sees its keys before the shell's window handler (SDD 4.12).
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    /// <summary>"Locate folder" (CAT-F-006): the host wires it to the shell's locate flow.</summary>
    public static event Action<Reelkeeper.Core.Model.Clip?>? LocateRequested;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as ViewerViewModel;
        if (_vm is null) return;
        _vm.Post = a => Dispatcher.UIThread.Post(a);
        _vm.PropertyChanged += OnVmChanged;
        VideoHost.Children.Clear();
        // The real player gets a native VideoView; FakePlayer (headless tests) gets none.
        if (_vm.Player is LibVlcPlayer lp)
            VideoHost.Children.Add(new LibVLCSharp.Avalonia.VideoView { MediaPlayer = lp.MediaPlayer });
    }

    // The paused frame (MOM-F-001): load the decoded file into memory, so the grabber may delete it.
    void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ViewerViewModel.PausedPicture) || _vm is null) return;
        var old = PausedImage.Source as Avalonia.Media.Imaging.Bitmap;
        Avalonia.Media.Imaging.Bitmap? next = null;
        if (_vm.PausedPicture is { } file)
            try { using var s = File.OpenRead(file); next = new Avalonia.Media.Imaging.Bitmap(s); }
            catch (Exception) { /* deleted or unreadable: keep none */ }
        PausedImage.Source = next;
        old?.Dispose();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Decode no wider than the screen pixels can show (4K sources: ~4x less to scale and load).
        if (_vm is not null)
            _vm.PictureMaxWidth = Math.Clamp((int)(e.NewSize.Width * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1)), 320, 3840);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
        Focus();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _vm?.Pause();
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Handled) return;
        // Single-key shortcuts never fire while typing (SDD 4.12).
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox) return;
        // Up/Down move within the focused moments list instead of changing the volume.
        if (e.Key is Key.Up or Key.Down && MomentList.IsKeyboardFocusWithin) return;
        if (_vm.HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
    }
}
