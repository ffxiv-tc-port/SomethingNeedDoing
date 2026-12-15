using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using SomethingNeedDoing.Core.Events;
using SomethingNeedDoing.Core.Interfaces;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SomethingNeedDoing.Managers;

/// <summary>
/// Represents a function that can be triggered by an event.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="TriggerFunction"/> class.
/// </remarks>
/// <param name="macro">The macro containing the function.</param>
/// <param name="functionName">The name of the function.</param>
/// <param name="eventType">The trigger event this function handles.</param>
public class TriggerFunction(IMacro macro, string functionName, TriggerEvent eventType)
{
    // 視窗名稱本身可以帶底線（_ActionBar），所以最後一段才是事件。
    private readonly Match? _addonFunction = eventType == TriggerEvent.OnAddonEvent
        ? Regex.Match(functionName, @"^OnAddonEvent_(?<addon>.+)_(?<event>[^_]+)$", RegexOptions.IgnoreCase)
        : null;

    /// <summary>
    /// Gets the macro containing this function.
    /// </summary>
    public IMacro Macro { get; } = macro;

    /// <summary>
    /// Gets the name of the function.
    /// </summary>
    public string FunctionName { get; } = functionName;

    /// <summary>
    /// Gets the trigger event this function handles.
    /// </summary>
    public TriggerEvent EventType { get; } = eventType;

    /// <summary>
    /// Gets the addon name for OnAddonEvent triggers: from the function name, otherwise from the macro's addon event settings.
    /// </summary>
    public string? AddonName => _addonFunction is { Success: true } match ? match.Groups["addon"].Value : AddonConfig?.AddonName;

    /// <summary>
    /// Gets the event type for OnAddonEvent triggers; null when the function name carries an unknown one.
    /// </summary>
    public AddonEvent? AddonEventType => _addonFunction is { Success: true } match
        ? Enum.TryParse<AddonEvent>(match.Groups["event"].Value, true, out var type) ? type : null
        : AddonConfig?.EventType;

    private AddonEventConfig? AddonConfig => EventType == TriggerEvent.OnAddonEvent ? Macro.Metadata.AddonEventConfig : null;

    /// <inheritdoc/>
    public override bool Equals(object? obj)
        => obj is TriggerFunction other && Macro.Id == other.Macro.Id && FunctionName == other.FunctionName;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Macro.Id, FunctionName);
}

/// <summary>
/// Manages trigger events for macros.
/// </summary>
public class TriggerEventManager : IDisposable
{
    public Dictionary<TriggerEvent, List<TriggerFunction>> EventHandlers { get; } = [];

    /// <summary>目前向 Dalamud 登記的視窗事件；內容一律由 <see cref="SyncAddonListeners"/> 決定，本身也當鎖用。</summary>
    private readonly HashSet<(AddonEvent Type, string Addon)> _addonListeners = [];
    private bool _disposed;

    /// <summary>
    /// Event raised when a trigger event occurs.
    /// </summary>
    public event EventHandler<TriggerEventArgs>? TriggerEventOccurred;

    /// <summary>
    /// Event raised when a function execution is requested.
    /// </summary>
    public event EventHandler<FunctionExecutionRequestedEventArgs>? FunctionExecutionRequested;

    /// <summary>
    /// Registers a macro to handle a specific trigger event.
    /// </summary>
    /// <param name="macro">The macro to register.</param>
    /// <param name="eventType">The type of event to register for.</param>
    public void RegisterTrigger(IMacro macro, TriggerEvent eventType)
    {
        if (!EventHandlers.ContainsKey(eventType))
            EventHandlers[eventType] = [];

        var triggerFunction = new TriggerFunction(macro, string.Empty, eventType);
        if (!EventHandlers[eventType].Contains(triggerFunction))
            EventHandlers[eventType].Add(triggerFunction);
        SyncAddonListeners();
    }

    /// <summary>
    /// Registers a function within a macro to handle a trigger event based on its name.
    /// </summary>
    /// <param name="macro">The macro containing the function.</param>
    /// <param name="functionName">The name of the function to register.</param>
    public void RegisterFunctionTrigger(IMacro macro, string functionName)
    {
        // Check if the function name starts with any trigger event name
        foreach (var eventType in Enum.GetValues<TriggerEvent>())
        {
            if (eventType == TriggerEvent.None) continue;

            if (functionName.StartsWith(eventType.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                if (!EventHandlers.ContainsKey(eventType))
                    EventHandlers[eventType] = [];

                var triggerFunction = new TriggerFunction(macro, functionName, eventType);
                if (EventHandlers[eventType].Contains(triggerFunction))
                {
                    FrameworkLogger.Debug($"Function trigger already registered for macro {macro.Name} function {functionName} event {eventType}");
                    return;
                }
                FrameworkLogger.Debug($"Registering trigger event {eventType} for macro {macro.Name} function {functionName}");
                EventHandlers[eventType].Add(triggerFunction);
                SyncAddonListeners();
                return;
            }
        }
    }

    /// <summary>
    /// Unregisters a macro from handling a specific trigger event.
    /// </summary>
    /// <param name="macro">The macro to unregister.</param>
    /// <param name="eventType">The type of event to unregister from.</param>
    public void UnregisterTrigger(IMacro macro, TriggerEvent eventType)
    {
        if (EventHandlers.TryGetValue(eventType, out var value))
            value.RemoveAll(tf => tf.Macro.Id == macro.Id && string.IsNullOrEmpty(tf.FunctionName));
        SyncAddonListeners();
    }

    /// <summary>
    /// Unregisters a function within a macro from handling its trigger event.
    /// </summary>
    /// <param name="macro">The macro containing the function.</param>
    /// <param name="functionName">The name of the function to unregister.</param>
    public void UnregisterFunctionTrigger(IMacro macro, string functionName)
    {
        // Check if the function name starts with any trigger event name
        foreach (var eventType in Enum.GetValues<TriggerEvent>())
        {
            if (eventType == TriggerEvent.None) continue;

            if (functionName.StartsWith(eventType.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                if (EventHandlers.TryGetValue(eventType, out var value))
                {
                    var removed = value.RemoveAll(tf => tf.Macro.Id == macro.Id && tf.FunctionName == functionName);
                    if (removed > 0)
                        FrameworkLogger.Debug($"Unregistering trigger event {eventType} for macro {macro.Name} function {functionName}");
                }
                SyncAddonListeners();
                return;
            }
        }
    }

    /// <summary>
    /// Unregisters a macro from all trigger events.
    /// </summary>
    /// <param name="macro">The macro to unregister.</param>
    public void UnregisterAllTriggers(IMacro macro)
    {
        foreach (var handlers in EventHandlers.Values)
            handlers.RemoveAll(tf => tf.Macro.Id == macro.Id);
        SyncAddonListeners();
    }

    /// <summary>
    /// 讓向 Dalamud 登記的視窗事件等於登記表需要的那些；同一組視窗與事件只登記一次，多支巨集共用。
    /// </summary>
    private void SyncAddonListeners()
    {
        lock (_addonListeners)
        {
            if (_disposed) return;
            var wanted = EventHandlers.TryGetValue(TriggerEvent.OnAddonEvent, out var handlers)
                ? handlers.ToList().Where(h => h.AddonEventType is not null && !string.IsNullOrWhiteSpace(h.AddonName)).Select(h => (h.AddonEventType!.Value, h.AddonName!)).ToHashSet()
                : [];

            foreach (var (type, addon) in _addonListeners.Except(wanted).ToList())
            {
                Svc.AddonLifecycle.UnregisterListener(type, addon, OnAddonEvent);
                _addonListeners.Remove((type, addon));
            }
            foreach (var (type, addon) in wanted.Where(_addonListeners.Add))
                Svc.AddonLifecycle.RegisterListener(type, addon, OnAddonEvent);
        }
    }

    // 延到下一次框架更新才執行：當場執行等於在遊戲開關視窗的途中、甚至另一段 Lua 裡重入。
    // args 是共用物件、裡面是原生指標，離開這個回呼就不能用，所以只帶名稱與事件。
    private void OnAddonEvent(AddonEvent type, AddonArgs args)
    {
        var eventData = new Dictionary<string, object> { { "type", type }, { "addonName", args.AddonName } };
        Svc.Framework.RunOnTick(() => RaiseTriggerEvent(TriggerEvent.OnAddonEvent, eventData));
    }

    /// <summary>
    /// Raises a trigger event to all registered macros and functions.
    /// </summary>
    /// <param name="eventType">The type of event to raise.</param>
    /// <param name="data">Optional data associated with the event.</param>
    public async Task RaiseTriggerEvent(TriggerEvent eventType, object? data = null)
    {
        if (!EventHandlers.TryGetValue(eventType, out var handlers) || handlers.Count == 0)
            return;

        var args = new TriggerEventArgs(eventType, data);
        foreach (var triggerFunction in handlers.ToList())
        {
            try
            {
                if (eventType == TriggerEvent.OnAddonEvent && data is Dictionary<string, object> addonEvent
                    && (!Equals(addonEvent["addonName"], triggerFunction.AddonName) || !Equals(addonEvent["type"], triggerFunction.AddonEventType)))
                    continue;

                if (string.IsNullOrEmpty(triggerFunction.FunctionName))
                {
                    // Macro-level trigger: raise the event for the entire macro
                    if (FrameworkLogger.VerboseEnabled)
                        FrameworkLogger.Verbose($"Raising trigger event {eventType} for macro {triggerFunction.Macro.Name}");
                    TriggerEventOccurred?.Invoke(triggerFunction.Macro, args);
                }
                else
                {
                    // For function-level triggers, request function execution via event (doing this to avoid circular dependencies)
                    if (triggerFunction.Macro.Type == MacroType.Lua)
                    {
                        if (FrameworkLogger.VerboseEnabled)
                            FrameworkLogger.Verbose($"Requesting function execution for {triggerFunction.FunctionName} in macro {triggerFunction.Macro.Name}");
                        FunctionExecutionRequested?.Invoke(this, new FunctionExecutionRequestedEventArgs(triggerFunction.Macro.Id, triggerFunction.FunctionName, args));
                    }
                    else
                        // I could technically support this, but I don't think it's necessary
                        throw new NotSupportedException($"[{nameof(TriggerEventManager)}] Trigger event handling for {triggerFunction.Macro.Type} macros is not supported.");
                }
            }
            catch (Exception ex)
            {
                FrameworkLogger.Error($"Error handling trigger event {eventType} for macro {triggerFunction.Macro.Name} function {triggerFunction.FunctionName}: {ex}");
            }
        }
    }

    /// <summary>
    /// Disposes of the trigger event manager.
    /// </summary>
    public void Dispose()
    {
        lock (_addonListeners)
        {
            _disposed = true;
            Svc.AddonLifecycle.UnregisterListener(OnAddonEvent);
        }
        EventHandlers.Clear();
    }
}
