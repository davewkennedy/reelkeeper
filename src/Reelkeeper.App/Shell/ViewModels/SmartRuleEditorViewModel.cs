using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.Core.Model;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>A value shown in a combo box: Value goes into the rule, Label is what the user reads.</summary>
public sealed record Pick(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record FieldChoice(RuleField Field, string Label)
{
    public override string ToString() => Label;
}

public sealed record OpChoice(RuleOp Op, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row of the editor: [field] [operator] [value]. The operators and value editor depend on the field.</summary>
public sealed partial class RuleRowViewModel : ObservableObject
{
    public static readonly IReadOnlyList<FieldChoice> Fields = new FieldChoice[]
    {
        new(RuleField.Rating, "Rating"), new(RuleField.Flag, "Flag"), new(RuleField.Label, "Color label"), new(RuleField.Keyword, "Keyword"),
        new(RuleField.CapturedDate, "Capture date"), new(RuleField.Trip, "Trip"), new(RuleField.Folder, "Folder"),
        new(RuleField.Duration, "Duration"), new(RuleField.Camera, "Camera"),
    };

    private readonly IReadOnlyList<Pick> _trips;

    public RuleRowViewModel(IReadOnlyList<Pick> trips, RuleField field = RuleField.Rating)
    {
        _trips = trips;
        _field = Fields.First(f => f.Field == field);
        LoadField();
    }

    public Action<RuleRowViewModel>? Remove { get; set; }

    [ObservableProperty] private FieldChoice _field;
    [ObservableProperty] private OpChoice? _op;
    [ObservableProperty] private Pick? _choice;
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _value2 = "";

    public IReadOnlyList<OpChoice> Ops { get; private set; } = [];
    public IReadOnlyList<Pick> Choices { get; private set; } = [];
    public bool HasChoices => Choices.Count > 0;
    public bool HasText => !HasChoices && Op?.Op is not (RuleOp.IsSet or RuleOp.IsNotSet);
    public bool HasSecond => Op?.Op == RuleOp.Between;
    public string Hint => Field.Field switch
    {
        RuleField.CapturedDate => "yyyy-mm-dd", RuleField.Duration => "seconds", RuleField.Keyword => "Places > California",
        RuleField.Folder => "folder path", RuleField.Camera => "make or model", _ => "",
    };

    partial void OnFieldChanged(FieldChoice value) { LoadField(); OnPropertyChanged(nameof(Ops)); OnPropertyChanged(nameof(Choices)); NotifyShape(); }
    partial void OnOpChanged(OpChoice? value) => NotifyShape();

    private void NotifyShape()
    {
        OnPropertyChanged(nameof(HasChoices)); OnPropertyChanged(nameof(HasText)); OnPropertyChanged(nameof(HasSecond)); OnPropertyChanged(nameof(Hint));
    }

    private static OpChoice O(RuleOp op, string label) => new(op, label);

    private void LoadField()
    {
        Ops = Field.Field switch
        {
            RuleField.Rating => [O(RuleOp.AtLeast, "is at least"), O(RuleOp.Equals, "is"), O(RuleOp.AtMost, "is at most")],
            RuleField.Flag or RuleField.Label or RuleField.Trip => [O(RuleOp.Equals, "is"), O(RuleOp.NotEquals, "is not")],
            RuleField.Keyword => [O(RuleOp.Equals, "has"), O(RuleOp.NotEquals, "does not have")],
            RuleField.CapturedDate => [O(RuleOp.AtLeast, "is on or after"), O(RuleOp.AtMost, "is on or before"), O(RuleOp.Between, "is between"), O(RuleOp.Equals, "is on")],
            RuleField.Folder => [O(RuleOp.Equals, "is in")],
            RuleField.Duration => [O(RuleOp.AtLeast, "is at least"), O(RuleOp.AtMost, "is at most"), O(RuleOp.Between, "is between")],
            RuleField.Camera => [O(RuleOp.Contains, "contains"), O(RuleOp.Equals, "is"), O(RuleOp.IsSet, "is known"), O(RuleOp.IsNotSet, "is unknown")],
            _ => [O(RuleOp.Equals, "is")],
        };
        Choices = Field.Field switch
        {
            RuleField.Rating => Enumerable.Range(0, 6).Select(i => new Pick(i.ToString(), i == 0 ? "no stars" : new string('★', i))).ToList(),
            RuleField.Flag => [new Pick("Pick", "Pick"), new Pick("Reject", "Reject"), new Pick("None", "Unflagged")],
            RuleField.Label => [new Pick("Red", "Red"), new Pick("Yellow", "Yellow"), new Pick("Green", "Green"), new Pick("Blue", "Blue"), new Pick("Purple", "Purple"), new Pick("None", "No label")],
            RuleField.Trip => _trips,
            _ => [],
        };
        Op = Ops[0]; Choice = Choices.Count > 0 ? Choices[Math.Min(Field.Field == RuleField.Rating ? 3 : 0, Choices.Count - 1)] : null;
        Value = ""; Value2 = "";
    }

    /// <summary>The rule for this row, or the reason it can't be built.</summary>
    public (SmartRule? Rule, string? Error) Build(Func<string, KeywordId?> findKeyword)
    {
        var f = Field.Field; var op = Op!.Op;
        string? v = HasChoices ? Choice?.Value : Value.Trim(); var v2 = Value2.Trim();
        if (op is RuleOp.IsSet or RuleOp.IsNotSet) return (new RuleCondition(f, op), null);
        if (string.IsNullOrEmpty(v)) return (null, $"{Field.Label}: enter a value.");
        switch (f)
        {
            case RuleField.CapturedDate:
                if (!DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return (null, "Capture date: use yyyy-mm-dd, like 2024-03-12.");
                if (op == RuleOp.Between && !DateOnly.TryParseExact(v2, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return (null, "Capture date: the second date needs yyyy-mm-dd too.");
                break;
            case RuleField.Duration:
                if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return (null, "Duration: enter seconds, like 90.");
                if (op == RuleOp.Between && !double.TryParse(v2, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return (null, "Duration: the second value needs seconds too.");
                break;
            case RuleField.Keyword:
                if (findKeyword(v) is not { } id) return (null, $"Keyword \"{v}\" doesn't exist yet. Add it to a clip first.");
                v = id.Value.ToString();
                break;
        }
        return (new RuleCondition(f, op, v, op == RuleOp.Between ? v2 : null), null);
    }

    /// <summary>Loads an existing condition into this row (keyword ids are shown by path through <paramref name="keywordPath"/>).</summary>
    public void Load(RuleCondition c, Func<long, string?> keywordPath)
    {
        Field = Fields.FirstOrDefault(x => x.Field == c.Field) ?? Fields[0];
        Op = Ops.FirstOrDefault(x => x.Op == c.Op) ?? Ops[0];
        if (HasChoices) Choice = Choices.FirstOrDefault(x => x.Value == c.Value) ?? Choices[0];
        else Value = c.Field == RuleField.Keyword && long.TryParse(c.Value, out var id) ? keywordPath(id) ?? c.Value ?? "" : c.Value ?? "";
        Value2 = c.Value2 ?? "";
    }

    [RelayCommand] private void RemoveMe() => Remove?.Invoke(this);
}

/// <summary>The smart-collection editor (COL-F-003): a name, "match all | any of the following", and rule rows.</summary>
public sealed partial class SmartRuleEditorViewModel : ObservableObject
{
    private readonly IReadOnlyList<Pick> _trips;
    private readonly Func<string, KeywordId?> _findKeyword;
    private readonly Func<SmartRule, int>? _count;
    private readonly Avalonia.Threading.DispatcherTimer _timer;
    private int _countRun;

    public SmartRuleEditorViewModel(IEnumerable<TripSummary> trips, Func<string, KeywordId?> findKeyword, Func<long, string?> keywordPath, Func<SmartRule, int>? count = null,
                                    string name = "", SmartRule? existing = null, string? problem = null)
    {
        _trips = trips.Where(t => t.Status != TripStatus.Dismissed).Select(t => new Pick(t.Id.Value.ToString(), t.Name)).ToList();
        _findKeyword = findKeyword; _count = count;
        _timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _timer.Tick += (_, _) => { _timer.Stop(); Recount(); };
        _name = name; IsNew = existing is null && problem is null;
        if (existing is RuleGroup g)
        {
            MatchAll = g.Match == RuleMatch.All;
            foreach (var r in g.Rules.OfType<RuleCondition>()) { var row = NewRow(); row.Load(r, keywordPath); }
            if (g.Rules.Any(r => r is not RuleCondition)) Error = "This rule has nested groups, which this editor can't show; saving will keep only the simple rows.";
        }
        else if (existing is RuleCondition c) { NewRow().Load(c, keywordPath); }
        if (Rows.Count == 0) NewRow();
        if (problem != null) Error = $"The saved rule could not be read: {problem.TrimEnd('.', ' ')}. Build it again below and save.";
        Rows.CollectionChanged += (_, _) => Later();
        Later();
    }

    public bool IsNew { get; }
    public string Heading => IsNew ? "New smart collection" : "Edit smart collection";
    public ObservableCollection<RuleRowViewModel> Rows { get; } = new();
    public Action? Close { get; set; }
    public SmartRule? ResultRule { get; private set; }
    public string? ResultName { get; private set; }

    [ObservableProperty] private string _name;
    [ObservableProperty] private bool _matchAll = true;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _countText = "";

    partial void OnMatchAllChanged(bool value) => Later();
    private void Later() { if (_count is null) { CountText = "The number of matches shows in the left panel once you save."; return; } _timer.Stop(); _timer.Start(); }

    private async void Recount()
    {
        var rules = new List<SmartRule>();
        foreach (var row in Rows) { var (r, _) = row.Build(_findKeyword); if (r is null) { CountText = "Fill in every rule to see how many items match."; return; } rules.Add(r); }
        var rule = new RuleGroup(MatchAll ? RuleMatch.All : RuleMatch.Any, rules); var run = ++_countRun;
        try { var n = await Task.Run(() => _count!(rule)); if (run == _countRun) CountText = $"{n:N0} item{(n == 1 ? "" : "s")} match right now."; }
        catch (Exception ex) { if (run == _countRun) CountText = ex.Message; }
    }

    private RuleRowViewModel NewRow()
    {
        var row = new RuleRowViewModel(_trips) { Remove = r => { if (Rows.Count > 1) Rows.Remove(r); } };
        row.PropertyChanged += (_, _) => Later();
        Rows.Add(row);
        return row;
    }

    [RelayCommand] private void AddRow() => NewRow();

    [RelayCommand]
    private void Save()
    {
        Error = "";
        if (string.IsNullOrWhiteSpace(Name)) { Error = "Give the collection a name."; return; }
        var rules = new List<SmartRule>();
        foreach (var row in Rows)
        {
            var (rule, err) = row.Build(_findKeyword);
            if (rule is null) { Error = err ?? "A rule is incomplete."; return; }
            rules.Add(rule);
        }
        ResultRule = new RuleGroup(MatchAll ? RuleMatch.All : RuleMatch.Any, rules);
        ResultName = Name.Trim();
        Close?.Invoke();
    }

    [RelayCommand] private void Cancel() => Close?.Invoke();
}
