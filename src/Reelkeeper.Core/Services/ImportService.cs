using System.Collections.Concurrent;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

/// <summary>
/// Imports a folder (CAT-F-002..005, 007, 009, 010; SDD 4.2, 4.13). Files are only read. Per file:
/// - known location, same size and mtime: unchanged (CAT-F-004);
/// - known location, changed: re-probe. Same recording (the file's recorded capture time within
///   1 s, even if trimmed; with no recorded time, capture time AND duration within 1 s; see
///   SameRecording) = Changed, records kept, moments past the new end flagged (CAT-F-009).
///   A different recording = a NEW clip, the old one becomes Missing with its records;
/// - new location: a known fingerprint whose clip is Missing/Offline = a relink (default yes);
///   whose clip is still present = a second copy, skipped and reported; else a new clip.
/// Bad files become errors in the report, never exceptions. Each file's write is one
/// transaction, so cancelling leaves the catalog consistent (NF-N-002).
/// </summary>
public sealed class ImportService(CatalogService catalog, ICatalogEvents events, IFileSystem fs, IMediaProbe probe, IClock clock,
                                  Func<IXmpService>? xmp = null, Func<ITripService>? trips = null)
    : CatalogServiceBase(catalog, events), IImportService
{
    /// <summary>Video extensions imported (SRS 2.4 and the usual camera formats).</summary>
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".qt", ".avi", ".mkv", ".mts", ".m2ts", ".ts", ".3gp", ".3g2", ".wmv", ".asf",
        ".mpg", ".mpeg", ".m2v", ".vob", ".webm", ".mxf", ".dv", ".flv", ".insv", ".lrv",
    };

    public async Task<ImportReport> ImportAsync(string folder, ImportOptions options, IProgress<ImportProgress>? progress,
                                                CancellationToken cancellationToken)
    {
        Catalog.Require();
        var errors = new ConcurrentQueue<ImportError>();
        if (!fs.DirectoryExists(folder))
            return new ImportReport { Folder = folder, Errors = [new ImportError(folder, "folder not found")] };

        // 1. Scan (progress with FilesTotal unknown).
        var videos = new List<FileEntry>();
        var notVideo = 0;
        foreach (var f in fs.EnumerateFiles(folder, (path, why) => errors.Enqueue(new ImportError(path, why))))
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (Path.GetFileName(f.Path).StartsWith("._", StringComparison.Ordinal)) { notVideo++; continue; }   // macOS resource forks
            if (VideoExtensions.Contains(Path.GetExtension(f.Path))) videos.Add(f);
            else notVideo++;
            if ((videos.Count + notVideo) % 200 == 0) progress?.Report(new ImportProgress(videos.Count + notVideo, null, f.Path, 0, 0, errors.Count));
        }
        videos.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));

        // 2. Classify and probe (bounded parallel probing; writes serialized under the store gate).
        int seen = 0, added = 0, updated = 0, unchanged = 0, relinked = 0, replaced = 0;
        var addedClips = new ConcurrentQueue<ClipId>();
        var relinks = new ConcurrentQueue<RelinkOffer>();
        var duplicates = new ConcurrentQueue<RelinkOffer>();
        var changedItems = new ConcurrentQueue<ItemId>();
        var cancelled = false;
        try
        {
            await Parallel.ForEachAsync(videos, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
                CancellationToken = cancellationToken,
            }, async (file, ct) =>
            {
                var outcome = await ImportOneAsync(file, options, ct);
                switch (outcome.Kind)
                {
                    case Outcome.Added: Interlocked.Increment(ref added); addedClips.Enqueue(outcome.Clip); break;
                    case Outcome.Updated: Interlocked.Increment(ref updated); break;
                    case Outcome.Unchanged: Interlocked.Increment(ref unchanged); break;
                    case Outcome.Relinked: Interlocked.Increment(ref relinked); relinks.Enqueue(outcome.Offer!); break;
                    case Outcome.RelinkOffered: relinks.Enqueue(outcome.Offer!); break;
                    case Outcome.Duplicate: duplicates.Enqueue(outcome.Offer!); break;
                    case Outcome.Replaced:
                        Interlocked.Increment(ref replaced); Interlocked.Increment(ref added); addedClips.Enqueue(outcome.Clip); break;
                    case Outcome.Error: errors.Enqueue(new ImportError(file.Path, outcome.Error!)); break;
                }
                if (outcome.Item is { } item) changedItems.Enqueue(item);
                var n = Interlocked.Increment(ref seen);
                progress?.Report(new ImportProgress(n + notVideo, videos.Count + notVideo, file.Path, added, unchanged + updated,
                                                    errors.Count));
                if (n % 50 == 0 && !options.DryRun) Events.Raise(CatalogChange.Of(ChangeKind.Clips));
            });
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        cancelled |= cancellationToken.IsCancellationRequested;

        if (!options.DryRun) Events.Raise(CatalogChange.Of(ChangeKind.Clips | ChangeKind.Items, [.. changedItems]));

        // TRIP-F-001 (Hank): after every import that changed the catalog, Core proposes trips, so the App and the CLI
        // both see them. Never on a dry run or a cancelled import; a failure is reported, never thrown.
        TripProposalReport? tripReport = null;
        string? tripError = null;
        if (trips is not null && !options.DryRun && !cancelled && (added > 0 || relinked > 0))
        {
            try
            {
                lock (Catalog.StoreGate) tripReport = trips().Propose();
                Events.Raise(CatalogChange.Of(ChangeKind.Trips));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                tripError = e.Message;
            }
        }
        return new ImportReport
        {
            Folder = folder, Added = added, Updated = updated, Unchanged = unchanged, NotVideo = notVideo,
            Relinked = relinked, Relinks = [.. relinks], Duplicates = [.. duplicates], Replaced = replaced,
            Errors = [.. errors.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)],
            AddedClips = [.. addedClips.OrderBy(c => c.Value)], Cancelled = cancelled,
            Trips = tripReport, TripError = tripError,
        };
    }

    private enum Outcome { Added, Updated, Unchanged, Relinked, RelinkOffered, Duplicate, Replaced, Error }

    private sealed record Result(Outcome Kind, ClipId Clip = default, ItemId? Item = null, RelinkOffer? Offer = null, string? Error = null);

    private async Task<Result> ImportOneAsync(FileEntry file, ImportOptions options, CancellationToken ct)
    {
        FileLocation location;
        try { location = fs.Locate(file.Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new Result(Outcome.Error, Error: e.Message);
        }
        var known = Read(s => s.FindClip(location.VolumeId, location.RelativePath));
        if (known is not null && file.Matches(known.FileSize, known.FileModifiedUtc))
        {
            if (known.Status != ClipStatus.Ok && !options.DryRun)
                Write(ChangeKind.Clips, null, s => s.SetStatus([known.Id], ClipStatus.Ok));
            return new Result(Outcome.Unchanged, known.Id);
        }

        var probed = await probe.ProbeAsync(file.Path, ct);
        if (!probed.Ok) return new Result(Outcome.Error, Error: probed.Error ?? "unreadable");
        var media = probed.Media!;
        var captured = media.Captured ?? MtimeCapture(file.LastWriteUtc);

        if (known is not null)
        {
            if (SameRecording(known, media, captured) || known.Fingerprint == media.Fingerprint)
            {
                if (options.DryRun) return new Result(Outcome.Updated, known.Id);
                Write(ChangeKind.Clips, [known.ItemId], s => s.UpdateClipFile(known.Id, file.Size, file.LastWriteUtc, media.Fingerprint, media));
                return new Result(Outcome.Updated, known.Id, known.ItemId);
            }
            // A different recording reusing the name: the old clip becomes Missing (records kept) and moves aside.
            if (options.DryRun) return new Result(Outcome.Replaced);
            var id = Write(ChangeKind.Clips, null, s =>
            {
                s.Relink(known.Id, known.Location with { RelativePath = $"{known.Location.RelativePath}|replaced-{known.Id}" }, known.Folder);
                s.SetStatus([known.Id], ClipStatus.Missing);
                return AddNew(s, file, location, media, captured);
            });
            AfterAdd(id, file, media);
            return new Result(Outcome.Replaced, id);
        }

        // New location: relink, duplicate, or new. Decided INSIDE the write transaction (writes are serialized), so
        // two copies of one video in the same import can't both be added (Peggy: the parallel-import race).
        if (options.DryRun) return Decide(Read(s => s), file, location, media, captured, options, dryRun: true);
        var result = Write(ChangeKind.Clips, null, s => Decide(s, file, location, media, captured, options, dryRun: false));
        if (result.Kind == Outcome.Added) AfterAdd(result.Clip, file, media);
        return result;
    }

    private Result Decide(ICatalogStore s, FileEntry file, FileLocation location, MediaInfo media, CaptureTime captured,
                          ImportOptions options, bool dryRun)
    {
        if (s.FindClip(location.VolumeId, location.RelativePath) is { } here)
            return new Result(Outcome.Unchanged, here.Id);                       // another worker took this path meanwhile
        var matches = s.FindClipsByFingerprint(media.Fingerprint);
        // Missing (a mounted volume, file gone) relinks by default; Offline (volume not mounted) is only offered,
        // default no, so importing a backup drive doesn't steal clips from an unplugged original (Hank, SDD 4.13).
        var missing = matches.FirstOrDefault(c => c.Status == ClipStatus.Missing);
        var offline = matches.FirstOrDefault(c => c.Status == ClipStatus.Offline);
        if ((missing ?? offline) is { } gone)
        {
            var offer = new RelinkOffer(gone.Id, gone.Path, file.Path);
            var accept = gone.Status == ClipStatus.Missing ? options.AcceptRelinks : options.RelinkOffline;
            if (!accept || dryRun) return new Result(Outcome.RelinkOffered, Offer: offer);
            s.Relink(gone.Id, location, Folder(file.Path));
            return new Result(Outcome.Relinked, gone.Id, gone.ItemId, offer);
        }
        if (matches.Count > 0)
            return new Result(Outcome.Duplicate, Offer: new RelinkOffer(matches[0].Id, matches[0].Path, file.Path));
        if (dryRun) return new Result(Outcome.Added);
        return new Result(Outcome.Added, AddNew(s, file, location, media, captured));
    }

    private ClipId AddNew(ICatalogStore s, FileEntry file, FileLocation location, MediaInfo media, CaptureTime captured)
        => s.AddClip(new NewClip
        {
            Location = location, Folder = Folder(file.Path), FileSize = file.Size, FileModifiedUtc = file.LastWriteUtc,
            Fingerprint = media.Fingerprint, Captured = captured, Media = media, ImportedAtUtc = clock.UtcNow,
        });

    private void AfterAdd(ClipId clip, FileEntry file, MediaInfo media)
    {
        Catalog.PreviewQueue?.Enqueue(new PreviewRequest(clip, file.Path, media.Duration, null));
        if (xmp is null) return;
        try
        {
            lock (Catalog.StoreGate) xmp().ApplyOnImport(clip);   // sidecars are read for NEW clips only (SDD 4.11)
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidOperationException or System.Xml.XmlException)
        {
            /* a bad sidecar never fails the import */
        }
    }

    /// <summary>
    /// Is a changed file at a known location still the same recording (CAT-F-009; David, 2026-11-25, option A)?
    /// When the file carries its own recorded capture time (QuickTime creationdate or creation_time), that alone
    /// decides: within 1 s = the same recording even if the length changed (a trim keeps it); otherwise a new clip
    /// (a camera reusing the name, e.g. GoPro). With no recorded time (file name or file time only, which a reused
    /// name or a re-save don't change reliably) the earlier rule stays: capture time AND duration within 1 s.
    /// Always compared with what the FILE said last time, never the user's correction (Peggy: a date fix must not
    /// disable the check). A user-corrected clip's original source isn't stored; its file time is taken as
    /// recorded, and an old file-time value can't match a new recorded time within 1 s anyway.
    /// </summary>
    private static bool SameRecording(Clip known, MediaInfo media, CaptureTime captured)
    {
        var sameCapture = Math.Abs((known.FileCapturedLocal - captured.Local).TotalSeconds) <= 1;
        var recordedNow = media.Captured is { } now && IsRecorded(now.Source);
        var recordedBefore = known.Captured.Source == CaptureSource.User || IsRecorded(known.Captured.Source);
        if (recordedNow && recordedBefore) return sameCapture;
        return sameCapture && Math.Abs((known.Duration - media.Duration).TotalSeconds) <= 1;
    }

    /// <summary>A capture time the file itself recorded (written by the camera), not derived from its name or file time.</summary>
    private static bool IsRecorded(CaptureSource source)
        => source is CaptureSource.QuickTimeCreationDate or CaptureSource.CreationTime;

    private static string Folder(string path) => Path.GetDirectoryName(path) ?? path;

    /// <summary>The last resort (META-F-002): the file's modified time, in the PC's zone at that time.</summary>
    private CaptureTime MtimeCapture(DateTime mtimeUtc)
    {
        var offset = clock.LocalOffsetAt(mtimeUtc);
        return CaptureTime.FromLocal(mtimeUtc + offset, (int)offset.TotalMinutes, CaptureSource.FileMtime, assumed: true);
    }

    public int ApplyRelinks(IReadOnlyCollection<RelinkOffer> offers)
    {
        var n = 0;
        foreach (var o in offers)
        {
            var loc = fs.Locate(o.NewPath);
            Write(ChangeKind.Clips, null, s =>
            {
                if (s.FindClip(loc.VolumeId, loc.RelativePath) is not null) return;   // already in the catalog there
                s.Relink(o.Clip, loc, Folder(o.NewPath));
                n++;
            });
        }
        return n;
    }
}
