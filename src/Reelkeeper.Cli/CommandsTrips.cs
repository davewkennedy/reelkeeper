using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

public static class TripCmds
{
    static TripId TripArg(Ctx c, int index)
        => new(Args.ParseId(c.Arg(index, "<trip-id>"), "trip id"));

    static Task<int> Ok(Ctx c, object data, string text) => Task.FromResult(c.Emit(data, w => w.WriteLine(text)));

    public static Task<int> Propose(Ctx c)
    {
        c.NoExtra(0);
        var r = c.Svc<ITripService>().Propose();
        return Task.FromResult(c.Emit(r, w =>
            w.WriteLine($"proposed {r.Proposed} trip(s) from {r.ClipsConsidered} clip(s) ({r.ClipsSkippedMtimeOnly} skipped: only a file time)")));
    }

    public static Task<int> List(Ctx c)
    {
        c.NoExtra(0);
        TripStatus? status = c.Args.Get("status") is { } s ? Filters.Parse<TripStatus>(s, "status") : null;
        var trips = c.Svc<ITripService>().List(status);
        return Task.FromResult(c.Emit(trips, w =>
        {
            foreach (var t in trips)
                w.WriteLine($"{t.Id.Value,5} {t.Status,-9} {t.StartLocal:yyyy-MM-dd} .. {t.EndLocal:yyyy-MM-dd}  {t.ClipCount,4} clips  {t.Name}");
        }));
    }

    public static Task<int> Show(Ctx c)
    {
        var id = TripArg(c, 0);
        c.NoExtra(1);
        var trip = c.Svc<ITripService>().Get(id) ?? throw new NotFoundException("trip " + id);
        var candidates = c.Svc<ITripService>().CandidatesFor(id);
        return Task.FromResult(c.Emit(new { Trip = trip, CandidateClips = candidates }, w =>
        {
            w.WriteLine($"trip {trip.Id}  {trip.Status}  {trip.Name}");
            w.WriteLine($"{trip.StartLocal:yyyy-MM-dd HH:mm} .. {trip.EndLocal:yyyy-MM-dd HH:mm}  {trip.Clips.Count} clips");
            if (candidates.Count > 0) w.WriteLine($"{candidates.Count} new clip(s) may belong here");
        }));
    }

    public static Task<int> Accept(Ctx c)
    {
        var id = TripArg(c, 0);
        c.NoExtra(1);
        c.Svc<ITripService>().Accept(id);
        return Ok(c, new { Trip = id }, $"trip {id} accepted");
    }

    public static Task<int> Rename(Ctx c)
    {
        var id = TripArg(c, 0);
        var name = c.Arg(1, "<name>");
        c.NoExtra(2);
        c.Svc<ITripService>().Rename(id, name);
        return Ok(c, new { Trip = id, Name = name }, $"trip {id} renamed");
    }

    public static Task<int> Merge(Ctx c)
    {
        if (c.Rest.Count < 2) throw new UsageException("merge needs at least two trip ids");
        var ids = c.Rest.Select(t => new TripId(Args.ParseId(t, "trip id"))).Distinct().ToList();
        var merged = c.Svc<ITripService>().Merge(ids, c.Args.Get("name"));
        return Ok(c, new { Trip = merged, Merged = ids }, $"merged into trip {merged}");
    }

    public static Task<int> Split(Ctx c)
    {
        var id = TripArg(c, 0);
        c.NoExtra(1);
        var at = MomentCmds.LocalTime(c.Args.Require("at"), "--at");
        var created = c.Svc<ITripService>().Split(id, at);
        return Ok(c, new { Trip = id, NewTrip = created }, $"clips from {at:yyyy-MM-dd HH:mm} on are now trip {created}");
    }

    public static Task<int> Dismiss(Ctx c)
    {
        var id = TripArg(c, 0);
        c.NoExtra(1);
        c.Svc<ITripService>().Dismiss(id);
        return Ok(c, new { Trip = id }, $"trip {id} dismissed");
    }

    public static Task<int> Create(Ctx c)
    {
        var name = c.Arg(0, "<name>");
        var items = Targets.Items(c, 1, needConfirm: false);
        var clips = Targets.ClipsOf(c, items);
        var id = c.Svc<ITripService>().Create(name, clips);
        return Ok(c, new { Trip = id, Clips = clips.Count }, $"trip {id} created with {clips.Count} clip(s)");
    }

    public static Task<int> AddClips(Ctx c)
    {
        var id = TripArg(c, 0);
        var clips = Targets.ClipsOf(c, Targets.Items(c, 1, needConfirm: false));
        c.Svc<ITripService>().AddClips(id, clips);
        return Ok(c, new { Trip = id, Added = clips.Count }, $"added {clips.Count} clip(s) to trip {id}");
    }

    public static Task<int> RemoveClips(Ctx c)
    {
        var id = TripArg(c, 0);
        var clips = Targets.ClipItemsOnly(c, Targets.Items(c, 1, needConfirm: false), "trips remove");
        c.Svc<ITripService>().RemoveClips(id, clips);
        return Ok(c, new { Trip = id, Removed = clips.Count }, $"removed {clips.Count} clip(s) from trip {id}");
    }
}
