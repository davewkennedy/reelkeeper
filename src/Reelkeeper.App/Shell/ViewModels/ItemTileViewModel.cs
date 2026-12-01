using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>One cell of the grid. The summary is null until its page has loaded (a placeholder is drawn).</summary>
public sealed partial class ItemTileViewModel : ObservableObject
{
    public int Index { get; }
    public ItemTileViewModel(int index) => Index = index;

    [ObservableProperty] private ItemSummary? _summary;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private Bitmap? _thumbnail;

    public bool IsMoment => Summary?.Kind == ItemKind.Moment;
    partial void OnSummaryChanged(ItemSummary? value) => OnPropertyChanged(nameof(IsMoment));
}
