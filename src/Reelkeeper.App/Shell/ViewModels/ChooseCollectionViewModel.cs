using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.Core.Model;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>"Add to collection": pick a hand-picked collection, or name a new one (COL-F-002).</summary>
public sealed partial class ChooseCollectionViewModel : ObservableObject
{
    public ChooseCollectionViewModel(IEnumerable<CollectionSummary> collections, int itemCount)
    {
        Collections = collections.Where(c => c.Kind == CollectionKind.Manual).ToList();
        ItemCount = itemCount;
        _selected = Collections.FirstOrDefault();
    }

    public IReadOnlyList<CollectionSummary> Collections { get; }
    public int ItemCount { get; }
    public bool HasCollections => Collections.Count > 0;
    public string Heading => $"Add {ItemCount:N0} item{(ItemCount == 1 ? "" : "s")} to a collection";
    public Action? Close { get; set; }

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AddCommand))] private CollectionSummary? _selected;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AddCommand))] private string _newName = "";

    /// <summary>Set when the user pressed Add: an existing collection, or a new name to create.</summary>
    public CollectionId? ResultId { get; private set; }
    public string? ResultNewName { get; private set; }

    partial void OnNewNameChanged(string value) { if (!string.IsNullOrWhiteSpace(value)) Selected = null; }
    partial void OnSelectedChanged(CollectionSummary? value) { if (value != null) NewName = ""; }

    private bool CanAdd() => Selected != null || !string.IsNullOrWhiteSpace(NewName);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        if (Selected is { } s) ResultId = s.Id; else ResultNewName = NewName.Trim();
        Close?.Invoke();
    }

    [RelayCommand] private void Cancel() => Close?.Invoke();
}
