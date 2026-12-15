using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;

/// <summary>
/// Modifier for specifying unsafe action execution.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="UnsafeModifier"/> class.
/// </remarks>
[GenericDoc(
    "Prevent the /action command from waiting for a positive server response and attempting to execute the command anyways",
    [],
    ["/ac \"Tricks of the Trade\" <unsafe>"]
)]
public class UnsafeModifier(string text, bool isUnsafe) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets whether unsafe mode is enabled.
    /// </summary>
    public bool IsUnsafe { get; } = isUnsafe;
}
