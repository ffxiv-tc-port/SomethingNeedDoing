using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;
/// <summary>
/// Modifier for specifying conditions in crafting commands.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="ConditionModifier"/> class.
/// </remarks>
[GenericDoc(
    "Require a crafting condition to perform the action specified. Use the English names: Normal, Good, Excellent, Poor, Centered, Sturdy, Pliant, Malleable, Primed, GoodOmen.",
    ["conditions"],
    ["/ac Observe <condition.poor>", "/ac \"Precise Touch\" <condition.good,excellent>", "/ac \"Byregot's Blessing\" <condition.not.poor>", "/ac \"Byregot's Blessing\" <condition.!poor>"]
)]
public class ConditionModifier(string text, string[] conditions, bool isNegated) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets the conditions to check for.
    /// </summary>
    public string[] Conditions { get; } = conditions;

    /// <summary>
    /// Gets whether the condition check should be negated.
    /// </summary>
    public bool IsNegated { get; } = isNegated;

    /// <summary>
    /// Gets whether the action may run under the given crafting condition (any listed condition matches, inverted when negated).
    /// </summary>
    public bool Allows(string current) => Conditions.Any(current.EqualsIgnoreCase) != IsNegated;
}
