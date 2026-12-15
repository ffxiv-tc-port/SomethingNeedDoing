using SomethingNeedDoing.Core.Events;
using SomethingNeedDoing.Core.Interfaces;
using System.Threading;
using System.Threading.Tasks;

namespace SomethingNeedDoing.LuaMacro.Modules.Engines;

/// <summary>
/// Engine for executing Lua code.
/// </summary>
public class LuaEngine(NLuaMacroEngine luaEngine, IMacro parent) : IEngine
{
    public string Name => "NLua";

    /// <summary>這個引擎不會發出：底下的 <see cref="NLuaMacroEngine"/> 是單例，自己就把請求送給排程器。</summary>
    public event EventHandler<MacroExecutionRequestedEventArgs>? MacroExecutionRequested { add { } remove { } }

    public async Task ExecuteAsync(string content, CancellationToken cancellationToken = default)
    {
        try
        {
            var tempMacro = new TemporaryMacro(content) { Type = MacroType.Lua, Parent = parent };
            using var instance = new DetachedMacroInstance(tempMacro);
            await luaEngine.StartMacro(tempMacro, instance, cancellationToken);
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error($"Error executing Lua code '{content}': {ex}");
            throw;
        }
    }

    public bool CanExecute(string content) => !string.IsNullOrWhiteSpace(content) && !content.StartsWith('/');
}
