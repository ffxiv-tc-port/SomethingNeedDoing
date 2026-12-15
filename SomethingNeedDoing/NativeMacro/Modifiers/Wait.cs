using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;
/// <summary>
/// Modifier for specifying wait duration after a command.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="WaitModifier"/> class.
/// </remarks>
[GenericDoc(
    "Specify wait duration after a command",
    ["wait", "until"],
    ["/ac Groundwork <wait.3>", "/ac Groundwork <wait.3.5>", "/ac Groundwork <wait.1-5>", "/ac Groundwork <wait.1.5-5.5>"]
)]
public class WaitModifier(string text, int waitDuration, int maxWaitDuration = 0) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets the wait duration in milliseconds.
    /// </summary>
    public int WaitDuration { get; } = waitDuration;

    /// <summary>
    /// Gets the maximum wait duration for random waits.
    /// </summary>
    public int MaxWaitDuration { get; } = maxWaitDuration;
}
