namespace Reelkeeper.Core.Model;

// Typed ids (one per table) so a clip id can't be passed where an item id is meant.
// Items: one row per clip AND per moment, so ItemId is the id of anything that can be
// rated, tagged or collected (SRS 1.3 "Item"). Previews are keyed by ClipId.

/// <summary>A clip (one video file).</summary>
public readonly record struct ClipId(long Value) { public override string ToString() => Value.ToString(); }

/// <summary>A moment (a span inside a clip).</summary>
public readonly record struct MomentId(long Value) { public override string ToString() => Value.ToString(); }

/// <summary>An item: a clip or a moment. The CLI's ids are item ids (SDD 4.12).</summary>
public readonly record struct ItemId(long Value) { public override string ToString() => Value.ToString(); }

public readonly record struct KeywordId(long Value) { public override string ToString() => Value.ToString(); }

public readonly record struct TripId(long Value) { public override string ToString() => Value.ToString(); }

public readonly record struct CollectionId(long Value) { public override string ToString() => Value.ToString(); }
