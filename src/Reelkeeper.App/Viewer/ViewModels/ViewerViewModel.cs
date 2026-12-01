// The viewer (BRW-F-003, BRW-F-005, MOM-F-001..005, SDD 4.12): plays one
// clip, marks/edits/deletes its moments, sets the poster frame. UI-free
// logic, so the headless tests drive it with FakePlayer. Owner: John Redcorn.
using System.Collections.ObjectModel;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Reelkeeper.App.Services;
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Viewer.ViewModels;

/// <summary>A moment on the timeline (MOM-F-004).</summary>
public sealed partial class MomentMark : ObservableObject
{
    public MomentMark(Moment m) { Update(m); }
    public MomentId Id { get; private set; }
    public ItemId ItemId { get; private set; }
    [ObservableProperty] TimeSpan _start;
    [ObservableProperty] TimeSpan _end;
    [ObservableProperty] bool _outOfRange;
    [ObservableProperty] bool _isSelected;
    public string Label => $"{TimeFormat.Short(Start)} â€“ {TimeFormat.Short(End)}";
    partial void OnStartChanged(TimeSpan value) => OnPropertyChanged(nameof(Label));
    partial void OnEndChanged(TimeSpan value) => OnPropertyChanged(nameof(Label));
    internal void Update(Moment m) { Id = m.Id; ItemId = m.ItemId; Start = m.Start; End = m.End; OutOfRange = m.OutOfRange; }
}

public static class TimeFormat
{
    /// <summary>1:32 / 1:32.4 / 1:02:03 style, for marks and the position readout.</summary>
    public static string Short(TimeSpan t, bool tenths = false)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        var s = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        return tenths ? $"{s}.{t.Milliseconds / 100}" : s;
    }
}

public sealed partial class ViewerViewModel : ObservableObject, IDisposable
{
    readonly IPlayer _player;
    readonly IClipService _clips;
    readonly IMomentService _moments;
    readonly IBrowseContext _browse;
    readonly Func<string, bool> _fileExists;

    Clip? _clip;
    TimeSpan? _stopAt;          // a moment being played pauses here (MOM-F-003)

    public ViewerViewModel(IPlayer player, IClipService clips, IMomentService moments, IBrowseContext browse,
                           Func<string, bool>? fileExists = null)
    {
        _player = player;
        _clips = clips;
        _moments = moments;
        _browse = browse;
        _fileExists = fileExists ?? File.Exists;
        _player.EndReached += () => Post(() => { IsPlaying = false; _stopAt = null; Tick(); });
        _player.Failed += msg => Post(() => { Error = msg; IsPlaying = false; });
        _volume = _player.Volume;
        WeakReferenceMessenger.Default.Register<ViewerViewModel, OpenViewerRequested>(this, (vm, m) => vm.OpenItem(m.Item, m.StartAt));
    }

    /// <summary>Marshals player-thread events to the UI thread; the view sets it (tests run inline).</summary>
    public Action<Action> Post { get; set; } = a => a();

    /// <summary>Asks the user to confirm (delete moment). The view sets a dialog; default: yes.</summary>
    public Func<string, Task<bool>> Confirm { get; set; } = _ => Task.FromResult(true);

    public ObservableCollection<MomentMark> Moments { get; } = [];

    public IPlayer Player => _player;
    public Clip? Clip => _clip;

    [ObservableProperty] string _title = "";
    [ObservableProperty] TimeSpan _position;
    [ObservableProperty] TimeSpan _duration;
    [ObservableProperty] bool _isPlaying;
    [ObservableProperty] int _volume;
    [ObservableProperty] TimeSpan? _inPoint;
    [ObservableProperty] TimeSpan? _outPoint;
    [ObservableProperty] MomentMark? _selectedMoment;
    [ObservableProperty] bool _isMissing;
    [ObservableProperty] string? _missingText;
    [ObservableProperty] string? _error;
    [ObservableProperty] string? _status;
    [ObservableProperty] bool _canPlayOn;

    public bool HasClip => _clip is not null;
    public bool CanPlay => _clip is not null && !IsMissing;
    public string PositionText => $"{TimeFormat.Short(Position, tenths: true)} / {TimeFormat.Short(Duration)}";
    public string MarksText => (InPoint, OutPoint) switch
    {
        (null, null) => "No marks (I = in, O = out, M = save moment)",
        _ => $"In {(InPoint is { } i ? TimeFormat.Short(i, true) : "â€“")}  Â·  Out {(OutPoint is { } o ? TimeFormat.Short(o, true) : "â€“")}",
    };
    /// <summary>Which item the panels edit (SDD 4.12: "say so").</summary>
    public string EditingText => SelectedMoment is { } m ? $"Moment {m.Label}" : _clip is null ? "" : "Whole clip";

    partial void OnPositionChanged(TimeSpan value) => OnPropertyChanged(nameof(PositionText));
    partial void OnDurationChanged(TimeSpan value) => OnPropertyChanged(nameof(PositionText));
    partial void OnInPointChanged(TimeSpan? value) => OnPropertyChanged(nameof(MarksText));
    partial void OnOutPointChanged(TimeSpan? value) => OnPropertyChanged(nameof(MarksText));
    partial void OnIsMissingChanged(bool value) { OnPropertyChanged(nameof(CanPlay)); OnPropertyChanged(nameof(ShowPausedPicture)); }
    partial void OnVolumeChanged(int value) { if (_player.Volume != value) _player.Volume = value; }
    partial void OnSelectedMomentChanged(MomentMark? oldValue, MomentMark? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        OnPropertyChanged(nameof(EditingText));
    }

    // ---------------------------------------------------------------- open

    /// <summary>Opens an item: a clip from its start (or <paramref name="start"/>), a moment from its start,
    /// pausing at its end (MOM-F-003).</summary>
    public void Open(ItemSummary item, bool autoplay = true)
    {
        var clip = _clips.Get(item.ClipId);
        if (clip is null) { Error = "This clip is no longer in the catalog."; return; }
        Moment? moment = item.MomentId is { } mid ? _moments.Get(mid) : null;
        OpenClip(clip, moment, autoplay);
    }

    /// <summary>Opens by item id (the shell's OpenViewerRequested): a clip, or a moment of it.</summary>
    public void OpenItem(ItemId item, TimeSpan? startAt = null, bool autoplay = true)
    {
        var clip = _clips.ClipOfItem(item);
        if (clip is null) { Error = "This item is no longer in the catalog."; return; }
        var moment = item == clip.ItemId ? null : _moments.MomentsOf(clip.Id).FirstOrDefault(m => m.ItemId == item);
        OpenClip(clip, moment, autoplay);
        if (moment is null && startAt is { } at && at > TimeSpan.Zero) SeekTo(at);
    }

    public void OpenClip(Clip clip, Moment? moment = null, bool autoplay = true)
    {
        _clip = clip;
        Error = null;
        Status = null;
        _stopAt = null;
        CanPlayOn = false;
        InPoint = OutPoint = null;
        _pictureFailed = false;
        _shownFrame = null;
        PausedPicture = null;
        Title = clip.FileName;
        Duration = clip.Duration;
        LoadMoments();
        OnPropertyChanged(nameof(HasClip));
        OnPropertyChanged(nameof(ShowPausedPicture));

        IsMissing = clip.Status is ClipStatus.Missing or ClipStatus.Offline || !_fileExists(clip.Path);
        MissingText = IsMissing
            ? (clip.Status == ClipStatus.Offline ? $"Drive not connected: {clip.Path}" : $"File missing: {clip.Path}")
            : null;

        var start = moment?.Start ?? TimeSpan.Zero;
        SelectedMoment = moment is null ? null : Moments.FirstOrDefault(m => m.Id == moment.Id);
        _browse.SetActive(moment?.ItemId ?? clip.ItemId);

        if (IsMissing) { _player.Unload(); Position = start; IsPlaying = false; return; }   // panels stay editable
        _player.Load(clip.Path, clip.Duration, clip.Fps, start);
        Position = start;
        if (moment is not null) _stopAt = moment.End;
        if (autoplay) Play();
    }

    public void Close()
    {
        _player.Unload();
        _clip = null;
        PausedPicture = null;
        _shownFrame = null;
        Moments.Clear();
        SelectedMoment = null;
        IsPlaying = false;
        OnPropertyChanged(nameof(HasClip));
        OnPropertyChanged(nameof(ShowPausedPicture));
    }

    void LoadMoments()
    {
        Moments.Clear();
        if (_clip is null) return;
        foreach (var m in _moments.MomentsOf(_clip.Id).OrderBy(m => m.Start)) Moments.Add(new MomentMark(m));
    }

    // ---------------------------------------------------------------- clock

    /// <summary>Called by the view's timer (~30 Hz): refresh the position, pause at a moment's end.</summary>
    public void Tick()
    {
        if (_clip is null || IsMissing) return;
        var p = _player.Position;
        if (_stopAt is { } stop && _player.IsPlaying && p >= stop)
        {
            _player.Pause();
            _player.Seek(stop);
            p = stop;
            _stopAt = null;
            CanPlayOn = true;
        }
        Position = p;
        IsPlaying = _player.IsPlaying;
        UpdatePausedPicture();
    }

    // ---------------------------------------------------------------- exact paused picture (MOM-F-001)

    /// <summary>Decodes the exact frame shown while paused; null shows LibVLC's picture (tests, no FFmpeg).</summary>
    public IFrameGrabber? Frames { get; set; }
    /// <summary>The view sets it from its size: the paused picture's decode width.</summary>
    public int PictureMaxWidth { get; set; } = 1920;

    [ObservableProperty] string? _pausedPicture;          // image file of the frame at Position
    [ObservableProperty] bool _pausedPicturePending;      // PausedPicture is an earlier frame: the new one is decoding
    bool _pictureFailed;                                  // FFmpeg could not decode this clip: fall back to LibVLC
    volatile bool _grabbing;
    /// <summary>A paused frame is being decoded (tests wait on it).</summary>
    public bool IsDecodingPicture => _grabbing;
    (string Path, long Frame)? _shownFrame;

    /// <summary>While paused, the view hides LibVLC's surface and shows <see cref="PausedPicture"/>: a paused LibVLC 3
    /// seek can leave a stale frame on screen, so what you see would not be what you mark.</summary>
    public bool ShowPausedPicture => Frames is not null && CanPlay && !IsPlaying && !_pictureFailed;
    /// <summary>LibVLC's native surface is shown (it can't be covered: airspace, so it is hidden instead).</summary>
    public bool ShowVideo => CanPlay && !ShowPausedPicture;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(ShowPausedPicture)) base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowVideo)));
    }

    partial void OnIsPlayingChanged(bool value) { OnPropertyChanged(nameof(ShowPausedPicture)); if (!value) UpdatePausedPicture(); }

    /// <summary>Latest position wins, one decode at a time: a new decode starts when the previous one ends.</summary>
    void UpdatePausedPicture()
    {
        if (!ShowPausedPicture || _clip is not { } clip || _grabbing) return;
        var at = Position;
        var key = (clip.Path, FfmpegFrameGrabber.FrameAt(at, clip.Fps));
        if (_shownFrame == key) { PausedPicturePending = false; return; }
        _grabbing = true;
        PausedPicturePending = true;
        _ = GrabAsync(clip, at, key);
    }

    async Task GrabAsync(Clip clip, TimeSpan at, (string Path, long Frame) key)
    {
        string? file = null;
        try { file = await Frames!.GrabAsync(clip.Path, at, clip.Fps, PictureMaxWidth, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { /* treated as "can't decode" below */ }
        Post(() =>
        {
            _grabbing = false;
            if (!ReferenceEquals(_clip, clip)) { UpdatePausedPicture(); return; }   // another clip opened meanwhile
            if (file is null)
            {
                _pictureFailed = true;
                PausedPicturePending = false;
                Status = "The exact paused frame isn't available for this file; the picture may be a nearby frame.";
                OnPropertyChanged(nameof(ShowPausedPicture));
                return;
            }
            PausedPicture = file;
            _shownFrame = key;
            UpdatePausedPicture();   // the position moved while decoding: decode again
        });
    }

    // ---------------------------------------------------------------- transport

    [RelayCommand] public void TogglePlay() { if (IsPlaying) Pause(); else Play(); }

    public void Play()
    {
        if (!CanPlay) return;
        _player.Play();
        IsPlaying = true;
        CanPlayOn = false;
        Tick();
    }

    public void Pause()
    {
        _player.Pause();
        IsPlaying = false;
        Tick();
    }

    /// <summary>MOM-F-003 "play on": continue past the moment's end.</summary>
    [RelayCommand] public void PlayOn() { _stopAt = null; CanPlayOn = false; Play(); }

    [RelayCommand] public void StepForward() => Step(+1);
    [RelayCommand] public void StepBack() => Step(-1);

    void Step(int dir)
    {
        if (!CanPlay) return;
        _stopAt = null;
        _player.StepFrame(dir);
        IsPlaying = false;
        Tick();
    }

    public void SeekTo(TimeSpan at)
    {
        if (!CanPlay) return;
        if (at < TimeSpan.Zero) at = TimeSpan.Zero;
        if (at > Duration) at = Duration;
        _stopAt = null;
        CanPlayOn = false;
        _player.Seek(at);
        Tick();
    }

    [RelayCommand] public void SkipBack() => SeekTo(Position - TimeSpan.FromSeconds(5));
    [RelayCommand] public void SkipForward() => SeekTo(Position + TimeSpan.FromSeconds(5));
    [RelayCommand] public void VolumeUp() => Volume = Math.Min(100, Volume + 10);
    [RelayCommand] public void VolumeDown() => Volume = Math.Max(0, Volume - 10);

    // ---------------------------------------------------------------- moments

    [RelayCommand] public void MarkIn() { if (CanPlay) { InPoint = Position; Status = null; } }
    [RelayCommand] public void MarkOut() { if (CanPlay) { OutPoint = Position; Status = null; } }
    [RelayCommand] public void ClearMarks() { InPoint = OutPoint = null; Status = null; }

    /// <summary>M: saves the in/out span as a new moment, or, with a moment selected and new marks set, moves
    /// that moment (MOM-F-001, MOM-F-005). Missing in = clip start; missing out = the current position.</summary>
    [RelayCommand]
    public void SaveMoment()
    {
        if (_clip is null) return;
        if (InPoint is null && OutPoint is null) { Status = "Set an in point (I) and an out point (O) first."; return; }
        var start = InPoint ?? (SelectedMoment?.Start ?? TimeSpan.Zero);
        var end = OutPoint ?? (SelectedMoment?.End ?? Position);
        if (end < start) (start, end) = (end, start);
        if (Moment.Validate(start, end, _clip.Duration) is { } why) { Status = $"Not saved: {why}."; return; }
        try
        {
            if (SelectedMoment is { } sel)
            {
                _moments.Edit(sel.Id, start, end);
                Status = $"Moment changed to {TimeFormat.Short(start, true)} â€“ {TimeFormat.Short(end, true)}.";
                var id = sel.Id;
                LoadMoments();
                SelectedMoment = Moments.FirstOrDefault(m => m.Id == id);
            }
            else
            {
                var id = _moments.Add(_clip.Id, start, end);
                Status = $"Moment saved: {TimeFormat.Short(start, true)} â€“ {TimeFormat.Short(end, true)}.";
                LoadMoments();
                SelectMoment(Moments.FirstOrDefault(m => m.Id == id), seek: false);
            }
            InPoint = OutPoint = null;
            WeakReferenceMessenger.Default.Send(new ItemsChanged(_clip.Id));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            Status = $"Not saved: {e.Message}";
        }
    }

    /// <summary>Selects a moment on the timeline: the panels edit it, and the player goes to its start.</summary>
    [RelayCommand]
    public void SelectMoment(MomentMark? m) => SelectMoment(m, seek: true);

    public void SelectMoment(MomentMark? m, bool seek)
    {
        if (_clip is null) return;
        SelectedMoment = m;
        if (m is null) { _browse.SetActive(_clip.ItemId); return; }
        _browse.SetActive(m.ItemId);
        if (seek && CanPlay) { _player.Pause(); IsPlaying = false; SeekTo(m.Start); _stopAt = m.End; }
    }

    /// <summary>Back to editing the whole clip.</summary>
    [RelayCommand] public void SelectClip() => SelectMoment(null, seek: false);

    [RelayCommand] public void PlayMoment(MomentMark? m)
    {
        if (m is null) return;
        SelectMoment(m, seek: true);
        _stopAt = m.End;
        Play();
    }

    [RelayCommand]
    public async Task DeleteMoment(MomentMark? m)
    {
        m ??= SelectedMoment;
        if (m is null || _clip is null) return;
        if (!await Confirm($"Delete the moment {m.Label}? Its rating, keywords and collection entries go with it. This can't be undone."))
            return;
        _moments.Delete(m.Id);
        if (SelectedMoment == m) SelectMoment(null, seek: false);
        LoadMoments();
        Status = $"Moment {m.Label} deleted.";
        WeakReferenceMessenger.Default.Send(new ItemsChanged(_clip.Id));
    }

    // ---------------------------------------------------------------- poster

    /// <summary>BRW-F-005: the current frame becomes the clip's thumbnail.</summary>
    [RelayCommand]
    public async Task SetPoster()
    {
        if (_clip is null || !CanPlay) return;
        var at = Position;
        await _clips.SetPosterAsync(_clip.Id, at);
        Status = $"Poster frame set at {TimeFormat.Short(at, true)}.";
    }

    [RelayCommand]
    public async Task ResetPoster()
    {
        if (_clip is null) return;
        await _clips.SetPosterAsync(_clip.Id, null);
        Status = "Poster frame back to the default.";
    }

    // ---------------------------------------------------------------- keys

    /// <summary>Viewer keys (SDD 4.12). Returns true when handled; the shell handles the rest (ratings etc.).
    /// The view calls this only when focus isn't in a text box.</summary>
    public bool HandleKey(Key key, KeyModifiers mods)
    {
        if (_clip is null || (mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return false;
        bool shift = mods.HasFlag(KeyModifiers.Shift);
        switch (key)
        {
            case Key.Space: TogglePlay(); return true;
            case Key.Right: if (shift) SkipForward(); else StepForward(); return true;
            case Key.Left: if (shift) SkipBack(); else StepBack(); return true;
            case Key.Up: VolumeUp(); return true;
            case Key.Down: VolumeDown(); return true;
            case Key.I when !shift: MarkIn(); return true;
            case Key.O when !shift: MarkOut(); return true;
            case Key.M when !shift: SaveMoment(); return true;
            case Key.Escape when InPoint is not null || OutPoint is not null: ClearMarks(); return true;   // else the shell's Esc (back to grid)
            case Key.Delete when SelectedMoment is not null: _ = DeleteMoment(SelectedMoment); return true;
            default: return false;
        }
    }

    public void Dispose() { WeakReferenceMessenger.Default.UnregisterAll(this); _player.Dispose(); }
}
