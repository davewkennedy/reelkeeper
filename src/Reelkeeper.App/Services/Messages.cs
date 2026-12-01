using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Services;

// Messages on CommunityToolkit.Mvvm's WeakReferenceMessenger.Default (owner: Bobby; the Shell and the Viewer share them).

/// <summary>A clip's items changed (e.g. a moment was saved or deleted): the grid re-queries, keeping selection and scroll.</summary>
public sealed record ItemsChanged(ClipId ClipId);

/// <summary>The selection changed. Active is the item the panels edit (it may be a moment).</summary>
public sealed record SelectionChanged(IReadOnlyList<ItemId> Selection, ItemId? Active);

/// <summary>The active item changed (also sent when the viewer calls SetActive).</summary>
public sealed record ActiveItemChanged(ItemId? Active);

/// <summary>Sent AFTER the centre slot switched to the viewer: load this item, seek to StartAt (a moment's start) and play.</summary>
public sealed record OpenViewerRequested(ItemId Item, TimeSpan? StartAt);

/// <summary>A short notice for the status strip below the centre slot (never drawn over the video).</summary>
public sealed record ShellNotice(string Text, bool IsError = false);
