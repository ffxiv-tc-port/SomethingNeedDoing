using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;
/// <summary>
/// Modifier for controlling loop count echo behavior.
/// </summary>
[GenericDoc(
    "Echo the amount of loops remaining after executing a /loop command.",
    [],
    ["/loop 10 <echo>"]
)]
public class EchoModifier(string text, bool shouldEcho) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets whether to echo loop counts.
    /// </summary>
    public bool ShouldEcho { get; } = shouldEcho;
}
