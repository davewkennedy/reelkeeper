using System.Text.Json.Serialization;

namespace Reelkeeper.Core.Model;

/// <summary>
/// A smart-collection rule tree (SDD 4.6): a group matches All or Any of its children; a
/// condition tests one field. Stored as JSON (collections.rule_json); evaluated on demand,
/// so a smart collection is always current (COL-F-004).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RuleGroup), "group")]
[JsonDerivedType(typeof(RuleCondition), "cond")]
public abstract record SmartRule;

public enum RuleMatch { All, Any }

public sealed record RuleGroup(RuleMatch Match, IReadOnlyList<SmartRule> Rules) : SmartRule;

/// <summary>Fields a rule can test (COL-F-003, plus text and kind).</summary>
public enum RuleField { Rating, Flag, Label, Keyword, CapturedDate, Trip, Folder, Duration, Camera, Text, Kind }

public enum RuleOp { Equals, NotEquals, AtLeast, AtMost, Between, Contains, IsSet, IsNotSet }

/// <summary>
/// One test. Values are strings in a field-specific form: Rating "3"; Flag "Pick"; Label
/// "Red"; Keyword a keyword id (descendants included); CapturedDate "2019-03-12" (local
/// day); Trip a trip id; Folder a path (subfolders included); Duration seconds; Camera
/// "make model" text; Text free text; Kind "Clip"/"Moment". Between uses Value and Value2.
/// </summary>
public sealed record RuleCondition(RuleField Field, RuleOp Op, string? Value = null, string? Value2 = null) : SmartRule;
