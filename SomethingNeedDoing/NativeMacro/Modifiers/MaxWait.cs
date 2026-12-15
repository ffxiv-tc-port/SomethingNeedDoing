using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;
/// <summary>
/// Modifier for specifying maximum wait times for operations.
/// </summary>
[GenericDoc(
    "For certain commands, the maximum time to wait for a certain state to be achieved. By default, this is 5 seconds.",
    ["wait"],
    ["/waitaddon RecipeNote <maxwait.10>"]
)]
public class MaxWaitModifier(string text, int maxWaitMs) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets the maximum wait time in milliseconds.
    /// </summary>
    public int MaxWaitMilliseconds { get; } = maxWaitMs;
}
