using Dalamud.Game.ClientState.Objects.Types;
using ECommons.GameFunctions;
using System.Threading;
using System.Threading.Tasks;

namespace SomethingNeedDoing.NativeMacro.Commands;
/// <summary>
/// Targets game objects based on name or other criteria.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="TargetCommand"/> class.
/// </remarks>
[GenericDoc(
    "Target a game object by name",
    ["targetName"],
    ["/target \"Target Name\"", "/target \"Target Name\" <errorif.targetnotfound>", "/target <1>"]
)]
public class TargetCommand(string text, string targetName) : MacroCommandBase(text)
{
    /// <inheritdoc/>
    public override bool RequiresFrameworkThread => true;

    /// <inheritdoc/>
    public override async Task Execute(MacroContext context, CancellationToken token)
    {
        await context.RunOnFramework(() =>
        {
            FrameworkLogger.Verbose($"Searching for target [{targetName}] with modifiers: idx:{IndexModifier?.Index.ToString() ?? "null"}, party:{PartyIndexModifier?.Index.ToString() ?? "null"}, list:{ListIndexModifier?.Index.ToString() ?? "null"}");
            IGameObject? target;
            if (PartyIndexModifier is { Index: var index })
                target = ResolvePartyMember(index);
            else
                target = Svc.Objects.OrderBy(o => Player.DistanceTo(o))
                        .Where(obj => obj.Name.TextValue.Contains(targetName, StringComparison.InvariantCultureIgnoreCase) && obj.IsTargetable && (IndexModifier == null || IndexModifier.Index <= 0 || obj.ObjectIndex == IndexModifier.Index))
                        .Skip(ListIndexModifier?.Index ?? 0)
                        .FirstOrDefault();

            if (target == null && ErrorIfModifier?.Condition == Modifiers.ErrorCondition.TargetNotFound)
                throw new MacroException("Could not find target");

            if (target != null)
                Svc.Targets.Target = target;
        });

        await PerformWait(token);
    }

    // 由遊戲自己解析 <1>～<8>：Svc.Party 的順序和隊伍列表不同，單人時還是空的。
    private static unsafe IGameObject? ResolvePartyMember(int index)
        => ExtendedPronoun.Resolve($"<{index}>") is var member && member != null ? Svc.Objects.CreateObjectReference((nint)member) : null;
}
