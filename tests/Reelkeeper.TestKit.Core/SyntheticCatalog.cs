using Reelkeeper.Catalog;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Testing;

namespace Reelkeeper.TestKit.Core;

/// <summary>A catalog with N clips and no video files, written straight through the store in ONE
/// transaction (about 7 s for 20,000). Deterministic for a given seed. Clips are spread over 6 years, 3
/// cameras and 40 folders; the first 2,000 carry ratings, flags, labels, titles and captions.</summary>
public static class SyntheticCatalog
{
    public sealed record Built(string Folder, IReadOnlyList<ClipId> Clips, long BuildMs);

    public static Built Build(string folder, int clips, int seed = 20260101)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var clock = new FakeClock(new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc));
        using var store = new SqliteCatalogFactory(clock).Create(folder);
        var rnd = new Random(seed);
        var cams = new[] { ("Apple", "iPhone 13"), ("GoPro", "HERO10"), ("Google", "Pixel 7") };
        var start = new DateTime(2020, 1, 1);
        var ids = new List<ClipId>(clips);
        using (var tx = store.Begin())
        {
            for (int i = 0; i < clips; i++)
            {
                var local = start.AddMinutes(rnd.Next(0, 6 * 365 * 24 * 60));
                var dir = $@"E:\Videos\{local:yyyy}\{local:MM}\trip{i % 40:00}";
                var name = $"CLIP{i:00000}.MP4";
                var cam = cams[i % 3];
                ids.Add(store.AddClip(new NewClip
                {
                    Location = new FileLocation("vol-synth", $@"Videos\{local:yyyy}\{local:MM}\trip{i % 40:00}\{name}", $@"{dir}\{name}"),
                    Folder = dir,
                    FileSize = 50_000_000 + i,
                    FileModifiedUtc = local.ToUniversalTime(),
                    Fingerprint = $"v1:{50_000_000 + i}:{i:x64}:{rnd.Next(1000, 90000)}",
                    Captured = CaptureTime.FromLocal(local, 0, CaptureSource.CreationTime),
                    Media = new MediaInfo
                    {
                        Duration = TimeSpan.FromSeconds(rnd.Next(3, 600)), Width = 1920, Height = 1080, Fps = 30, Codec = "h264",
                        Fingerprint = $"v1:{i}", CameraMake = cam.Item1, CameraModel = cam.Item2,
                    },
                    ImportedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i),
                }));
            }
            var items = store.GetClips(ids.Take(Math.Min(2000, clips)).ToList()).Select(c => c.ItemId).ToList();
            store.SetRating(items.Where((_, i) => i % 3 == 0).ToList(), 4);
            store.SetFlag(items.Where((_, i) => i % 5 == 0).ToList(), Flag.Pick);
            store.SetLabel(items.Where((_, i) => i % 7 == 0).ToList(), ColorLabel.Green);
            store.SetTitle(items.Where((_, i) => i % 2 == 0).ToList(), "Sunset at the beach");
            store.SetCaption(items.Where((_, i) => i % 4 == 0).ToList(), "Family on the pier");
            tx.Commit();
        }
        return new Built(folder, ids, sw.ElapsedMilliseconds);
    }
}
