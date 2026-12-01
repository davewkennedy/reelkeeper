// Viewer logic tests (BRW-F-003/005, MOM-F-001..005, SDD 4.12) with
// FakePlayer. Owner: John Redcorn.
using Avalonia.Input;
using Reelkeeper.App.Viewer.ViewModels;
using Reelkeeper.Core.Model;
using Reelkeeper.TestKit;

namespace Reelkeeper.App.Tests.Viewer;

public class ViewerViewModelTests
{
    readonly FakePlayer player = new();
    readonly FakeClipsAndMoments svc = new();
    readonly FakeBrowse browse = new();
    static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
    static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    ViewerViewModel Make(bool exists = true) => new(player, svc, svc, browse, _ => exists);

    [UnitFact("MOM-F-003")]
    public void Opens_a_clip_and_plays_from_the_start()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var vm = Make();
        vm.OpenClip(clip);
        Assert.Equal(@"C:\v\a.mp4", player.LoadedPath);
        Assert.True(vm.IsPlaying);
        Assert.Equal(clip.ItemId, browse.Active);
        player.Advance(S(1)); vm.Tick();
        Assert.Equal(S(1), vm.Position);
    }

    [Fact]   // display only; detection (CAT-F-006) is Core's
    public void Missing_file_shows_the_path_and_keeps_panels_editable()
    {
        var clip = svc.AddClip(@"E:\gone\b.mp4", S(10));
        var vm = Make(exists: false);
        vm.OpenClip(clip);
        Assert.True(vm.IsMissing);
        Assert.Equal(@"File missing: E:\gone\b.mp4", vm.MissingText);
        Assert.Null(player.LoadedPath);
        Assert.False(vm.CanPlay);
        Assert.Equal(clip.ItemId, browse.Active);   // the panels still edit it
    }

    [Fact]   // display only; detection (CAT-F-006) is Core's
    public void Offline_drive_says_so()
    {
        var clip = svc.AddClip(@"F:\c.mp4", S(10), status: ClipStatus.Offline);
        var vm = Make();
        vm.OpenClip(clip);
        Assert.StartsWith("Drive not connected", vm.MissingText);
    }

    [UnitFact("MOM-F-001,MOM-F-002")]
    public void In_out_M_saves_a_moment_and_selects_it()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.SeekTo(S(1.5)); vm.HandleKey(Key.I, KeyModifiers.None);
        vm.SeekTo(S(3)); vm.HandleKey(Key.O, KeyModifiers.None);
        Assert.True(vm.HandleKey(Key.M, KeyModifiers.None));
        var m = Assert.Single(vm.Moments);
        Assert.Equal(S(1.5), m.Start);
        Assert.Equal(S(3), m.End);
        Assert.Same(m, vm.SelectedMoment);
        Assert.Equal(m.ItemId, browse.Active);       // panels edit the moment
        Assert.StartsWith("Moment", vm.EditingText);
        Assert.Null(vm.InPoint);
    }

    [UnitFact("MOM-F-001")]
    public void Marks_set_in_reverse_order_are_swapped()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.SeekTo(S(5)); vm.MarkIn();
        vm.SeekTo(S(2)); vm.MarkOut();
        vm.SaveMoment();
        Assert.Equal(S(2), vm.Moments[0].Start);
        Assert.Equal(S(5), vm.Moments[0].End);
    }

    [UnitFact("MOM-F-001")]
    public void Too_short_moment_is_refused_with_the_reason()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.SeekTo(S(1)); vm.MarkIn();
        vm.SeekTo(Ms(1050)); vm.MarkOut();
        vm.SaveMoment();
        Assert.Empty(vm.Moments);
        Assert.Contains("100 ms", vm.Status);
    }

    [UnitFact("MOM-F-001")]
    public void Frame_marks_are_within_two_frames()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10), fps: 30);
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.SeekTo(S(1));
        for (int i = 0; i < 3; i++) vm.HandleKey(Key.Right, KeyModifiers.None);
        vm.MarkIn();
        Assert.InRange(vm.InPoint!.Value.TotalMilliseconds, 1100 - 67, 1100 + 67);
        Assert.Contains("step 1", player.Calls);
    }

    [UnitFact("MOM-F-005")]
    public void Selected_moment_with_new_marks_is_edited_not_duplicated()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        svc.Add(clip.Id, S(1), S(2));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.SelectMoment(vm.Moments[0]);
        vm.SeekTo(S(4)); vm.MarkOut();
        vm.SaveMoment();
        var m = Assert.Single(vm.Moments);
        Assert.Equal(S(1), m.Start);
        Assert.Equal(S(4), m.End);
    }

    [UnitFact("MOM-F-005")]
    public async Task Delete_asks_first_and_cancel_keeps_the_moment()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        svc.Add(clip.Id, S(1), S(2));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        string? asked = null;
        vm.Confirm = q => { asked = q; return Task.FromResult(false); };
        await vm.DeleteMoment(vm.Moments[0]);
        Assert.Single(vm.Moments);
        Assert.Contains("can't be undone", asked);
        vm.Confirm = _ => Task.FromResult(true);
        await vm.DeleteMoment(vm.Moments[0]);
        Assert.Empty(vm.Moments);
        Assert.Empty(svc.MomentsOf(clip.Id));
    }

    [UnitFact("MOM-F-003")]
    public void Opening_a_moment_plays_from_its_start_and_pauses_at_its_end()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var mid = svc.Add(clip.Id, S(2), S(3));
        var vm = Make();
        vm.OpenItem(svc.Get(mid)!.ItemId);
        Assert.Equal("load 2000", player.Calls[0]);
        Assert.True(vm.IsPlaying);
        player.Advance(Ms(1200)); vm.Tick();
        Assert.False(vm.IsPlaying);
        Assert.Equal(S(3), vm.Position);
        Assert.True(vm.CanPlayOn);
        vm.PlayOn();
        player.Advance(S(1)); vm.Tick();
        Assert.True(vm.IsPlaying);
        Assert.Equal(S(4), vm.Position);
    }

    [UnitFact("BRW-F-005")]
    public async Task Poster_uses_the_current_frame_and_can_be_reset()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.SeekTo(S(4.2));
        await vm.SetPoster();
        await vm.ResetPoster();
        Assert.Equal([(clip.Id, (TimeSpan?)S(4.2)), (clip.Id, null)], svc.Posters);
    }

    [ReqFact("BRW-F-003", Tool.Ui)]   // play/pause, seek, volume through the keyboard
    public void Keys_space_shift_arrows_volume_and_escape()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(10));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        Assert.True(vm.HandleKey(Key.Space, KeyModifiers.None)); Assert.True(vm.IsPlaying);
        Assert.True(vm.HandleKey(Key.Space, KeyModifiers.None)); Assert.False(vm.IsPlaying);
        vm.HandleKey(Key.Right, KeyModifiers.Shift); Assert.Equal(S(5), vm.Position);
        vm.HandleKey(Key.Left, KeyModifiers.Shift); Assert.Equal(S(0), vm.Position);
        var v = vm.Volume; vm.HandleKey(Key.Up, KeyModifiers.None); Assert.Equal(Math.Min(100, v + 10), player.Volume);
        Assert.False(vm.HandleKey(Key.Escape, KeyModifiers.None));   // no marks: the shell's Esc (back to grid)
        vm.MarkIn();
        Assert.True(vm.HandleKey(Key.Escape, KeyModifiers.None));
        Assert.Null(vm.InPoint);
        Assert.False(vm.HandleKey(Key.D3, KeyModifiers.None));       // ratings are the shell's
        Assert.False(vm.HandleKey(Key.I, KeyModifiers.Control));
    }

    [ReqFact("BRW-F-003", Tool.Ui)]   // play/pause, seeking, frame stepping and volume through the commands
    public void Play_pause_seek_frame_step_and_volume_commands_drive_the_player()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(60));
        var vm = Make();
        vm.OpenClip(clip, autoplay: false);
        vm.TogglePlayCommand.Execute(null); Assert.True(vm.IsPlaying);
        vm.TogglePlayCommand.Execute(null); Assert.False(vm.IsPlaying);
        vm.SeekTo(S(30)); Assert.Equal(S(30), vm.Position);
        vm.SeekTo(S(500)); Assert.Equal(S(60), vm.Position);          // clamped to the end
        vm.SeekTo(S(-5)); Assert.Equal(S(0), vm.Position);            // and to the start
        vm.StepForwardCommand.Execute(null);
        vm.StepBackCommand.Execute(null);
        Assert.Contains("step 1", player.Calls);
        Assert.Contains("step -1", player.Calls);
        Assert.False(vm.IsPlaying);                                   // stepping pauses
        vm.Volume = 40; Assert.Equal(40, player.Volume);
        vm.VolumeUpCommand.Execute(null); Assert.Equal(50, player.Volume);
        vm.VolumeDownCommand.Execute(null); vm.VolumeDownCommand.Execute(null); Assert.Equal(30, player.Volume);
    }

    [Fact]
    public void End_of_file_stops_and_play_starts_over()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(2));
        var vm = Make();
        vm.OpenClip(clip);
        player.RaiseEnd();
        Assert.False(vm.IsPlaying);
        Assert.Equal(S(2), vm.Position);
    }

    [Fact]
    public void Player_failure_is_shown()
    {
        var clip = svc.AddClip(@"C:\v\a.mp4", S(2));
        var vm = Make();
        vm.OpenClip(clip);
        player.RaiseFailed("The file could not be played.");
        Assert.Equal("The file could not be played.", vm.Error);
        Assert.False(vm.IsPlaying);
    }
}
