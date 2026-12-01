// Project Reelkeeper: the preview store and the bounded background preview queue (owner: Dale).
// SDD 4.3, 4.11. Files: previews/<clipId>.jpg (thumbnail), previews/<clipId>.strip.jpg (skim strip),
// previews/m<momentId>.jpg (a moment's thumbnail, the frame at its start).
// Queue: CPU count / 2 workers (at least 1). Prioritize() moves pending work to the front (the visible
// grid first). A failed preview is logged to the catalog's preview log and never stops the queue.
using System.Collections.Concurrent;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Media;

public sealed class PreviewStore(string previewsDir) : IPreviewStore
{
    public const int StripFrames = 20;
    public string Directory { get; } = previewsDir;

    public string ThumbnailFile(ClipId clip) => Path.Combine(Directory, $"{clip.Value}.jpg");
    public string StripFile(ClipId clip) => Path.Combine(Directory, $"{clip.Value}.strip.jpg");
    public string MomentFile(MomentId m) => Path.Combine(Directory, $"m{m.Value}.jpg");

    public string? ThumbnailPath(ClipId clip) => File.Exists(ThumbnailFile(clip)) ? ThumbnailFile(clip) : null;
    public string? MomentThumbnailPath(MomentId moment) => File.Exists(MomentFile(moment)) ? MomentFile(moment) : null;
    public (string Path, int Frames)? SkimStrip(ClipId clip) =>
        File.Exists(StripFile(clip)) ? (StripFile(clip), StripFrames) : null;

    public event Action<ClipId>? PreviewReady;
    internal void Raise(ClipId clip) => PreviewReady?.Invoke(clip);
}

public sealed class PreviewQueue : IPreviewQueue, IDisposable
{
    readonly IThumbnailer thumbs;
    readonly PreviewStore store;
    readonly Action<string>? log;
    readonly object gate = new();
    readonly LinkedList<PreviewRequest> pending = new();
    readonly SemaphoreSlim signal = new(0);
    readonly CancellationTokenSource stop = new();
    readonly Task[] workers;
    int busy;
    TaskCompletionSource idle = NewIdle(completed: true);

    public PreviewQueue(IThumbnailer thumbnailer, PreviewStore store, int? workers = null, Action<string>? log = null)
    {
        thumbs = thumbnailer;
        this.store = store;
        this.log = log;
        System.IO.Directory.CreateDirectory(store.Directory);
        int n = Math.Max(1, workers ?? Environment.ProcessorCount / 2);
        this.workers = Enumerable.Range(0, n).Select(_ => Task.Run(WorkAsync)).ToArray();
    }

    public int Pending { get { lock (gate) return pending.Count + busy; } }

    public void Enqueue(PreviewRequest request)
    {
        lock (gate)
        {
            // one pending request per clip/moment: a newer one (e.g. a new poster time) replaces it
            for (var n = pending.First; n != null; n = n.Next)
                if (n.Value.Clip == request.Clip && n.Value.Moment == request.Moment) { pending.Remove(n); break; }
            pending.AddLast(request);
            if (idle.Task.IsCompleted) idle = NewIdle(completed: false);
        }
        signal.Release();
    }

    public void Prioritize(IEnumerable<ClipId> clips)
    {
        var want = clips.ToHashSet();
        lock (gate)
        {
            var front = new List<PreviewRequest>();
            for (var n = pending.First; n != null;)
            {
                var next = n.Next;
                if (want.Contains(n.Value.Clip)) { front.Add(n.Value); pending.Remove(n); }
                n = next;
            }
            for (int i = front.Count - 1; i >= 0; i--) pending.AddFirst(front[i]);
        }
    }

    public Task WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        Task t;
        lock (gate) t = idle.Task;
        return t.WaitAsync(cancellationToken);
    }

    async Task WorkAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try { await signal.WaitAsync(stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            PreviewRequest? job;
            lock (gate)
            {
                job = pending.First?.Value;
                if (job == null) continue;
                pending.RemoveFirst();
                busy++;
            }
            try { await RunAsync(job, stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log?.Invoke($"preview failed for clip {job.Clip}: {e.Message}"); }
            finally
            {
                lock (gate)
                {
                    busy--;
                    if (pending.Count == 0 && busy == 0) idle.TrySetResult();
                }
            }
        }
    }

    async Task RunAsync(PreviewRequest r, CancellationToken ct)
    {
        if (r.Moment is { } m)
        {
            await thumbs.MakeThumbnailAsync(r.VideoPath, r.Duration, r.MomentStart ?? TimeSpan.Zero, store.MomentFile(m), ct)
                        .ConfigureAwait(false);
        }
        else
        {
            await thumbs.MakeThumbnailAsync(r.VideoPath, r.Duration, r.Poster, store.ThumbnailFile(r.Clip), ct).ConfigureAwait(false);
            // the strip doesn't depend on the poster: only make it when it's missing
            if (!File.Exists(store.StripFile(r.Clip)))
                await thumbs.MakeSkimStripAsync(r.VideoPath, r.Duration, PreviewStore.StripFrames, store.StripFile(r.Clip), ct)
                            .ConfigureAwait(false);
        }
        store.Raise(r.Clip);
    }

    static TaskCompletionSource NewIdle(bool completed)
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed) t.SetResult();
        return t;
    }

    public void Dispose()
    {
        stop.Cancel();
        try { Task.WaitAll(workers, TimeSpan.FromSeconds(5)); } catch (AggregateException) { /* cancelled */ }
        stop.Dispose();
        signal.Dispose();
    }
}
