using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Tests;

/// <summary>A synthetic catalog (no video files) opened for each ui flow through the REAL catalog service. The
/// standard world has 2,000 clips and a smart collection whose stored rule has been damaged ("Old lens rule");
/// <c>Ensure(UiWorld.Large)</c> opens a 20,000-clip catalog for the scroll measurement.
/// Avalonia's headless test harness builds a fresh Application, and so a fresh service provider, for each
/// test; the previous provider still holds the catalog's lock, so it is disposed first.</summary>
public static class UiWorld
{
    public const int Clips = 2000;
    public const int Large = 20_000;
    public const string BrokenName = "Old lens rule";
    static readonly object Gate = new();
    static IServiceProvider? lastProvider;
    static readonly Dictionary<int, string> built = new();
    public static string Folder { get; private set; } = "";

    public static void Ensure(int clips = Clips)
    {
        lock (Gate)
        {
            var sp = Reelkeeper.App.App.Services;
            if (!ReferenceEquals(sp, lastProvider))
            {
                (lastProvider as IDisposable)?.Dispose();        // releases the previous app instance's catalog lock
                lastProvider = sp;
            }
            var catalogs = sp.GetRequiredService<ICatalogService>();
            if (!built.TryGetValue(clips, out var folder))
            {
                folder = Path.Combine(Path.GetTempPath(), $"reelkeeper-ui{clips}-" + Guid.NewGuid().ToString("N")[..10]);
                SyntheticCatalog.Build(folder, clips);
                catalogs.Open(folder, readOnlyIfLocked: false);
                if (clips == Clips) AddCollections(sp, folder);
                built[clips] = folder;
            }
            Folder = folder;
            if (catalogs.Current == null || !string.Equals(catalogs.Current.Info.Folder, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
                catalogs.Open(folder, readOnlyIfLocked: false);
        }
    }

    static void AddCollections(IServiceProvider sp, string folder)
    {
        var cols = sp.GetRequiredService<ICollectionService>();
        cols.CreateSmart("Five stars", new RuleGroup(RuleMatch.All, new SmartRule[] { new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "4") }));
        cols.CreateSmart(BrokenName, new RuleGroup(RuleMatch.All, new SmartRule[] { new RuleCondition(RuleField.Camera, RuleOp.Contains, "Pixel") }));
        // damage the stored rule behind the program's back (an old version, a bad edit, a damaged file)
        using var c = new SqliteConnection($"Data Source={Path.Combine(folder, "catalog.reelkeeper")};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"UPDATE collections SET rule_json = '{{ no longer json' WHERE name = '{BrokenName}'";
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("could not damage the stored rule");
    }
}
