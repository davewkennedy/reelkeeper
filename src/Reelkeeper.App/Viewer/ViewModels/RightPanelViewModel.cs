// The right panel (META-F-003/004, ORG-F-001..005, SDD 4.12): the metadata
// and keyword panels for the selection. When a moment is active they edit
// the moment and say so; with several items they show mixed values and an
// edit applies to all (ORG-F-004). Owner: John Redcorn.
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Viewer.ViewModels;

public sealed record InfoRow(string Label, string Value);

public sealed partial class RightPanelViewModel : ObservableObject
{
    public RightPanelViewModel(MetadataPanelViewModel metadata, KeywordPanelViewModel keywords)
    { Metadata = metadata; Keywords = keywords; }
    public MetadataPanelViewModel Metadata { get; }
    public KeywordPanelViewModel Keywords { get; }
}

/// <summary>Which items an edit applies to: the whole selection when several are selected, else the active one
/// (the same rule as the shell's rating keys).</summary>
public sealed class EditTargets(IBrowseContext browse)
{
    public IReadOnlyList<ItemId> Items =>
        browse.Selection.Count > 1 ? browse.Selection
        : browse.Active is { } a ? [a]
        : browse.Selection;
    public IBrowseContext Browse => browse;
}

public sealed partial class MetadataPanelViewModel : ObservableObject
{
    readonly EditTargets _targets;
    readonly IItemReader _reader;
    readonly IOrganizeService _organize;
    readonly IClipService _clips;
    readonly IMomentService _moments;
    readonly IDialogService? _dialogs;
    bool _loading;

    public MetadataPanelViewModel(EditTargets targets, IItemReader reader, IOrganizeService organize, IClipService clips,
                                  IMomentService moments, IDialogService? dialogs = null, ICatalogEvents? events = null)
    {
        _targets = targets;
        _reader = reader;
        _organize = organize;
        _clips = clips;
        _moments = moments;
        _dialogs = dialogs;
        targets.Browse.Changed += (_, _) => Refresh();
        if (events is not null) events.Changed += _ => Post(Refresh);
        Refresh();
    }

    public Action<Action> Post { get; set; } = a => a();

    public ObservableCollection<InfoRow> Info { get; } = [];

    [ObservableProperty] string _heading = "Nothing selected";
    [ObservableProperty] bool _hasItems;
    [ObservableProperty] int _count;
    [ObservableProperty] string? _title;
    [ObservableProperty] string _titleHint = "";
    [ObservableProperty] string? _caption;
    [ObservableProperty] string _captionHint = "";
    [ObservableProperty] int? _rating;            // null = mixed
    [ObservableProperty] Flag? _flag;
    [ObservableProperty] ColorLabel? _label;
    [ObservableProperty] bool _canEditCaptureTime;
    [ObservableProperty] string _captureText = "";
    [ObservableProperty] string _offsetText = "";
    [ObservableProperty] string? _message;

    public string RatingText => Rating is { } r ? (r == 0 ? "No stars" : new string('★', r) + new string('☆', 5 - r)) : "Mixed";
    public string FlagText => Flag switch { null => "Mixed", Core.Model.Flag.Pick => "Pick", Core.Model.Flag.Reject => "Reject", _ => "None" };
    public string LabelText => Label switch { null => "Mixed", ColorLabel.None => "None", { } l => l.ToString() };
    partial void OnRatingChanged(int? value) => OnPropertyChanged(nameof(RatingText));
    partial void OnFlagChanged(Flag? value) => OnPropertyChanged(nameof(FlagText));
    partial void OnLabelChanged(ColorLabel? value) => OnPropertyChanged(nameof(LabelText));

    public void Refresh()
    {
        _loading = true;
        try { Load(); } finally { _loading = false; }
    }

    void Load()
    {
        var ids = _targets.Items;
        var recs = _reader.GetItems(ids);
        Count = recs.Count;
        HasItems = recs.Count > 0;
        Info.Clear();
        CanEditCaptureTime = false;
        if (recs.Count == 0) { Heading = "Nothing selected"; Title = Caption = null; Rating = 0; Flag = Core.Model.Flag.None; Label = ColorLabel.None; return; }

        Title = Same(recs, r => r.Title, out var tMixed);
        TitleHint = tMixed ? "Mixed: typing replaces all" : "Add a title";
        Caption = Same(recs, r => r.Caption, out var cMixed);
        CaptionHint = cMixed ? "Mixed: typing replaces all" : "Add a caption";
        Rating = recs.Select(r => r.Rating).Distinct().Count() == 1 ? recs[0].Rating : null;
        Flag = recs.Select(r => r.Flag).Distinct().Count() == 1 ? recs[0].Flag : null;
        Label = recs.Select(r => r.Label).Distinct().Count() == 1 ? recs[0].Label : null;

        if (recs.Count > 1) { Heading = $"{recs.Count} items: edits apply to all"; return; }
        var rec = recs[0];
        var clip = _clips.Get(rec.ClipId);
        if (clip is null) { Heading = "Item"; return; }
        if (rec.Kind == ItemKind.Moment && rec.MomentId is { } mid && _moments.Get(mid) is { } m)
        {
            Heading = $"Moment {TimeFormat.Short(m.Start, true)} – {TimeFormat.Short(m.End, true)} of {clip.FileName}";
            Info.Add(new("Moment length", TimeFormat.Short(m.Length, true)));
            if (m.OutOfRange) Info.Add(new("Note", "Beyond the end of the changed file"));
        }
        else
        {
            Heading = $"Clip: {clip.FileName}";
            CanEditCaptureTime = true;
        }
        AddClipInfo(clip);
        CaptureText = clip.Captured.Local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        OffsetText = clip.Captured.OffsetMinutes is { } off ? FormatOffset(off) : "";
    }

    void AddClipInfo(Clip c)
    {
        Info.Add(new("File", c.FileName));
        Info.Add(new("Folder", c.Folder));
        var cap = c.Captured.Local.ToString("ddd d MMM yyyy, HH:mm:ss", CultureInfo.CurrentCulture);
        if (c.Captured.OffsetMinutes is { } off) cap += $" (UTC{FormatOffset(off)})";
        Info.Add(new("Captured", cap));
        Info.Add(new("Date from", SourceText(c.Captured)));
        Info.Add(new("Duration", TimeFormat.Short(c.Duration, true)));
        Info.Add(new("Size", $"{c.Width} × {c.Height}, {c.Fps.ToString("0.##", CultureInfo.CurrentCulture)} fps"));
        Info.Add(new("Codec", c.Codec));
        Info.Add(new("File size", FileSize(c.FileSize)));
        if (c.CameraMake is not null || c.CameraModel is not null)
            Info.Add(new("Camera", string.Join(" ", new[] { c.CameraMake, c.CameraModel }.Where(s => !string.IsNullOrWhiteSpace(s)))));
        if (c.Gps is { } g)
            Info.Add(new("Location", $"{g.Latitude.ToString("0.00000", CultureInfo.InvariantCulture)}, {g.Longitude.ToString("0.00000", CultureInfo.InvariantCulture)}"));
        if (c.Status != ClipStatus.Ok) Info.Add(new("Status", c.Status.ToString()));
        Info.Add(new("Imported", c.ImportedAtUtc.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture)));
    }

    /// <summary>META-F-002: say where the date came from.</summary>
    public static string SourceText(CaptureTime t) => t.Source switch
    {
        CaptureSource.QuickTimeCreationDate => "camera (with time zone)",
        CaptureSource.CreationTime => t.Assumed ? "file creation time (zone assumed)" : "file creation time",
        CaptureSource.FileName => "the file name",
        CaptureSource.FileMtime => "the file's modified time (least reliable)",
        CaptureSource.User => "set by you",
        _ => t.Source.ToString(),
    };

    static string FormatOffset(int minutes)
    {
        var sign = minutes < 0 ? "-" : "+";
        var a = Math.Abs(minutes);
        return $"{sign}{a / 60:00}:{a % 60:00}";
    }

    static string FileSize(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0.0} MB" : $"{b / 1024.0:0} KB";

    static string? Same(IReadOnlyList<ItemRecord> recs, Func<ItemRecord, string?> f, out bool mixed)
    {
        var vals = recs.Select(r => f(r) ?? "").Distinct().ToList();
        mixed = vals.Count > 1;
        return mixed ? null : NullIfEmpty(vals[0]);
    }
    static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    async Task<bool> ConfirmBatch(int n)
    {
        if (n <= Limits.ConfirmThreshold || _dialogs is null) return true;
        return await _dialogs.ConfirmAsync("Change many items", $"Apply this change to {n} items? There is no undo.", "Apply");
    }

    async Task Apply(Action<IReadOnlyList<ItemId>> change)
    {
        var ids = _targets.Items;
        if (ids.Count == 0 || !await ConfirmBatch(ids.Count)) { Refresh(); return; }
        try { change(ids); Message = null; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Message = e.Message; }
        Refresh();
    }

    // Title and caption apply when the box loses focus or Enter is pressed (the view calls these).
    [RelayCommand] public Task CommitTitle() => _loading ? Task.CompletedTask : Apply(ids => _organize.SetTitle(ids, NullIfEmpty(Title)));
    [RelayCommand] public Task CommitCaption() => _loading ? Task.CompletedTask : Apply(ids => _organize.SetCaption(ids, NullIfEmpty(Caption)));
    /// <summary>From the panel buttons (CommandParameter is the text "0".."5").</summary>
    [RelayCommand] public Task SetRating(string stars) => int.TryParse(stars, out var n) ? SetStars(n) : Task.CompletedTask;
    public Task SetStars(int stars) => Apply(ids => _organize.SetRating(ids, Math.Clamp(stars, 0, ItemRecord.MaxRating)));
    [RelayCommand] public Task SetFlag(Flag flag) => Apply(ids => _organize.SetFlag(ids, flag));
    [RelayCommand] public Task SetLabel(ColorLabel label) => Apply(ids => _organize.SetLabel(ids, label));

    /// <summary>META-F-003: correct the capture time ("yyyy-MM-dd HH:mm[:ss]", optional offset "+02:00").</summary>
    [RelayCommand]
    public void ApplyCaptureTime()
    {
        if (!CanEditCaptureTime || _targets.Items is not [var id]) return;
        var clip = _clips.ClipOfItem(id);
        if (clip is null) return;
        if (!DateTime.TryParseExact(CaptureText.Trim(), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        { Message = "Use the form 2024-07-04 18:30:00."; return; }
        int? offset = null;
        var o = OffsetText.Trim();
        if (o.Length > 0)
        {
            var neg = o.StartsWith('-');
            if (!TimeSpan.TryParseExact(o.TrimStart('+', '-'), ["hh\\:mm", "h\\:mm", "hh", "h"], CultureInfo.InvariantCulture, out var ts) || ts > TimeSpan.FromHours(14))
            { Message = "Offset like +02:00 or -07:00, or leave it empty."; return; }
            offset = (int)ts.TotalMinutes * (neg ? -1 : 1);
        }
        try { _clips.SetCaptureTime(clip.Id, local, offset); Message = "Capture time changed."; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Message = e.Message; }
        Refresh();
    }
}

public sealed record KeywordRow(KeywordId Id, string FullPath, string CountText, bool OnAll);

public sealed partial class KeywordPanelViewModel : ObservableObject
{
    readonly EditTargets _targets;
    readonly IItemReader _reader;
    readonly IOrganizeService _organize;
    readonly IDialogService? _dialogs;

    public KeywordPanelViewModel(EditTargets targets, IItemReader reader, IOrganizeService organize,
                                 IDialogService? dialogs = null, ICatalogEvents? events = null)
    {
        _targets = targets;
        _reader = reader;
        _organize = organize;
        _dialogs = dialogs;
        targets.Browse.Changed += (_, _) => Refresh();
        if (events is not null) events.Changed += _ => Post(Refresh);
        Refresh();
    }

    public Action<Action> Post { get; set; } = a => a();
    public ObservableCollection<KeywordRow> Keywords { get; } = [];
    public ObservableCollection<KeywordInfo> Suggestions { get; } = [];
    [ObservableProperty] string _newKeyword = "";
    [ObservableProperty] bool _hasSuggestions;
    [ObservableProperty] bool _hasItems;
    [ObservableProperty] string? _message;

    public void Refresh()
    {
        var ids = _targets.Items;
        HasItems = ids.Count > 0;
        Keywords.Clear();
        Suggestions.Clear();
        HasSuggestions = false;
        if (ids.Count == 0) return;
        foreach (var k in _reader.KeywordsOf(ids))
            Keywords.Add(new KeywordRow(k.Id, k.FullPath, ids.Count > 1 ? $"{k.ItemCount} of {ids.Count}" : "", k.ItemCount == ids.Count));
        try { foreach (var s in _organize.Suggest(ids)) Suggestions.Add(s); }
        catch (InvalidOperationException) { }
        HasSuggestions = Suggestions.Count > 0;
    }

    async Task<bool> ConfirmBatch(int n)
        => n <= Limits.ConfirmThreshold || _dialogs is null
           || await _dialogs.ConfirmAsync("Change many items", $"Apply this keyword change to {n} items? There is no undo.", "Apply");

    /// <summary>Adds a typed keyword path ("Places > California > Borrego", created as needed) to the selection.</summary>
    [RelayCommand]
    public async Task Add()
    {
        var path = NewKeyword.Trim();
        var ids = _targets.Items;
        if (path.Length == 0 || ids.Count == 0) return;
        if (Keyword.ParsePath(path).Count == 0) { Message = "Type a keyword, e.g. Places > California > Borrego."; return; }
        if (!await ConfirmBatch(ids.Count)) return;
        try { _organize.AddKeyword(ids, path); NewKeyword = ""; Message = null; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Message = e.Message; }
        Refresh();
    }

    [RelayCommand]
    public async Task AddSuggestion(KeywordInfo? k)
    {
        var ids = _targets.Items;
        if (k is null || ids.Count == 0 || !await ConfirmBatch(ids.Count)) return;
        _organize.AddKeyword(ids, k.Id);
        Refresh();
    }

    [RelayCommand]
    public async Task Remove(KeywordRow? row)
    {
        var ids = _targets.Items;
        if (row is null || ids.Count == 0 || !await ConfirmBatch(ids.Count)) return;
        _organize.RemoveKeyword(ids, row.Id);
        Refresh();
    }
}
