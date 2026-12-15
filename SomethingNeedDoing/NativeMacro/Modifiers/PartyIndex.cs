using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;
/// <summary>
/// Modifier for specifying party member indices.
/// </summary>
[GenericDoc(
    "Target the party member the game resolves <1> to <8> to. Only for /target; other commands keep the placeholder as typed.",
    ["index"],
    ["/target <1>"]
)]
public class PartyIndexModifier(string text, int index) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets the party member index (1-8).
    /// </summary>
    public int Index { get; } = index;
}
