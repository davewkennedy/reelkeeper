using System.Globalization;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

public static class MomentCmds
{
    static ItemRecord ItemArg(Ctx c, int index, string what)
    {
        var id = new ItemId(Args.ParseId(c.Arg(index, what), what));
        return c.Store.GetItem(id) ?? throw new NotFoundException("item " + id);
    }

    public static Task<int> Add(Ctx c)
    {
        var item = ItemArg(c, 0, "<clip-item-id>");
        c.NoExtra(1);
        if (item.Kind != ItemKind.Clip) throw new UsageException($"item {item.Id} is a moment; give the clip's item id");
        var start = TimeText.Parse(c.Args.Require("start"), "--start");
        var end = TimeText.Parse(c.Args.Require("end"), "--end");
        var id = c.Svc<IMomentService>().Add(item.ClipId, start, end);
        var moment = c.Svc<IMomentService>().Get(id);
        return Task.FromResult(c.Emit(new { Moment = moment },
            w => w.WriteLine($"moment {id} (item {moment?.ItemId}) {TimeText.Format(start)} - {TimeText.Format(end)}")));
    }

    static MomentId MomentOf(ItemRecord item)
        => item.MomentId ?? throw new UsageException($"item {item.Id} is a clip, not a moment");

    public static Task<int> Edit(Ctx c)
    {
        var item = ItemArg(c, 0, "<moment-item-id>");
        c.NoExtra(1);
        var svc = c.Svc<IMomentService>();
        var id = MomentOf(item);
        var cur = svc.Get(id) ?? throw new NotFoundException("moment " + id);
        if (!c.Args.Has("start") && !c.Args.Has("end")) throw new UsageException("give --start and/or --end");
        var start = c.Args.Get("start") is { } s ? TimeText.Parse(s, "--start") : cur.Start;
        var end = c.Args.Get("end") is { } e ? TimeText.Parse(e, "--end") : cur.End;
        svc.Edit(id, start, end);
        return Task.FromResult(c.Emit(new { Moment = svc.Get(id) },
            w => w.WriteLine($"moment {id} now {TimeText.Format(start)} - {TimeText.Format(end)}")));
    }

    public static Task<int> Delete(Ctx c)
    {
        var item = ItemArg(c, 0, "<moment-item-id>");
        c.NoExtra(1);
        var id = MomentOf(item);
        c.Svc<IMomentService>().Delete(id);
        return Task.FromResult(c.Emit(new { Deleted = id }, w => w.WriteLine($"deleted moment {id}")));
    }

    static DateTime ParseLocal(string s, string what)
        => DateTime.TryParseExact(s, ["yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"],
               CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Unspecified)
            : throw new UsageException($"{what}: '{s}' is not a local date and time (yyyy-MM-ddTHH:mm[:ss])");

    public static DateTime LocalTime(string s, string what) => ParseLocal(s, what);

    static int? ParseOffset(string? s)
    {
        if (s is null) return null;
        if (int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var minutes)) return minutes;
        var sign = s.StartsWith('-') ? -1 : 1;
        var body = s.TrimStart('+', '-').Split(':');
        if (body.Length == 2 && int.TryParse(body[0], out var h) && int.TryParse(body[1], out var m)) return sign * (h * 60 + m);
        throw new UsageException($"--offset: '{s}' is not +hh:mm or minutes");
    }

    public static Task<int> DateFix(Ctx c)
    {
        var item = ItemArg(c, 0, "<clip-item-id>");
        c.NoExtra(1);
        if (item.Kind != ItemKind.Clip) throw new UsageException($"item {item.Id} is a moment; give the clip's item id");
        var to = ParseLocal(c.Args.Require("to"), "--to");
        var offset = ParseOffset(c.Args.Get("offset"));
        c.Svc<IClipService>().SetCaptureTime(item.ClipId, to, offset);
        return Task.FromResult(c.Emit(new { Clip = item.ClipId, Local = to, OffsetMinutes = offset },
            w => w.WriteLine($"clip {item.ClipId} capture time set to {to:yyyy-MM-dd HH:mm:ss}")));
    }

    public static Task<int> DateShift(Ctx c)
    {
        var by = TimeText.ParseShift(c.Args.Require("by"));
        var items = Targets.Items(c, 0);
        var clips = Targets.ClipItemsOnly(c, items, "date shift");
        c.Svc<IClipService>().ShiftCaptureTime(clips, by);
        return Task.FromResult(c.Emit(new { Shifted = clips.Count, ByMilliseconds = (long)by.TotalMilliseconds },
            w => w.WriteLine($"shifted {clips.Count} clip(s) by {by}")));
    }

    public static async Task<int> PosterSet(Ctx c)
    {
        var item = ItemArg(c, 0, "<clip-item-id>");
        c.NoExtra(1);
        if (item.Kind != ItemKind.Clip) throw new UsageException($"item {item.Id} is a moment; give the clip's item id");
        if (c.Args.Flag("default") == c.Args.Has("at")) throw new UsageException("give exactly one of --at <t> or --default");
        TimeSpan? at = c.Args.Flag("default") ? null : TimeText.Parse(c.Args.Require("at"), "--at");
        await c.Svc<IClipService>().SetPosterAsync(item.ClipId, at);
        await CatalogCmds.WaitForPreviews(c);
        return c.Emit(new { Clip = item.ClipId, PosterMs = at is { } t ? (long?)t.TotalMilliseconds : null },
            w => w.WriteLine(at is null ? "poster back to default" : $"poster at {TimeText.Format(at.Value)}"));
    }
}
