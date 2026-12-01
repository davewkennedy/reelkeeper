// Project Reelkeeper: trips (owner: Dale). SDD 4.5, 4.11, 4.13; TRIP-F-001..005.
//
// Proposal: clips sorted by LOCAL capture time; a new group starts after a gap of more than GapHours, or
// between consecutive clips that both have GPS and are more than DistanceKm apart. A group spanning more
// than MaxDays is split at its largest internal gap (earliest on a tie), repeatedly, until every part fits.
// Groups of fewer than MinClips are not proposed. Clips dated only by their file time are left out.
// Re-running deletes the current Proposed trips and recomputes over clips not in an Accepted trip; a group
// holding >= 80% of a Dismissed trip's clips is not proposed again (the user said no).
// Any user change (accept, rename, membership, merge, split, keywords) makes a trip Accepted, and Accepted
// trips are never recomputed (TRIP-F-005). A clip is in at most one non-dismissed trip.
// Trip keywords are COPIED to its clips with source trip:<id>; removing one removes only those copies.
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

public sealed record TripOptions
{
    public double GapHours { get; init; } = 30;
    public double DistanceKm { get; init; } = 100;
    public double MaxDays { get; init; } = 14;
    public int MinClips { get; init; } = 3;
    public double DismissedOverlap { get; init; } = 0.8;
    public bool IncludeFileTimeOnly { get; init; }
}

public sealed class TripService(ICatalogStore store, TripOptions? options = null) : ITripService
{
    readonly TripOptions opt = options ?? new TripOptions();

    // ---------------------------------------------------------------- proposals
    // Safe to run after every import (the importer does): idempotent, and an unchanged proposal keeps its
    // id (so the App's "(proposed)" rows don't flicker or lose their selection). Whole-catalog cost: one
    // pass over the clips plus one read per trip, no per-clip queries.
    public TripProposalReport Propose()
    {
        using var tx = store.Begin();
        var inAccepted = new HashSet<ClipId>();
        foreach (var t in store.Trips(TripStatus.Accepted))
            if (store.GetTrip(t.Id) is { } trip) inAccepted.UnionWith(trip.Clips);
        var dismissed = store.Trips(TripStatus.Dismissed)
            .Select(t => store.GetTrip(t.Id)?.Clips.ToHashSet() ?? []).Where(s => s.Count > 0).ToList();
        var existing = store.Trips(TripStatus.Proposed)
            .Select(t => store.GetTrip(t.Id)).Where(t => t != null).ToList();

        int skippedMtime = 0;
        var candidates = new List<Clip>();
        foreach (var c in store.AllClips())
        {
            if (inAccepted.Contains(c.Id)) continue;
            if (c.Captured.Source == CaptureSource.FileMtime && !opt.IncludeFileTimeOnly) { skippedMtime++; continue; }
            candidates.Add(c);
        }
        var keep = new HashSet<TripId>();
        var add = new List<List<Clip>>();
        foreach (var group in Group(candidates, opt))
        {
            if (group.Count < opt.MinClips) continue;
            var ids = group.Select(c => c.Id).ToHashSet();
            if (dismissed.Any(d => d.Count(ids.Contains) >= opt.DismissedOverlap * d.Count)) continue;
            var same = existing.FirstOrDefault(t => !keep.Contains(t!.Id) && t.Clips.Count == ids.Count && t.Clips.All(ids.Contains));
            if (same != null) keep.Add(same.Id);
            else add.Add(group);
        }
        foreach (var t in existing.Where(t => !keep.Contains(t!.Id))) store.DeleteTrip(t!.Id);
        // Names must tell trips apart in the panel: two groups from one folder on one day (e.g. split by distance)
        // get their time range added, and a remaining clash gets a number.
        var used = store.Trips().Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in add)
        {
            var name = DefaultName(g);
            if (used.Contains(name))
            {
                var o = g.OrderBy(c => c.Captured.Local).ToList();
                name = $"{name} {o[0].Captured.Local:HH:mm}-{o[^1].Captured.Local:HH:mm}";
                for (int k = 2; used.Contains(name); k++) name = $"{DefaultName(g)} ({k})";
            }
            used.Add(name);
            store.AddTrip(name, TripStatus.Proposed, g.Select(c => c.Id).ToList());
        }
        tx.Commit();
        return new TripProposalReport(keep.Count + add.Count, candidates.Count, skippedMtime);
    }

    /// <summary>The grouping rule, pure (for tests and the CLI's dry run).</summary>
    public static List<List<Clip>> Group(IEnumerable<Clip> clips, TripOptions opt)
    {
        var sorted = clips.OrderBy(c => c.Captured.Local).ThenBy(c => c.Id.Value).ToList();
        var groups = new List<List<Clip>>();
        List<Clip>? cur = null;
        foreach (var c in sorted)
        {
            var prev = cur?[^1];
            bool split = prev == null || (c.Captured.Local - prev.Captured.Local).TotalHours > opt.GapHours ||
                         (prev.Gps is { } a && c.Gps is { } b && DistanceKm(a, b) > opt.DistanceKm);
            if (split) { cur = []; groups.Add(cur); }
            cur!.Add(c);
        }
        var result = new List<List<Clip>>();
        foreach (var g in groups) SplitLong(g, opt.MaxDays, result);
        return result;
    }

    static void SplitLong(List<Clip> g, double maxDays, List<List<Clip>> into)
    {
        if (g.Count < 2 || (g[^1].Captured.Local - g[0].Captured.Local).TotalDays <= maxDays) { into.Add(g); return; }
        int at = 1;
        var best = TimeSpan.MinValue;
        for (int i = 1; i < g.Count; i++)
        {
            var gap = g[i].Captured.Local - g[i - 1].Captured.Local;
            if (gap > best) { best = gap; at = i; }   // strictly greater: the earliest of equal gaps
        }
        SplitLong(g.GetRange(0, at), maxDays, into);
        SplitLong(g.GetRange(at, g.Count - at), maxDays, into);
    }

    /// <summary>Great-circle distance (haversine), km.</summary>
    public static double DistanceKm(GeoPoint a, GeoPoint b)
    {
        const double R = 6371.0088;
        double rad(double d) => d * Math.PI / 180;
        double dLat = rad(b.Latitude - a.Latitude), dLon = rad(b.Longitude - a.Longitude);
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(rad(a.Latitude)) * Math.Cos(rad(b.Latitude)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>"Borrego 2019-03-12..15": the most common folder name (the earliest clip's on a tie) and an
    /// ISO date range ("2019-03-30..04-02" across months, "2019-12-30..2020-01-02" across years).</summary>
    public static string DefaultName(IReadOnlyList<Clip> clips)
    {
        var ordered = clips.OrderBy(c => c.Captured.Local).ToList();
        var folder = ordered.Select(c => FolderName(c.Folder))
            .Select((name, i) => (name, i)).GroupBy(x => x.name)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(x => x.i)).First().Key;
        var a = ordered[0].Captured.Day;
        var b = ordered[^1].Captured.Day;
        string range = a == b ? $"{a:yyyy-MM-dd}"
            : a.Year != b.Year ? $"{a:yyyy-MM-dd}..{b:yyyy-MM-dd}"
            : a.Month != b.Month ? $"{a:yyyy-MM-dd}..{b:MM-dd}"
            : $"{a:yyyy-MM-dd}..{b:dd}";
        return string.IsNullOrEmpty(folder) ? range : $"{folder} {range}";
    }

    static string FolderName(string folder)
    {
        var f = folder.TrimEnd('\\', '/');
        var name = Path.GetFileName(f);
        return string.IsNullOrEmpty(name) ? f : name;
    }

    // ---------------------------------------------------------------- reads
    public IReadOnlyList<TripSummary> List(TripStatus? status = null) => store.Trips(status);
    public Trip? Get(TripId trip) => store.GetTrip(trip);

    public IReadOnlyList<ClipId> CandidatesFor(TripId trip)
    {
        var t = Must(trip);
        return store.AllClips()
            .Where(c => c.Captured.Local >= t.StartLocal && c.Captured.Local <= t.EndLocal && store.TripOfClip(c.Id) == null)
            .Select(c => c.Id).ToList();
    }

    // ---------------------------------------------------------------- user changes (all -> Accepted)
    public void Accept(TripId trip)
    {
        var t = Must(trip);
        store.UpdateTrip(trip, t.Name, TripStatus.Accepted);
    }

    public void Rename(TripId trip, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("a trip needs a name");
        Must(trip);
        store.UpdateTrip(trip, name.Trim(), TripStatus.Accepted);
    }

    public void Dismiss(TripId trip)
    {
        var t = Must(trip);
        store.UpdateTrip(trip, t.Name, TripStatus.Dismissed);   // keeps its clip set (SDD 4.13)
    }

    public TripId Merge(IReadOnlyCollection<TripId> trips, string? name = null)
    {
        if (trips.Count < 2) throw new ArgumentException("merge needs at least two trips");
        using var tx = store.Begin();
        var all = trips.Select(Must).ToList();
        var clips = all.SelectMany(t => t.Clips).Distinct().ToList();
        var keep = all.OrderBy(t => t.StartLocal).First();
        foreach (var t in all.Where(t => t.Id != keep.Id))
        {
            // its keyword copies now belong to the merged trip, so RemoveKeyword on it still finds them
            store.RetagKeywordSource(t.Id, keep.Id);
            store.DeleteTrip(t.Id);
        }
        store.SetTripClips(keep.Id, clips);
        store.UpdateTrip(keep.Id, string.IsNullOrWhiteSpace(name) ? keep.Name : name.Trim(), TripStatus.Accepted);
        tx.Commit();
        return keep.Id;
    }

    public TripId Split(TripId trip, DateTime atLocal)
    {
        using var tx = store.Begin();
        var t = Must(trip);
        var clips = store.GetClips(t.Clips);
        var before = clips.Where(c => c.Captured.Local < atLocal).ToList();
        var after = clips.Where(c => c.Captured.Local >= atLocal).ToList();
        if (before.Count == 0 || after.Count == 0) throw new ArgumentException("the split time leaves one side empty");
        store.SetTripClips(trip, before.Select(c => c.Id).ToList());
        store.UpdateTrip(trip, t.Name, TripStatus.Accepted);
        var added = store.AddTrip(DefaultName(after), TripStatus.Accepted, after.Select(c => c.Id).ToList());
        tx.Commit();
        return added;
    }

    public TripId Create(string name, IReadOnlyCollection<ClipId> clips)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("a trip needs a name");
        if (clips.Count == 0) throw new ArgumentException("a trip needs clips");
        using var tx = store.Begin();
        TakeFromOtherTrips(clips, null);
        var id = store.AddTrip(name.Trim(), TripStatus.Accepted, clips.Distinct().ToList());
        tx.Commit();
        return id;
    }

    public void AddClips(TripId trip, IReadOnlyCollection<ClipId> clips)
    {
        using var tx = store.Begin();
        var t = Must(trip);
        TakeFromOtherTrips(clips, trip);
        store.SetTripClips(trip, t.Clips.Concat(clips).Distinct().ToList());
        store.UpdateTrip(trip, t.Name, TripStatus.Accepted);
        tx.Commit();
    }

    public void RemoveClips(TripId trip, IReadOnlyCollection<ClipId> clips)
    {
        using var tx = store.Begin();
        var t = Must(trip);
        var drop = clips.ToHashSet();
        store.SetTripClips(trip, t.Clips.Where(c => !drop.Contains(c)).ToList());
        store.UpdateTrip(trip, t.Name, TripStatus.Accepted);
        tx.Commit();
    }

    public KeywordId AddKeyword(TripId trip, string keywordPath)
    {
        var names = Keyword.ParsePath(keywordPath);
        if (names.Count == 0) throw new ArgumentException("empty keyword");
        using var tx = store.Begin();
        var t = Must(trip);
        KeywordId? parent = null;
        foreach (var n in names) parent = store.GetOrCreateKeyword(parent, n);
        var items = t.Clips.Select(store.ItemOfClip).ToList();
        store.AddKeyword(items, parent!.Value, KeywordSource.FromTrip(trip));
        store.UpdateTrip(trip, t.Name, TripStatus.Accepted);
        tx.Commit();
        return parent.Value;
    }

    public void RemoveKeyword(TripId trip, KeywordId keyword)
    {
        using var tx = store.Begin();
        var t = Must(trip);
        store.RemoveKeyword(t.Clips.Select(store.ItemOfClip).ToList(), keyword, KeywordSource.FromTrip(trip));
        store.UpdateTrip(trip, t.Name, TripStatus.Accepted);
        tx.Commit();
    }

    // A clip moved into a trip leaves its previous non-dismissed trip (which becomes Accepted, or goes if empty).
    void TakeFromOtherTrips(IReadOnlyCollection<ClipId> clips, TripId? into)
    {
        foreach (var g in clips.Select(c => (Clip: c, Trip: store.TripOfClip(c)))
                               .Where(x => x.Trip is { } t && t != into).GroupBy(x => x.Trip!.Value))
        {
            var old = Must(g.Key);
            var drop = g.Select(x => x.Clip).ToHashSet();
            var left = old.Clips.Where(c => !drop.Contains(c)).ToList();
            if (left.Count == 0) store.DeleteTrip(old.Id);
            else
            {
                store.SetTripClips(old.Id, left);
                store.UpdateTrip(old.Id, old.Name, TripStatus.Accepted);
            }
        }
    }

    Trip Must(TripId id) => store.GetTrip(id) ?? throw new ArgumentException($"no trip {id}");
}
