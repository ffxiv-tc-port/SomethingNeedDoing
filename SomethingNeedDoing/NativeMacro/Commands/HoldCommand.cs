using Dalamud.Game.ClientState.Keys;
using System.Threading;
using System.Threading.Tasks;

namespace SomethingNeedDoing.NativeMacro.Commands;
/// <summary>
/// Holds keyboard keys down until released.
/// </summary>
[GenericDoc(
    "Hold keyboard keys down until released",
    ["keys", "modifiers"],
    ["/hold W", "/hold CONTROL+MENU+SHIFT+NUMPAD0"]
)]
public class HoldCommand(string text, VirtualKey[] keys, VirtualKey[] modifiers) : MacroCommandBase(text)
{
    /// <inheritdoc/>
    public override bool RequiresFrameworkThread => false;

    /// <inheritdoc/>
    public override async Task Execute(MacroContext context, CancellationToken token)
    {
        foreach (var key in keys)
            HeldKeys.Hold(context.Macro, key, modifiers);

        await PerformWait(token);
    }
}
