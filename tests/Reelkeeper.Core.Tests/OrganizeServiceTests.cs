using System.Text.Json;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit;

namespace Reelkeeper.Core.Tests;

public sealed class OrganizeServiceTests : ServiceTestBase
{
    private static readonly DateTime Mar12 = new(2019, 3, 12, 10, 0, 0);

    private async Task<List<ItemSummary>> Three()
    {
        Video(@"E:\Borrego\a.mp4", 60, Mar12);
        Video(@"E:\Borrego\b.mp4", 60, Mar12.AddHours(1));
        Video(@"E:\Home\c.mp4", 60, Mar12.AddDays(30));
        await ImportAsync(@"E:\");
        return All();
    }

    [UnitFact("ORG-F-003,ORG-F-004")]
    public async Task KeywordPathsCreateTheTreeAndApplyToMany()
    {
        var items = (await Three()).Select(i => i.Id).ToList();
        var leaf = Organize.AddKeyword(items, "Places > California > Borrego");
        var tree = Organize.KeywordTree();
        var places = Assert.Single(tree);
        Assert.Equal(("Places", 0), (places.Name, places.Count));
        Assert.Equal(("Places > California > Borrego", 3), (places.Children[0].Children[0].FullPath, places.Children[0].Children[0].Count));
        Assert.Equal(leaf, Organize.FindKeyword("places>california>borrego"));
        Organize.RemoveKeyword([items[0]], leaf);
        Assert.Equal(2, Organize.KeywordsOf(items).Single().ItemCount);           // "2 of 3"
        Assert.Contains(Changes, c => c.What.HasFlag(ChangeKind.Keywords));
    }

    [UnitFact("ORG-F-005")]
    public async Task SuggestsKeywordsFromTheSameFolderThenRecent()
    {
        var items = await Three();
        var a = items.Single(i => i.FileName == "a.mp4").Id;
        var b = items.Single(i => i.FileName == "b.mp4").Id;
        var c = items.Single(i => i.FileName == "c.mp4").Id;
        Organize.AddKeyword([b], "Desert");
        Organize.AddKeyword([b], "Wildflowers");
        Organize.AddKeyword([c], "Birthday");                                  // other folder: only as "recent"
        var s = Organize.Suggest([a]);
        Assert.Equal(["Desert", "Wildflowers"], s.Take(2).Select(k => k.Name).Order());   // same folder first
        Assert.Contains(s, k => k.Name == "Birthday");                          // then recently used
        Organize.AddKeyword([a], "Desert");
        Assert.DoesNotContain(Organize.Suggest([a]), k => k.Name == "Desert");  // not what it already has
    }

    [UnitFact("META-F-003,META-F-005")]
    public async Task DateFixAndTimeShiftSurviveReimport()
    {
        var items = await Three();
        var clipA = items.Single(i => i.FileName == "a.mp4").ClipId;
        var clipB = items.Single(i => i.FileName == "b.mp4").ClipId;
        Clips.SetCaptureTime(clipA, new DateTime(2018, 1, 1, 9, 0, 0), null);
        Clips.ShiftCaptureTime([clipB], TimeSpan.FromHours(-2));
        Assert.Equal(new DateTime(2019, 3, 12, 9, 0, 0), Store.GetClip(clipB)!.Captured.Local);
        // A changed file re-probes, but the user's date stays.
        Video(@"E:\Borrego\a.mp4", 60, Mar12, size: 1, mtimeUtc: DateTime.UtcNow, fingerprint: "v1:a2");
        await ImportAsync(@"E:\Borrego");
        var a = Store.GetClip(clipA)!;
        Assert.Equal((new DateTime(2018, 1, 1, 9, 0, 0), CaptureSource.User), (a.Captured.Local, a.Captured.Source));
    }

    [UnitFact("BRW-F-005")]
    public async Task PosterFrameIsSavedAndRequeued()
    {
        var clip = (await Three())[0].ClipId;
        Previews.Requests.Clear();
        await Clips.SetPosterAsync(clip, TimeSpan.FromSeconds(12));
        Assert.Equal(TimeSpan.FromSeconds(12), Store.GetClip(clip)!.PosterTime);
        Assert.Equal(TimeSpan.FromSeconds(12), Assert.Single(Previews.Requests).Poster);
        Assert.Contains(clip, Previews.Prioritized);
        await Assert.ThrowsAsync<ArgumentException>(() => Clips.SetPosterAsync(clip, TimeSpan.FromSeconds(99)));
    }

    [UnitFact("MOM-F-001,MOM-F-003")]
    public async Task MomentsValidateAndShowUpBesideClips()
    {
        var clip = (await Three())[0].ClipId;
        Assert.Throws<ArgumentException>(() => Moments.Add(clip, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5.05)));   // < 100 ms
        Assert.Throws<ArgumentException>(() => Moments.Add(clip, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(70)));   // past the end
        var m = Moments.Add(clip, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));
        Moments.Add(clip, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(25));                                          // overlaps allowed
        var item = Store.ItemOfMoment(m);
        Organize.SetTitle([item], "Coyote");
        var found = Search.Query(new ItemQuery { Filter = new ItemFilter { Text = "coyote" } });
        Assert.Equal((ItemKind.Moment, TimeSpan.FromSeconds(10)), (found.Items.Single().Kind, found.Items.Single().Start));
        Assert.Equal(5, All().Count);                                           // 3 clips + 2 moments
    }

    [UnitFact("COL-F-003")]
    public async Task SmartRulesParseValidateAndRoundTrip()
    {
        await Three();
        const string json = """
            {"type":"group","Match":"All","Rules":[
              {"type":"cond","Field":"Rating","Op":"AtLeast","Value":"3"},
              {"type":"cond","Field":"Folder","Op":"Equals","Value":"E:\\Borrego"}]}
            """;
        var rule = Collections.ParseRule(json);
        Assert.Equal(0, Search.CountMatches(rule));                             // the editor's live count, before saving
        var id = Collections.CreateSmart("Good Borrego", rule);
        Assert.Equal(0, Collections.List().Single().ItemCount);
        Organize.SetRating([.. All().Select(i => i.Id)], 4);
        Assert.Equal(2, Collections.List().Single().ItemCount);                 // always current
        Assert.Equal(2, Search.CountMatches(rule));
        Assert.Throws<ArgumentException>(() => Search.CountMatches(new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "x")));
        Assert.Equal(rule.ToString(), Collections.ParseRule(Collections.FormatRule(rule)).ToString());
        Assert.Throws<ArgumentException>(() => Collections.ParseRule("""{"type":"cond","Field":"Rating","Op":"AtLeast","Value":"7"}"""));
        Assert.Throws<ArgumentException>(() => Collections.ParseRule("""{"type":"cond","Field":"Flag","Op":"AtLeast","Value":"Pick"}"""));
        Assert.Throws<ArgumentException>(() => Collections.ParseRule("not json"));
        Assert.NotNull(Collections.Get(id));
    }

    [UnitFact("COL-F-003")]
    public void MalformedRulesAreValidationErrorsAndAnyCasingWorks()
    {
        // Boomhauer's red CLI test via Peggy: these crashed with NullReferenceException.
        foreach (var bad in new[]
        {
            """{"type":"group"}""",
            """{"type":"group","match":"All"}""",
            """{"type":"group","match":"All","rules":[null]}""",
            """{"type":"cond","op":"AtLeast","value":"3"}""",
            """{"type":"cond","field":"Rating","value":"3"}""",
            """{"type":"cond","field":"Rating","op":"AtLeast"}""",
            """{"type":"nope"}""",
            """{"match":"All","rules":[]}""",
            """[]""",
            """null""",
        })
            Assert.Throws<ArgumentException>(() => Collections.ParseRule(bad));
        var lower = Collections.ParseRule("""{"type":"group","match":"all","rules":[{"type":"cond","field":"rating","op":"atleast","value":"3"}]}""");
        var pascal = Collections.ParseRule("""{"type":"group","Match":"All","Rules":[{"type":"cond","Field":"Rating","Op":"AtLeast","Value":"3"}]}""");
        Assert.Equal(Collections.FormatRule(pascal), Collections.FormatRule(lower));
    }

    [UnitFact("COL-F-004")]
    public void ABrokenStoredRuleNeverCrashesTheCatalog()
    {
        // Peggy: a rule stored by an older build or edited by hand must give an "invalid rule" collection, not a crash.
        var good = Collections.CreateSmart("Good", new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "0"));
        var broken = Collections.CreateSmart("Broken", new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "1"));
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(
                   $"Data Source={Path.Combine(Dir, CatalogInfo.DatabaseFileName)};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE collections SET rule_json = '{\"type\":\"group\"}' WHERE name = 'Broken'";
            cmd.ExecuteNonQuery();
        }
        var list = Collections.List();
        var b = list.Single(c => c.Id == broken);
        Assert.Equal(0, b.ItemCount);
        Assert.NotNull(b.Error);
        Assert.Null(list.Single(c => c.Id == good).Error);
        Assert.Empty(Search.Query(new ItemQuery { Scope = new Scope.Collection(broken) }).Items);
        Assert.NotNull(Collections.Get(broken)!.RuleError);
    }

    [UnitFact("COL-F-003")]
    public void ARuleStoredByAnOlderBuildStillReads()
    {
        // Bobby: before 85c67f6 the store wrote enums as numbers; the App then showed a valid rule as broken.
        var id = Collections.CreateSmart("Old", new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "0"));
        const string legacy = "{\"type\":\"group\",\"Match\":0,\"Rules\":[{\"type\":\"cond\",\"Field\":0,\"Op\":2,\"Value\":\"3\",\"Value2\":null}]}";
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(
                   $"Data Source={Path.Combine(Dir, CatalogInfo.DatabaseFileName)};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE collections SET rule_json = $j WHERE name = 'Old'";
            cmd.Parameters.AddWithValue("$j", legacy);
            cmd.ExecuteNonQuery();
        }
        var col = Collections.Get(id)!;
        Assert.Null(col.RuleError);
        var g = Assert.IsType<RuleGroup>(col.Rule);
        Assert.Equal(RuleMatch.All, g.Match);
        Assert.Equal(new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "3"), Assert.Single(g.Rules));
        Assert.Null(Collections.List().Single(c => c.Id == id).Error);
        // A number that isn't a value of the enum is still a validation error, not a crash.
        Assert.Throws<ArgumentException>(() => Collections.ParseRule("{\"type\":\"cond\",\"Field\":99,\"Op\":0}"));
    }

    [UnitFact("XMP-F-002")]
    public async Task ExportsEveryRecordAsJson()
    {
        var items = await Three();
        var clip = items[0];
        Organize.SetRating([clip.Id], 3);
        Organize.AddKeyword([clip.Id], "Places > Borrego");
        Moments.Add(clip.ClipId, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        Collections.Create("Favorites");
        var path = Path.Combine(@"E:\Exports", "catalog.json");
        Export.ExportJson(path);
        using var doc = JsonDocument.Parse(Fs.ReadAllTextIfExists(path)!);
        var root = doc.RootElement;
        Assert.Equal(("reelkeeper-export", 1), (root.GetProperty("format").GetString(), root.GetProperty("version").GetInt32()));
        Assert.Equal(3, root.GetProperty("clips").GetArrayLength());
        var first = root.GetProperty("clips").EnumerateArray().Single(c => c.GetProperty("clipId").GetInt64() == clip.ClipId.Value);
        Assert.Equal(3, first.GetProperty("record").GetProperty("rating").GetInt32());
        Assert.Equal("Places > Borrego", first.GetProperty("record").GetProperty("keywords")[0].GetString());
        Assert.Equal(1000, first.GetProperty("moments")[0].GetProperty("startMs").GetInt64());
        Assert.Equal("Favorites", root.GetProperty("collections")[0].GetProperty("name").GetString());
        Assert.Throws<InvalidOperationException>(() => Fs.WriteSidecar(@"E:\x.mp4", "nope"));   // never a video
        // Peggy's review: never silently replace a file, and never write beside catalogued videos.
        Assert.Throws<IOException>(() => Export.ExportJson(path));
        Export.ExportJson(path, overwrite: true);
        Assert.Throws<InvalidOperationException>(() => Export.ExportJson(@"E:\Borrego\a.mp4.json", overwrite: true));
        Assert.Throws<ArgumentException>(() => Export.ExportJson(@"E:\Exports\catalog.txt"));
    }

    [UnitFact("CAT-F-008")]
    public async Task RemoveFromCatalogNeverTouchesDisk()
    {
        var clip = (await Three())[0].ClipId;
        Clips.Remove([clip]);
        Assert.Null(Clips.Get(clip));
        Assert.True(Fs.FileExists(@"E:\Borrego\a.mp4"));
        Assert.Empty(Fs.Writes);
    }

    [UnitFact("CAT-F-001")]
    public void SwitchingCatalogsKeepsARecentList()
    {
        var other = Dir + "-other";
        try
        {
            Catalog.Create(other);
            Assert.Equal(other, Catalog.Info!.Folder);
            Catalog.Open(Dir);
            Assert.Equal([Dir, other], Catalog.Recent);
            Assert.Contains(Changes, c => c.What == ChangeKind.Catalog);
            Catalog.Close();
            Assert.Throws<InvalidOperationException>(() => Search.Query(new ItemQuery()));
        }
        finally
        {
            Catalog.Close();
            try { Directory.Delete(other, true); } catch (IOException) { }
        }
    }
}
