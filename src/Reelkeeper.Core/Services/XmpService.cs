// Project Reelkeeper: XMP sidecars (owner: Dale). SDD 4.8, 4.11, 4.13; XMP-F-001.
// - Name: "<name>.xmp" (extension replaced, Adobe interop), or "<name>.<ext>.xmp" when another video in the
//   folder shares the base name. Reading tries "<name>.<ext>.xmp" first, then "<name>.xmp" if unambiguous.
// - Written only on request, atomically (IFileSystem.WriteSidecar: temp + replace), and MERGED: Reelkeeper's
//   properties are replaced, every other namespace and property is kept. An existing sidecar that isn't
//   valid XML is never overwritten (the clip is reported as not written).
// - Properties: dc:title, dc:description (x-default), dc:subject (flat names, ancestors included),
//   lr:hierarchicalSubject ("Places|California|Borrego"), xmp:Rating 0-5, xmp:Label (Lightroom names),
//   reelkeeper:Flag (pick/reject), xmp:CreateDate only for a user-corrected date (reelkeeper:DateSource=user),
//   reelkeeper:Moments (a Seq of start/end ms with their own records).
// - Read: on import for NEW clips; for known clips only on an explicit "Read metadata from files".
//   Values present in the sidecar replace the catalog's; keywords are added, never removed.
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

public sealed class XmpService(ICatalogStore store, IFileSystem fs) : IXmpService
{
    public const string ReelkeeperNs = "https://ns.reelkeeper.invalid/1.0/";
    static readonly XNamespace X = "adobe:ns:meta/", Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#",
        Dc = "http://purl.org/dc/elements/1.1/", Xmp = "http://ns.adobe.com/xap/1.0/",
        Lr = "http://ns.adobe.com/lightroom/1.0/", Dr = ReelkeeperNs, XmlNs = XNamespace.Xml;
    static readonly XName[] Ours =
    [
        Dc + "title", Dc + "description", Dc + "subject", Lr + "hierarchicalSubject", Xmp + "Rating", Xmp + "Label",
    ];
    static readonly string[] VideoExtensions =
        [".mp4", ".mov", ".m4v", ".mkv", ".avi", ".mts", ".m2ts", ".3gp", ".wmv", ".webm", ".mpg", ".mpeg", ".lrv"];

    // ---------------------------------------------------------------- write
    public Task<XmpReport> WriteAsync(IReadOnlyCollection<ClipId> clips, CancellationToken cancellationToken)
    {
        int written = 0;
        var errors = new List<ImportError>();
        foreach (var id in clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clip = store.GetClip(id);
            if (clip == null) continue;
            // Any failure is that clip's only: the old sidecar stays intact (the write is temp + replace), the reason
            // is reported, and the batch carries on.
            string? error;
            try { error = Write(clip); }
            catch (UnauthorizedAccessException) { error = "sidecar is read-only or in use by another program; not written"; }
            catch (IOException e) { error = "sidecar not written: " + e.Message; }
            if (error == null) written++;
            else errors.Add(new ImportError(SidecarPathForWrite(clip.Path), error));
        }
        return Task.FromResult(new XmpReport(written, errors));
    }

    // null = written; else why not
    string? Write(Clip clip)
    {
        var path = SidecarPathForWrite(clip.Path);
        XDocument doc;
        var existing = fs.ReadAllTextIfExists(path);
        if (existing != null)
        {
            try { doc = XDocument.Parse(existing, LoadOptions.PreserveWhitespace); }
            catch (XmlException) { return "existing sidecar is not valid XML; left as it is"; }   // someone else's file
            if (doc.Root?.Descendants(Rdf + "RDF").FirstOrDefault() == null && doc.Root?.Name != Rdf + "RDF")
                return "existing sidecar has no XMP (rdf:RDF); left as it is";
        }
        else doc = NewDocument();
        var rdf = doc.Root!.Name == Rdf + "RDF" ? doc.Root : doc.Root.Descendants(Rdf + "RDF").First();
        // remove our properties wherever they are (element or attribute form), in every Description
        foreach (var d in rdf.Elements(Rdf + "Description"))
        {
            foreach (var n in Ours) { d.Elements(n).Remove(); d.Attributes(n).Remove(); }
            d.Elements().Where(e => e.Name.Namespace == Dr).Remove();
            d.Attributes().Where(a => a.Name.Namespace == Dr).Remove();
            if (clip.Captured.Source == CaptureSource.User) { d.Elements(Xmp + "CreateDate").Remove(); d.Attributes(Xmp + "CreateDate").Remove(); }
        }
        var desc = rdf.Elements(Rdf + "Description").FirstOrDefault();
        if (desc == null) { desc = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", "")); rdf.Add(desc); }
        EnsureNs(doc.Root!, desc);

        var item = store.GetItem(store.ItemOfClip(clip.Id))!;
        AddRecords(desc, item, topLevel: true);
        if (clip.Captured.Source == CaptureSource.User)
        {
            desc.Add(new XElement(Xmp + "CreateDate", FormatDate(clip.Captured)));
            desc.Add(new XElement(Dr + "DateSource", "user"));
        }
        var moments = store.MomentsOf(clip.Id);
        if (moments.Count > 0)
        {
            var seq = new XElement(Rdf + "Seq");
            foreach (var m in moments)
            {
                var li = new XElement(Rdf + "li", new XAttribute(Rdf + "parseType", "Resource"),
                    new XElement(Dr + "Start", (long)m.Start.TotalMilliseconds),
                    new XElement(Dr + "End", (long)m.End.TotalMilliseconds));
                AddRecords(li, store.GetItem(store.ItemOfMoment(m.Id))!, topLevel: false);
                seq.Add(li);
            }
            desc.Add(new XElement(Dr + "Moments", seq));
        }
        fs.WriteSidecar(path, Serialize(doc));
        return null;
    }

    // Clip records use the standard names; a moment's live in the reelkeeper namespace.
    void AddRecords(XElement into, ItemRecord item, bool topLevel)
    {
        var paths = item.Keywords.Distinct().Select(KeywordPath).Where(p => p.Count > 0).ToList();
        if (topLevel)
        {
            if (!string.IsNullOrEmpty(item.Title)) into.Add(new XElement(Dc + "title", Alt(item.Title)));
            if (!string.IsNullOrEmpty(item.Caption)) into.Add(new XElement(Dc + "description", Alt(item.Caption)));
            if (paths.Count > 0)
            {
                var flat = paths.SelectMany(p => p).Distinct(StringComparer.Ordinal).ToList();   // ancestors included
                into.Add(new XElement(Dc + "subject", Bag(flat)));
                into.Add(new XElement(Lr + "hierarchicalSubject", Bag(paths.Select(p => string.Join("|", p)).Distinct())));
            }
            into.Add(new XElement(Xmp + "Rating", item.Rating));
            if (item.Label != ColorLabel.None) into.Add(new XElement(Xmp + "Label", item.Label.ToString()));
            if (item.Flag != Flag.None) into.Add(new XElement(Dr + "Flag", item.Flag == Flag.Pick ? "pick" : "reject"));
        }
        else
        {
            if (!string.IsNullOrEmpty(item.Title)) into.Add(new XElement(Dr + "Title", item.Title));
            if (!string.IsNullOrEmpty(item.Caption)) into.Add(new XElement(Dr + "Caption", item.Caption));
            if (item.Rating != 0) into.Add(new XElement(Dr + "Rating", item.Rating));
            if (item.Label != ColorLabel.None) into.Add(new XElement(Dr + "Label", item.Label.ToString()));
            if (item.Flag != Flag.None) into.Add(new XElement(Dr + "Flag", item.Flag == Flag.Pick ? "pick" : "reject"));
            if (paths.Count > 0) into.Add(new XElement(Dr + "Keywords", Bag(paths.Select(p => string.Join("|", p)))));
        }
    }

    List<string> KeywordPath(KeywordId id)
    {
        var names = new List<string>();
        for (KeywordId? k = id; k is { } cur && names.Count < 64;)
        {
            var kw = store.GetKeyword(cur);
            if (kw == null) break;
            names.Insert(0, kw.Name);
            k = kw.ParentId;
        }
        return names;
    }

    // ---------------------------------------------------------------- read
    public Task<XmpReport> ReadAsync(IReadOnlyCollection<ClipId> clips, CancellationToken cancellationToken)
    {
        int read = 0;
        var errors = new List<ImportError>();
        foreach (var id in clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (bool done, string? path, string? error) r;
            try { r = Apply(id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                r = (false, store.GetClip(id)?.Path + ".xmp", "sidecar could not be read: " + e.Message);
            }
            if (r.done) read++;
            else if (r.error != null) errors.Add(new ImportError(r.path ?? "", r.error));
        }
        return Task.FromResult(new XmpReport(read, errors));
    }

    // The importer swallows IO and XML problems so a bad sidecar never fails an import (Bill); this returns
    // quietly for a bad sidecar and only lets IOException through.
    public void ApplyOnImport(ClipId clip) => Apply(clip);

    // (done, the sidecar's path, why not); no sidecar = (false, null, null): neither done nor an error.
    (bool, string?, string?) Apply(ClipId id)
    {
        var clip = store.GetClip(id);
        if (clip == null) return (false, null, null);
        string? sidecar = null, text = null;
        foreach (var p in SidecarPathsForRead(clip.Path))
            if (fs.ReadAllTextIfExists(p) is { } t) { sidecar = p; text = t; break; }
        if (text == null) return (false, null, null);
        XDocument doc;
        try { doc = XDocument.Parse(text); }
        catch (XmlException) { return (false, sidecar, "sidecar is not valid XML; nothing read"); }
        var descs = doc.Descendants(Rdf + "Description").ToList();
        if (descs.Count == 0) return (false, sidecar, "sidecar has no XMP description; nothing read");
        using var tx = store.Begin();
        var item = new[] { store.ItemOfClip(id) };
        var r = new Props(descs);
        if (r.Text(Dc + "title") is { } title) store.SetTitle(item, title);
        if (r.Text(Dc + "description") is { } caption) store.SetCaption(item, caption);
        if (r.Int(Xmp + "Rating") is { } rating) store.SetRating(item, Math.Clamp(rating, 0, ItemRecord.MaxRating));
        if (r.Text(Xmp + "Label") is { } label && Enum.TryParse<ColorLabel>(label, true, out var l)) store.SetLabel(item, l);
        if (r.Text(Dr + "Flag") is { } flag) store.SetFlag(item, flag == "pick" ? Flag.Pick : flag == "reject" ? Flag.Reject : Flag.None);
        var hier = r.List(Lr + "hierarchicalSubject");
        foreach (var path in hier.Count > 0 ? hier.Select(h => h.Split('|')) : r.List(Dc + "subject").Select(s => new[] { s }))
            AddKeywordPath(item, path);
        if (r.Text(Dr + "DateSource") == "user" && r.Text(Xmp + "CreateDate") is { } cd && ParseDate(cd) is { } when)
            store.SetCaptureTime([id], _ => when);
        foreach (var li in descs.SelectMany(d => d.Elements(Dr + "Moments")).SelectMany(m => m.Descendants(Rdf + "li")))
            AddMoment(clip, li);
        tx.Commit();
        return (true, sidecar, null);
    }

    void AddKeywordPath(IReadOnlyCollection<ItemId> items, IEnumerable<string> path)
    {
        KeywordId? parent = null;
        foreach (var name in path.Select(p => p.Trim()).Where(p => p.Length > 0)) parent = store.GetOrCreateKeyword(parent, name);
        if (parent is { } k) store.AddKeyword(items, k, KeywordSource.User);
    }

    void AddMoment(Clip clip, XElement li)
    {
        var p = new Props([li]);
        if (p.Long(Dr + "Start") is not { } s || p.Long(Dr + "End") is not { } e) return;
        TimeSpan start = TimeSpan.FromMilliseconds(s), end = TimeSpan.FromMilliseconds(e);
        if (Moment.Validate(start, end, clip.Duration) != null) return;
        if (store.MomentsOf(clip.Id).Any(m => m.Start == start && m.End == end)) return;   // already there
        var item = new[] { store.ItemOfMoment(store.AddMoment(clip.Id, start, end)) };
        if (p.Text(Dr + "Title") is { } t) store.SetTitle(item, t);
        if (p.Text(Dr + "Caption") is { } c) store.SetCaption(item, c);
        if (p.Int(Dr + "Rating") is { } r) store.SetRating(item, Math.Clamp(r, 0, ItemRecord.MaxRating));
        if (p.Text(Dr + "Label") is { } l && Enum.TryParse<ColorLabel>(l, true, out var lab)) store.SetLabel(item, lab);
        if (p.Text(Dr + "Flag") is { } f) store.SetFlag(item, f == "pick" ? Flag.Pick : f == "reject" ? Flag.Reject : Flag.None);
        foreach (var k in p.List(Dr + "Keywords")) AddKeywordPath(item, k.Split('|'));
    }

    // Property values in element or attribute form, simple, Alt or Bag/Seq.
    sealed class Props(IReadOnlyList<XElement> descs)
    {
        public string? Text(XName n)
        {
            foreach (var d in descs)
            {
                if (d.Attribute(n) is { } a) return a.Value;
                if (d.Element(n) is { } e)
                {
                    var lis = e.Descendants(Rdf + "li").ToList();
                    if (lis.Count == 0) return e.Value;
                    return (lis.FirstOrDefault(li => (string?)li.Attribute(XmlNs + "lang") == "x-default") ?? lis[0]).Value;
                }
            }
            return null;
        }
        public List<string> List(XName n)
        {
            foreach (var d in descs)
            {
                if (d.Element(n) is { } e) return e.Descendants(Rdf + "li").Select(li => li.Value).Where(v => v.Length > 0).ToList();
                if (d.Attribute(n) is { } a) return [a.Value];
            }
            return [];
        }
        public int? Int(XName n) => int.TryParse(Text(n), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        public long? Long(XName n) => long.TryParse(Text(n), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    // ---------------------------------------------------------------- names and XML helpers
    /// <summary>"clip.xmp", or "clip.mp4.xmp" when another video in the folder has the same base name.</summary>
    public string SidecarPathForWrite(string videoPath)
    {
        var dir = Path.GetDirectoryName(videoPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        var ext = Path.GetExtension(videoPath);
        bool shared = VideoExtensions.Any(e => !e.Equals(ext, StringComparison.OrdinalIgnoreCase) &&
                                               fs.FileExists(Path.Combine(dir, stem + e)));
        return shared ? videoPath + ".xmp" : Path.Combine(dir, stem + ".xmp");
    }

    IEnumerable<string> SidecarPathsForRead(string videoPath)
    {
        yield return videoPath + ".xmp";
        var plain = Path.Combine(Path.GetDirectoryName(videoPath) ?? "", Path.GetFileNameWithoutExtension(videoPath) + ".xmp");
        if (SidecarPathForWrite(videoPath) == plain) yield return plain;   // only when no sibling shares the name
    }

    static XDocument NewDocument() =>
        new(new XElement(X + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", X.NamespaceName),
            new XAttribute(X + "xmptk", "Reelkeeper"),
            new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf.NamespaceName),
                new XElement(Rdf + "Description", new XAttribute(Rdf + "about", "")))));

    static void EnsureNs(XElement root, XElement desc)
    {
        foreach (var (prefix, ns) in new[] { ("dc", Dc), ("xmp", Xmp), ("lr", Lr), ("reelkeeper", Dr) })
            if (desc.GetPrefixOfNamespace(ns) == null)
                desc.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
        _ = root;
    }

    static XElement Alt(string text) =>
        new(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XmlNs + "lang", "x-default"), text));
    static XElement Bag(IEnumerable<string> items) => new(Rdf + "Bag", items.Select(i => new XElement(Rdf + "li", i)));

    static string FormatDate(CaptureTime c)
    {
        var s = c.Local.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        if (c.OffsetMinutes is not { } off) return s;
        var t = TimeSpan.FromMinutes(Math.Abs(off));
        return s + (off < 0 ? "-" : "+") + t.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }

    static CaptureTime? ParseDate(string s)
    {
        if (DateTimeOffset.TryParseExact(s, ["yyyy-MM-ddTHH:mm:sszzz", "yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
            return CaptureTime.FromLocal(dto.DateTime, (int)dto.Offset.TotalMinutes, CaptureSource.User);
        if (DateTime.TryParseExact(s, ["yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
            return CaptureTime.FromLocal(dt, null, CaptureSource.User);
        return null;
    }

    static string Serialize(XDocument doc)
    {
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true, IndentChars = " ",
                                               NewLineChars = "\n", Encoding = new System.Text.UTF8Encoding(false) };
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using (var w = XmlWriter.Create(sw, settings)) doc.Save(w);
        return sw + "\n";
    }
}
