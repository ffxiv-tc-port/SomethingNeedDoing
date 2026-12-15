using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;

/// <summary>
/// Represents the different error conditions that can be checked.
/// </summary>
public enum ErrorCondition
{
    /// <summary>
    /// Error when an action times out.
    /// </summary>
    ActionTimeout,

    /// <summary>
    /// Error when an item is not found.
    /// </summary>
    ItemNotFound,

    /// <summary>
    /// Error when an item cannot be used.
    /// </summary>
    CantUseItem,

    /// <summary>
    /// Error when a target is not found.
    /// </summary>
    TargetNotFound,

    /// <summary>
    /// Error when an addon is not found.
    /// </summary>
    AddonNotFound
}

/// <summary>
/// Modifier for specifying error conditions that should stop the macro.
/// </summary>
[GenericDoc(
    "Stop the macro if a specific error condition occurs",
    ["condition"],
    ["<errorif.actiontimeout>", "<errorif.itemnotfound>", "<errorif.cantuseitem>", "<errorif.targetnotfound>", "<errorif.addonnotfound>"]
)]
public class ErrorIfModifier(string text, ErrorCondition condition) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets the error condition to check for.
    /// </summary>
    public ErrorCondition Condition { get; } = condition;
}
