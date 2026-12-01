// XmpService tests: a temp SQLite catalog + the fake file system (owner: Dale). SDD 4.8, 4.11, 4.13; XMP-F-001.
using System.Xml.Linq;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;

namespace Reelkeeper.Catalog.Tests;

public class XmpTests : CatalogTestBase
{
    readonly FakeFileSystem Fs = new();
    XmpService Xmp => new(Store, Fs);
    static readonly DateTime When = new(2019, 3, 12, 11, 0, 0);
    static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    ClipId Video(string name, string folder = "Trips")
    {
        Fs.AddFile($@"E:\{folder}\{name}", 1000);
        return AddClip(folder, name, When);
    }

    void Tag(ClipId c)
    {
        var item = new[] { Item(c) };
        Store.SetTitle(item, "Sunrise & \"dunes\"");
        Store.SetCaption(item, "First light at Borrego");
        Store.SetRating(item, 4);
        Store.SetLabel(item, ColorLabel.Green);
        Store.SetFlag(item, Flag.Pick);
        var borrego = Store.GetOrCreateKeyword(Store.GetOrCreateKeyword(Store.GetOrCreateKeyword(null, "Places"), "California"), "Borrego");
        Store.AddKeyword(item, borrego, KeywordSource.User);
        Store.AddKeyword(item, Store.GetOrCreateKeyword(null, "sunrise"), KeywordSource.User);
        var m = Store.AddMoment(c, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
        Store.SetTitle([Store.ItemOfMoment(m)], "The sun appears");
        Store.SetRating([Store.ItemOfMoment(m)], 5);
        Store.AddKeyword([Store.ItemOfMoment(m)], borrego, KeywordSource.User);
    }

    [UnitFact("XMP-F-001")]
    public async Task WritesStandardPropertiesAncestorsHierarchyAndMoments()
    {
        var c = Video("IMG_0101.MOV");
        Tag(c);
        var report = await Xmp.WriteAsync([c], default);
        Assert.Equal((1, 0), (report.Done, report.Errors.Count));
        var path = @"e:\trips\img_0101.xmp";
        Assert.Equal([path], Fs.Writes);
        var x = XDocument.Parse(Fs.ReadAllTextIfExists(path)!);
        XNamespace dc = "http://purl.org/dc/elements/1.1/", lr = "http://ns.adobe.com/lightroom/1.0/",
                   xmp = "http://ns.adobe.com/xap/1.0/", dr = XmpService.ReelkeeperNs;
        Assert.Equal("Sunrise & \"dunes\"", x.Descendants(dc + "title").Single().Value);
        Assert.Equal(["Places", "California", "Borrego", "sunrise"],
                     x.Descendants(dc + "subject").Single().Descendants(Rdf + "li").Select(e => e.Value).ToArray());
        Assert.Contains("Places|California|Borrego", x.Descendants(lr + "hierarchicalSubject").Single().Descendants(Rdf + "li").Select(e => e.Value));
        Assert.Equal("4", x.Descendants(xmp + "Rating").Single().Value);
        Assert.Equal("Green", x.Descendants(xmp + "Label").Single().Value);
        Assert.Equal("pick", x.Descendants(dr + "Flag").First().Value);
        Assert.Equal("1000", x.Descendants(dr + "Start").Single().Value);
        Assert.Equal("The sun appears", x.Descendants(dr + "Title").Single().Value);
        Assert.Empty(x.Descendants(xmp + "CreateDate"));   // only for a user-corrected date
    }

    [UnitFact("XMP-F-001")]
    public void UsesTheLongNameWhenAnotherVideoSharesTheBaseName()
    {
        Video("clip.mp4");
        Fs.AddFile(@"E:\Trips\clip.mov", 10);
        Assert.Equal(@"E:\Trips\clip.mp4.xmp", Xmp.SidecarPathForWrite(@"E:\Trips\clip.mp4"));
        Assert.Equal(@"E:\Trips\alone.xmp", Xmp.SidecarPathForWrite(@"E:\Trips\alone.mp4"));
    }

    [UnitFact("XMP-F-001")]
    public async Task MergeKeepsOtherToolsPropertiesAndNeverOverwritesABrokenFile()
    {
        var c = Video("IMG_0102.MOV");
        Tag(c);
        const string adobe = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
             <rdf:Description rdf:about="" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/"
               xmlns:xmp="http://ns.adobe.com/xap/1.0/" photoshop:City="Borrego Springs" xmp:Rating="1">
              <xmp:CreatorTool>Some Editor</xmp:CreatorTool>
             </rdf:Description></rdf:RDF></x:xmpmeta>
            """;
        Fs.AddFile(@"E:\Trips\IMG_0102.xmp", System.Text.Encoding.UTF8.GetBytes(adobe));
        await Xmp.WriteAsync([c], default);
        var text = Fs.ReadAllTextIfExists(@"E:\Trips\IMG_0102.xmp")!;
        Assert.Contains("Borrego Springs", text);
        Assert.Contains("Some Editor", text);
        Assert.DoesNotContain("xmp:Rating=\"1\"", text);   // ours replaced theirs
        Assert.Contains(">4<", text);

        var d = Video("IMG_0103.MOV");
        Fs.AddFile(@"E:\Trips\IMG_0103.xmp", System.Text.Encoding.UTF8.GetBytes("<not xml"));
        Fs.Writes.Clear();
        var bad = await Xmp.WriteAsync([d], default);
        Assert.Equal(0, bad.Done);
        Assert.Contains("not valid XML", Assert.Single(bad.Errors).Reason);
        Assert.Empty(Fs.Writes);
    }

    [UnitFact("XMP-F-001")]
    public async Task ReadBackOnImportRestoresRecordsKeywordsMomentsAndAUserDate()
    {
        var c = Video("IMG_0104.MOV", "A");
        Tag(c);
        Store.SetCaptureTime([c], _ => CaptureTime.FromLocal(new DateTime(2019, 3, 13, 7, 30, 0), -420, CaptureSource.User));
        await Xmp.WriteAsync([c], default);
        var sidecar = Fs.ReadAllTextIfExists(@"E:\A\IMG_0104.xmp")!;

        // the same video and sidecar imported into a second folder of the catalog
        var copy = Video("IMG_0104.MOV", "B");
        Fs.AddFile(@"E:\B\IMG_0104.xmp", System.Text.Encoding.UTF8.GetBytes(sidecar));
        Xmp.ApplyOnImport(copy);
        var r = Store.GetItem(Item(copy))!;
        Assert.Equal(("Sunrise & \"dunes\"", "First light at Borrego", 4, ColorLabel.Green, Flag.Pick),
                     (r.Title, r.Caption, r.Rating, r.Label, r.Flag));
        Assert.Equal(Store.GetItem(Item(c))!.Keywords.Select(k => k.Value).Order(), r.Keywords.Select(k => k.Value).Order());   // same keyword ids, hierarchy kept
        var m = Assert.Single(Store.MomentsOf(copy));
        Assert.Equal((TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)), (m.Start, m.End));
        Assert.Equal(5, Store.GetItem(Store.ItemOfMoment(m.Id))!.Rating);
        var cap = Store.GetClip(copy)!.Captured;
        Assert.Equal((new DateTime(2019, 3, 13, 7, 30, 0), -420, CaptureSource.User), (cap.Local, cap.OffsetMinutes, cap.Source));

        Assert.Equal(1, (await Xmp.ReadAsync([copy], default)).Done);   // an explicit re-read adds no duplicate moment
        Assert.Single(Store.MomentsOf(copy));
    }

    [UnitFact("XMP-F-001")]
    public async Task FlatSubjectsFromOtherToolsBecomeTopLevelKeywordsAndANoSidecarClipIsUntouched()
    {
        var c = Video("GX010123.MP4");
        Fs.AddFile(@"E:\Trips\GX010123.xmp", System.Text.Encoding.UTF8.GetBytes("""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
             <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <dc:subject><rdf:Bag><rdf:li>surf</rdf:li><rdf:li>beach</rdf:li></rdf:Bag></dc:subject>
             </rdf:Description></rdf:RDF></x:xmpmeta>
            """));
        Assert.Equal(1, (await Xmp.ReadAsync([c], default)).Done);
        var names = Store.GetItem(Item(c))!.Keywords.Select(k => Store.GetKeyword(k)!).ToList();
        Assert.Equal(["beach", "surf"], names.Select(k => k.Name).Order());
        Assert.All(names, k => Assert.Null(k.ParentId));
        var bare = Video("bare.mp4");
        var none = await Xmp.ReadAsync([bare], default);
        Assert.Equal((0, 0), (none.Done, none.Errors.Count));   // no sidecar: neither done nor an error
    }

    [UnitFact("XMP-F-001")]
    public async Task ASidecarLockedByAnotherProgramIsReportedAndTheBatchCarriesOn()
    {
        var locked = Video("IMG_0201.MOV");
        var fine = Video("IMG_0202.MOV");
        var fs = new LockingFileSystem(Fs, @"E:\Trips\IMG_0201.xmp");
        var report = await new XmpService(Store, fs).WriteAsync([locked, fine], default);
        Assert.Equal(1, report.Done);
        var err = Assert.Single(report.Errors);
        Assert.Equal(@"E:\Trips\IMG_0201.xmp", err.Path);
        Assert.Contains("in use by another program", err.Reason);
        Assert.NotNull(Fs.ReadAllTextIfExists(@"E:\Trips\IMG_0202.xmp"));
    }

    // The fake file system, except that one sidecar is held open by "another program".
    sealed class LockingFileSystem(FakeFileSystem inner, string lockedPath) : Reelkeeper.Core.Abstractions.IFileSystem
    {
        public void WriteSidecar(string path, string text)
        {
            if (inner.Normalize(path) == inner.Normalize(lockedPath)) throw new UnauthorizedAccessException("Access to the path is denied.");
            inner.WriteSidecar(path, text);
        }
        public IEnumerable<FileEntry> EnumerateFiles(string root, Action<string, string>? onError = null) => inner.EnumerateFiles(root, onError);
        public FileEntry? GetFile(string path) => inner.GetFile(path);
        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public string? ReadAllTextIfExists(string path) => inner.ReadAllTextIfExists(path);
        public string Normalize(string path) => inner.Normalize(path);
        public FileLocation Locate(string path) => inner.Locate(path);
        public string? VolumeRoot(string volumeId) => inner.VolumeRoot(volumeId);
        public bool IsNetworkPath(string path) => inner.IsNetworkPath(path);
    }
}
