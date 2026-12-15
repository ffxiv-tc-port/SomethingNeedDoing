using AutoRetainerAPI;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using NLua;
using SomethingNeedDoing.Core.Events;
using SomethingNeedDoing.Core.Interfaces;
using SomethingNeedDoing.LuaMacro;
using SomethingNeedDoing.LuaMacro.Wrappers;
using SomethingNeedDoing.NativeMacro;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SomethingNeedDoing.Managers;
/// <summary>
/// Manages and coordinates execution of multiple macros.
/// </summary>
public class MacroScheduler : IMacroScheduler, IDisposable
{
    private readonly ConcurrentDictionary<string, MacroExecutionState> _macroStates = [];
    private readonly ConcurrentDictionary<string, IMacroEngine> _enginesByMacroId = [];
    private readonly ConcurrentDictionary<string, AutoRetainerApi> _arApis = [];
    private readonly ConcurrentDictionary<string, IDisableable> _disableablePlugins = [];
    private readonly ConcurrentDictionary<string, List<string>> _cachedFunctionNames = []; // avoid duplicate regex matching in rapid succession (OnUpdate, etc)
    private readonly MacroRunGate _runGate = new();

    /// <summary>每一輪的取消源都連到這裡，插件卸載時一次取消全部。刻意不釋放：卸載後才排到的啟動還會來連結它，會立刻被取消。</summary>
    private readonly CancellationTokenSource _disposeCts = new();

    private readonly NativeMacroEngine _nativeEngine;
    private readonly NLuaMacroEngine _luaEngine;
    private readonly TriggerEventManager _triggerEventManager;
    private readonly MacroHierarchyManager _hierarchyManager;

    private readonly HashSet<string> _functionTriggersRegistered = [];

    /// <summary>總開關關著時被擋下的「巨集＋觸發器」組合；每組每次載入只記一行（OnUpdate 每幀都會來）。</summary>
    private readonly ConcurrentDictionary<string, byte> _blockedTriggerLogged = [];

    /// <summary>載入時判定要提示「觸發器自動執行已預設關閉」，等登入後在框架執行緒上印一次。</summary>
    private volatile bool _triggerNoticePending;

    /// <summary>
    /// 上一次向 AutoRetainer 登記「角色後處理」是在哪一次框架更新（<see cref="IFramework.LastUpdateUTC"/>）；
    /// <c>null</c> 代表還沒登記過。
    /// </summary>
    /// <remarks>
    /// 🔴 AutoRetainer 的登記表是以「外掛名」為鍵的，而這裡是替<b>每一支</b>訂閱了角色後處理的巨集
    /// 各建一個 <c>AutoRetainerApi</c>，它們的外掛名全都是 SomethingNeedDoing ⇒ AutoRetainer 廣播一次，
    /// <c>CheckCharacterPostProcess</c> 就會被呼叫 N 次，而第二次之後 AutoRetainer 那側會擲例外
    /// （那是它刻意的防呆，不動它）。
    /// 一次登記就足以讓全部巨集都拿到後處理輪次 —— AutoRetainer 回頭也是以外掛名廣播的，
    /// 所有實例都收得到 —— 所以由消費端這側自己去重，只登記一次。
    /// <para>
    /// 🔴 這裡刻意<b>不</b>用 <c>UiBuilder.FrameCount</c> 當去重鍵：那個計數器只在<b>繪製</b>路徑上遞增，
    /// 「遊戲 UI 隱藏」「過場動畫」「GPose」任一成立時整段期間凍結 ⇒ 去重鍵永遠是同一個值，
    /// 第二輪之後會被整輪擋掉而<b>一次都不登記</b>。
    /// <c>LastUpdateUTC</c> 是在 Framework.Update 裡無條件更新的，而 AutoRetainer 的廣播本身就是掛在
    /// 同一個 Framework.Update 上跑的 ⇒ 兩者同源，不可能一邊在廣播、另一邊卻凍結。
    /// </para>
    /// <para>
    /// 型別是可空的 <c>DateTime?</c> 而不是用 <c>DateTime.MinValue</c> 當哨兵：
    /// <c>IFramework.LastUpdateUTC</c> 自己的初始值就是 <c>DateTime.MinValue</c>，
    /// 拿它當哨兵會在「框架還沒跑過任何一次更新」時與真實值相撞而把第一次登記也擋掉。
    /// </para>
    /// </remarks>
    private DateTime? _arCharacterPostProcessRequestedTick;

    /// <summary>正在處理的角色後處理輪次（開始那次框架更新）；AutoRetainer 的「可以開始」同樣會對每支訂閱巨集各廣播一次。</summary>
    private DateTime? _arCharacterPostProcessRound;

    /// <summary>只在廣播角色後處理觸發的那一刻非 <c>null</c>：收集這次啟動（或本來就在跑）的每一支巨集。</summary>
    private List<Task>? _postProcessRuns;

    /// <inheritdoc/>
    public event EventHandler<MacroStateChangedEventArgs>? MacroStateChanged;

    /// <summary>
    /// Event raised when any macro encounters an error.
    /// </summary>
    public event EventHandler<MacroErrorEventArgs>? MacroError;

    public MacroScheduler(NativeMacroEngine nativeEngine, NLuaMacroEngine luaEngine, TriggerEventManager triggerEventManager, MacroHierarchyManager hierarchyManager, IEnumerable<IDisableable> disableablePlugins)
    {
        _nativeEngine = nativeEngine;
        _luaEngine = luaEngine;
        _triggerEventManager = triggerEventManager;
        _hierarchyManager = hierarchyManager;

        _nativeEngine.MacroError += OnEngineError;
        _luaEngine.MacroError += OnEngineError;
        _triggerEventManager.TriggerEventOccurred += OnTriggerEventOccurred;
        _triggerEventManager.FunctionExecutionRequested += OnFunctionExecutionRequested;

        _nativeEngine.MacroControlRequested += OnMacroControlRequested;
        _luaEngine.MacroControlRequested += OnMacroControlRequested;
        _nativeEngine.MacroStepCompleted += OnMacroStepCompleted;
        _luaEngine.MacroStepCompleted += OnMacroStepCompleted;

        _nativeEngine.MacroExecutionRequested += OnMacroExecutionRequested;
        _luaEngine.MacroExecutionRequested += OnMacroExecutionRequested;

        _nativeEngine.LoopControlRequested += OnLoopControlRequested;
        _luaEngine.LoopControlRequested += OnLoopControlRequested;

        foreach (var plugin in disableablePlugins)
            _disableablePlugins[plugin.InternalName] = plugin;

        SubscribeToTriggerEvents();

        _triggerNoticePending = !C.AllowTriggerAutoRun && !C.TriggerAutoRunNoticeShown && C.Macros.Any(m => m.Metadata.TriggerEvents.Count > 0);
    }

    private void LogTriggerBlockedOnce(IMacro macro, TriggerEvent eventType)
    {
        if (_blockedTriggerLogged.TryAdd($"{macro.Id}|{eventType}", 0))
            FrameworkLogger.Info($"觸發器自動執行已關閉：巨集 {macro.Name} 的 {eventType} 觸發不會啟動它（這一組本次載入只記一次）");
    }

    private void ShowTriggerNoticeOnce()
    {
        _triggerNoticePending = false;
        C.TriggerAutoRunNoticeShown = true;
        C.Save();
        FrameworkLogger.Info("已提示使用者：觸發器自動執行預設關閉");
        Svc.Chat.PrintMessage("觸發器自動執行已預設關閉，已勾選的觸發器暫時不會啟動巨集；要用請到 SND 設定 → 一般設定 開啟「允許觸發器自動執行巨集」。");
    }

    /// <inheritdoc/>
    public IEnumerable<IMacro> GetMacros() => _macroStates.Values.Select(s => s.Macro);

    /// <inheritdoc/>
    public MacroState GetMacroState(string macroId) => _macroStates.TryGetValue(macroId, out var state) ? state.Macro.State : MacroState.Unknown;

    /// <inheritdoc/>
    public void SubscribeToTriggerEvent(IMacro macro, TriggerEvent triggerEvent)
    {
        ArgumentNullException.ThrowIfNull(macro);

        switch (triggerEvent)
        {
            case TriggerEvent.OnAutoRetainerCharacterPostProcess:
                if (!_arApis.ContainsKey(macro.Id))
                {
                    var arApi = new AutoRetainerApi();
                    _arApis.TryAdd(macro.Id, arApi);
                    arApi.OnCharacterPostprocessStep += () => CheckCharacterPostProcess(macro);
                    arApi.OnCharacterReadyToPostProcess += () => _ = DoCharacterPostProcess(arApi);
                }
                _triggerEventManager.RegisterTrigger(macro, triggerEvent);
                break;
            default:
                // For all other events, we just need to register with the trigger event manager
                _triggerEventManager.RegisterTrigger(macro, triggerEvent);
                break;
        }
    }

    /// <inheritdoc/>
    public void UnsubscribeFromTriggerEvent(IMacro macro, TriggerEvent triggerEvent)
    {
        ArgumentNullException.ThrowIfNull(macro);

        switch (triggerEvent)
        {
            case TriggerEvent.OnAutoRetainerCharacterPostProcess:
                if (_arApis.TryGetValue(macro.Id, out var arApi))
                {
                    arApi.Dispose();
                    _arApis.Remove(macro.Id, out _);
                }
                _triggerEventManager.UnregisterTrigger(macro, triggerEvent);
                break;
            default:
                // For all other events, we just need to unregister from the trigger event manager
                _triggerEventManager.UnregisterTrigger(macro, triggerEvent);
                break;
        }
    }

    #region Controls
    public async Task StartMacro(IMacro macro) => await StartMacro(macro, null);

    /// <summary>
    /// Parses and caches function names from macro content to avoid regex on every start/stop.
    /// </summary>
    /// <param name="macro">The macro to parse function names for.</param>
    /// <returns>List of function names found in the macro.</returns>
    private List<string> ParseFunctionNames(IMacro macro)
    {
        if (_cachedFunctionNames.TryGetValue(macro.Id, out var cachedNames))
            return cachedNames;

        var functionNames = new List<string>();

        if (macro.Type == MacroType.Lua)
        {
            // match "function OnEventName()"
            var matches = Regex.Matches(macro.Content, @"function\s+(\w+)\s*\(");
            foreach (Match match in matches)
            {
                var functionName = match.Groups[1].Value;
                functionNames.Add(functionName);
            }
        }
        else
        {
            // match "/OnEventName"
            var matches = Regex.Matches(macro.Content, @"^/\s*(\w+)", RegexOptions.Multiline);
            foreach (Match match in matches)
            {
                var functionName = match.Groups[1].Value;
                functionNames.Add(functionName);
            }
        }

        _cachedFunctionNames[macro.Id] = functionNames;
        return functionNames;
    }

    /// <summary>
    /// Registers function-level triggers for a macro using cached function names.
    /// </summary>
    /// <param name="macro">The macro to register function triggers for.</param>
    private void RegisterFunctionTriggers(IMacro macro)
    {
        if (macro is TemporaryMacro) return;
        if (_functionTriggersRegistered.Contains(macro.Id)) return;

        var functionNames = ParseFunctionNames(macro);
        foreach (var functionName in functionNames)
            _triggerEventManager.RegisterFunctionTrigger(macro, functionName);
        _functionTriggersRegistered.Add(macro.Id);
    }

    /// <summary>
    /// Unregisters function-level triggers for a macro using cached function names.
    /// </summary>
    /// <param name="macro">The macro to unregister function triggers for.</param>
    private void UnregisterFunctionTriggers(IMacro macro)
    {
        if (macro is TemporaryMacro) return;
        if (!_functionTriggersRegistered.Contains(macro.Id)) return;

        var functionNames = ParseFunctionNames(macro);
        foreach (var functionName in functionNames)
            _triggerEventManager.UnregisterFunctionTrigger(macro, functionName);
        _functionTriggersRegistered.Remove(macro.Id);
    }

    /// <inheritdoc/>
    public Task StartMacro(IMacro macro, int loopCount) => StartMacro(macro, loopCount, null);

    /// <inheritdoc/>
    public Task StartMacro(IMacro macro, TriggerEventArgs? triggerArgs = null) => StartMacro(macro, 0, triggerArgs);

    /// <inheritdoc/>
    public async Task StartMacro(IMacro macro, int loopCount, TriggerEventArgs? triggerArgs = null)
    {
        if (_macroStates.ContainsKey(macro.Id))
        {
            FrameworkLogger.Warning($"Macro {macro.Name} is already running.");
            return;
        }

        if (MissingRequiredPlugins(macro, out var missingPlugins))
        {
            FrameworkLogger.Error($"Cannot run {macro.Name}. The following plugins need to be installed: {string.Join(", ", missingPlugins)}");
            Svc.Chat.PrintErrorMsg($"Cannot run {macro.Name}. The following plugins need to be installed: {string.Join(", ", missingPlugins)}");
            return;
        }

        if (!macro.HasValidConfigs())
        {
            FrameworkLogger.Error($"Cannot run {macro.Name}. One or more of its configs failed to validate.");
            Svc.Chat.PrintErrorMsg($"Cannot run {macro.Name}. One or more of its configs failed to validate.");
            return;
        }

        var gate = await _runGate.EnterAsync(macro.Id, PreviousRunMaxWait, PreviousRunNoticeAfter, () => NotifyWaitingForPreviousRun(macro));
        if (gate.Run is not { } run)
        {
            ReportGateRefusal(macro, gate.Outcome);
            return;
        }

        try
        {
            if (gate.Waited)
                await Svc.Framework.RunOnFrameworkThread(() => { });
            await RunMacroAsync(macro, loopCount, triggerArgs);
        }
        finally
        {
            _runGate.Exit(run);
        }
    }

    /// <summary>上一輪還在收尾時，新的一輪最多排隊等多久；超過就拒絕並在聊天視窗說明。</summary>
    private static readonly TimeSpan PreviousRunMaxWait = TimeSpan.FromSeconds(30);

    /// <summary>短於這個時間收完的就不打擾使用者（觸發器在上一輪收尾時重新觸發屬於常態）。</summary>
    private static readonly TimeSpan PreviousRunNoticeAfter = TimeSpan.FromSeconds(1);

    private static void NotifyWaitingForPreviousRun(IMacro macro)
    {
        FrameworkLogger.Info($"Macro {macro.Name}: previous run is still finishing, start is queued");
        Svc.Chat.PrintMessage($"巨集「{macro.Name}」上一輪還在收尾，收完就會開始這一輪。");
    }

    private static void ReportGateRefusal(IMacro macro, MacroRunGate.Outcome outcome)
    {
        switch (outcome)
        {
            case MacroRunGate.Outcome.AlreadyRunning:
                FrameworkLogger.Warning($"Macro {macro.Name} is already running.");
                break;
            case MacroRunGate.Outcome.AlreadyQueued:
                FrameworkLogger.Debug($"Macro {macro.Name}: a start is already queued behind the previous run");
                break;
            case MacroRunGate.Outcome.Cancelled:
                FrameworkLogger.Info($"Macro {macro.Name}: queued start cancelled by a stop request");
                break;
            case MacroRunGate.Outcome.TimedOut:
                FrameworkLogger.Info($"Macro {macro.Name}: previous run did not finish within {PreviousRunMaxWait.TotalSeconds:0}s, start refused");
                Svc.Chat.PrintErrorMsg($"巨集「{macro.Name}」上一輪 {PreviousRunMaxWait.TotalSeconds:0} 秒內還沒收完，這次沒有啟動，請稍後再試。");
                break;
        }
    }

    /// <summary>單一一輪的執行與收尾；呼叫端已經保證同一個 Id 沒有別的一輪在跑或在收尾。</summary>
    private async Task RunMacroAsync(IMacro macro, int loopCount, TriggerEventArgs? triggerArgs)
    {
        macro.StateChanged += OnMacroStateChanged;
        macro.ContentChanged += OnMacroContentChanged;
        var state = new MacroExecutionState(macro, _disposeCts.Token);
        RegisterFunctionTriggers(macro);

        state.ExecutionTask = Task.Run(async () =>
        {
            try
            {
                IMacroEngine engine = state.Macro.Type switch
                {
                    MacroType.Native => _nativeEngine,
                    MacroType.Lua => _luaEngine,
                    _ => throw new NotSupportedException($"Macro type {state.Macro.Type} is not supported.")
                };

                _enginesByMacroId[macro.Id] = engine;
                _macroStates[macro.Id] = state;

                // Defer dependency checking to avoid blocking main thread when rapidly executing a macro
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (areAvailable, missingDependencies) = await AreDependenciesAvailableAsync(macro);
                        if (!areAvailable)
                        {
                            FrameworkLogger.Error($"Cannot run {macro.Name}. The following dependencies are not available: {string.Join(", ", missingDependencies)}");
                            Svc.Chat.PrintErrorMsg($"Cannot run {macro.Name}. The following dependencies are not available: {string.Join(", ", missingDependencies)}");
                            StopMacro(macro.Id);
                            return;
                        }

                        await SyncPluginStates(state);
                    }
                    catch (Exception ex)
                    {
                        FrameworkLogger.Error(ex, $"Error in deferred operations for macro {macro.Name}");
                        StopMacro(macro.Id);
                    }
                });

                // 卸載窗內這個轉派會就地跑在呼叫端執行緒上，等於沒有轉派。
                FrameworkUnloadGuard.ThrowIfUnloading(macro.Name, state.CancellationSource.Token);
                await Svc.Framework.RunOnTick(async () =>
                {
                    try
                    {
                        FrameworkLogger.Verbose($"Setting macro {macro.Id} state to Running");
                        state.Macro.State = MacroState.Running;
                        await engine.StartMacro(macro, state, state.CancellationSource.Token, triggerArgs, loopCount);
                    }
                    catch (OperationCanceledException) when (IsDeliberateStop(state))
                    {
                        state.StoppedManually = true;
                    }
                    catch (OperationCanceledException ex)
                    {
                        AbortMacro(state, ex);
                    }
                    catch (Exception ex)
                    {
                        FrameworkLogger.Error(ex, $"Error executing macro {macro.Name}");
                        state.Macro.State = MacroState.Error;
                    }
                });
            }
            catch (OperationCanceledException) when (IsDeliberateStop(state))
            {
                // 與「使用者按停止」同一條收尾路徑：不標成 Error，也不念「跑完了」。
                state.StoppedManually = true;
            }
            catch (OperationCanceledException ex)
            {
                AbortMacro(state, ex);
            }
            catch (Exception ex)
            {
                FrameworkLogger.Error(ex, $"Error setting up macro {macro.Name}");
                state.Macro.State = MacroState.Error;
            }
        });

        await state.ExecutionTask;
        // 到這裡還沒設成 Completed：取消源已取消＝被停下、出錯或插件卸載，自己跑完的不會。
        if (state.CancellationSource.IsCancellationRequested)
            HeldKeys.ReleaseFor(macro.Id);
        else if (macro is not TemporaryMacro)
            HeldKeys.Forget(macro.Id);
        // 子巨集維持 Completed：Error 會傳給母巨集並停掉它，而獨立起的子內容出錯一向不影響母巨集。
        var finalState = state.Failed && !state.StoppedManually && macro is not TemporaryMacro ? MacroState.Error : MacroState.Completed;
        FrameworkLogger.Verbose($"Setting macro {macro.Id} state to {finalState}");
        state.Macro.State = finalState;
        state.Finished = true;
        await SyncPluginStates(state);
    }

    /// <summary>
    /// 只有巨集<b>自己的</b>取消源被取消（停止鈕、<c>/snd stop</c>、刪巨集、「跑完這圈就停」）或外掛正在卸載，才算「刻意停下」。
    /// </summary>
    /// <remarks>
    /// 讀 <c>IsCancellationRequested</c> 不讀 <c>Token</c>：<c>OnMacroStateChanged</c> 可能已經
    /// 釋放那個取消源，<c>Token</c> 此時擲例外，而例外濾鏡裡擲例外＝濾鏡靜默回假。
    /// <para>卸載要單列：<c>ThrowIfUnloading</c> 擲的 OCE 帶著巨集 token，但那個 token 沒被取消。</para>
    /// </remarks>
    private static bool IsDeliberateStop(MacroExecutionState state)
        => state.CancellationSource.IsCancellationRequested || Svc.Framework.IsFrameworkUnloading;

    /// <summary>
    /// 既不是使用者停下、也不是卸載中止的 <see cref="OperationCanceledException"/>（典型是
    /// <c>HttpClient</c> 逾時的 <see cref="TaskCanceledException"/>）是真的失敗，走
    /// <see cref="MacroState.Error"/> 並告訴使用者原因。
    /// </summary>
    private static void AbortMacro(MacroExecutionState state, OperationCanceledException ex)
    {
        var macro = state.Macro;
        var reason = ex is TaskCanceledException { InnerException: TimeoutException } ? "網路逾時" : ex.Message;
        FrameworkLogger.Error(ex, $"Macro {macro.Name} aborted (not a user stop): {reason}");
        Svc.Chat.PrintErrorMsg($"巨集 {macro.Name} 中止：{reason}");
        macro.State = MacroState.Error;
    }

    // 下面三個 async void 的例外沒人接、會丟到執行緒池讓整個遊戲結束，所以在方法內全包、只記一行 Error。
    /// <inheritdoc/>
    public async void PauseMacro(string macroId)
    {
        try
        {
            if (_macroStates.TryGetValue(macroId, out var state))
            {
                state.PauseEvent.Reset();
                state.Macro.State = MacroState.Paused;
                await SyncPluginStates(state);

                if (C.PropagateControlsToChildren)
                {
                    foreach (var child in _hierarchyManager.GetChildMacros(macroId))
                    {
                        if (_macroStates.TryGetValue(child.Id, out var childState))
                        {
                            childState.PauseEvent.Reset();
                            child.State = MacroState.Paused;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error(ex, $"PauseMacro failed for macro {macroId}");
        }
    }

    /// <inheritdoc/>
    public async void ResumeMacro(string macroId)
    {
        try
        {
            if (_macroStates.TryGetValue(macroId, out var state))
            {
                state.PauseEvent.Set();
                state.Macro.State = MacroState.Running;
                await SyncPluginStates(state);

                if (C.PropagateControlsToChildren)
                {
                    foreach (var child in _hierarchyManager.GetChildMacros(macroId))
                    {
                        if (_macroStates.TryGetValue(child.Id, out var childState))
                        {
                            childState.PauseEvent.Set();
                            child.State = MacroState.Running;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error(ex, $"ResumeMacro failed for macro {macroId}");
        }
    }

    /// <inheritdoc/>
    public async void StopMacro(string macroId)
    {
        try
        {
            _runGate.CancelPending(macroId);
            if (_macroStates.TryGetValue(macroId, out var state))
            {
                _runGate.MarkEnding(macroId);
                // 🔴 必須在取消與改 State 之前設：取消後那一輪可能在別的執行緒上立刻收尾，State 設定子則是同步觸發 StateChanged 的，
                //    設在後面等於 OnMacroStateChanged 讀到 false ⇒ 按停止也會念一句「跑完了」。
                state.StoppedManually = true;
                state.CancellationSource.Cancel();
                state.Macro.State = MacroState.Completed;

                // rest of the cleanup will be handled by OnMacroStateChanged
                UnregisterFunctionTriggers(state.Macro);
                state.Finished = true;
                await SyncPluginStates(state);

                if (C.PropagateControlsToChildren)
                    foreach (var child in _hierarchyManager.GetChildMacros(macroId).ToList())
                        StopMacro(child.Id);
            }
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error(ex, $"StopMacro failed for macro {macroId}");
        }
    }

    /// <summary>
    /// Forces cleanup of a macro's state.
    /// </summary>
    /// <param name="macroId">The ID of the macro to clean up.</param>
    public void CleanupMacro(string macroId)
    {
        _runGate.CancelPending(macroId);
        _runGate.MarkEnding(macroId);
        if (_macroStates.Remove(macroId, out var state))
        {
            if (state.Macro is ConfigMacro configMacro)
                _triggerEventManager.UnregisterAllTriggers(configMacro);

            UnregisterFunctionTriggers(state.Macro);
            state.CancellationSource.Cancel();
            state.CancellationSource.Dispose();
            state.Macro.StateChanged -= OnMacroStateChanged;
            state.Macro.ContentChanged -= OnMacroContentChanged;
        }

        _enginesByMacroId.Remove(macroId, out _);
        _cachedFunctionNames.Remove(macroId, out _);
    }

    /// <summary>
    /// Invalidates cached function names for a macro when its content changes.
    /// </summary>
    /// <param name="macroId">The ID of the macro to invalidate cache for.</param>
    public void InvalidateFunctionCache(string macroId) => _cachedFunctionNames.Remove(macroId, out _);

    /// <inheritdoc/>
    public void UnregisterDeletedMacro(IMacro macro)
    {
        ArgumentNullException.ThrowIfNull(macro);

        if (_macroStates.ContainsKey(macro.Id))
            StopMacro(macro.Id);

        // Unsubscribe using the same paths used to subscribe, so any per-trigger-type
        // side effects (AutoRetainer API disposal, addon listener removal, etc.) unwind too.
        foreach (var triggerEvent in macro.Metadata.TriggerEvents.ToList())
            UnsubscribeFromTriggerEvent(macro, triggerEvent);

        // Safety net for any registration not reflected in current metadata (e.g. stale from a prior edit).
        _triggerEventManager.UnregisterAllTriggers(macro);
        UnregisterFunctionTriggers(macro);

        macro.ContentChanged -= OnMacroContentChanged;

        CleanupMacro(macro.Id);

        FrameworkLogger.Debug($"Unregistered triggers and cleaned up deleted macro {macro.Name} ({macro.Id})");
    }

    /// <inheritdoc/>
    public void StopAllMacros()
    {
        _runGate.CancelAllPending();
        _luaEngine.StopDetached();
        _enginesByMacroId.Keys.Each(StopMacro);
        HeldKeys.ReleaseFor();
    }

    /// <inheritdoc/>
    public void CheckLoopPause(string macroId)
    {
        if (_macroStates.TryGetValue(macroId, out var state) && state.PauseAtLoop)
        {
            state.PauseAtLoop = false;
            state.PauseEvent.Reset();
            state.Macro.State = MacroState.Paused;
        }
    }

    /// <inheritdoc/>
    public void CheckLoopStop(string macroId)
    {
        if (_macroStates.TryGetValue(macroId, out var state) && state.StopAtLoop)
        {
            state.StopAtLoop = false;
            state.CancellationSource.Cancel();
            state.Macro.State = MacroState.Completed;
        }
    }

    /// <inheritdoc/>
    public void PauseAtNextLoop(string macroId)
    {
        if (_macroStates.TryGetValue(macroId, out var state))
        {
            state.PauseAtLoop = true;
            state.StopAtLoop = false;
        }
    }

    /// <inheritdoc/>
    public void StopAtNextLoop(string macroId)
    {
        if (_macroStates.TryGetValue(macroId, out var state))
        {
            state.PauseAtLoop = false;
            state.StopAtLoop = true;
        }
    }
    #endregion

    private bool MissingRequiredPlugins(IMacro macro, out List<string> missingPlugins)
    {
        missingPlugins = [.. macro.Metadata.PluginDependecies.Where(dep => !dep.IsNullOrEmpty() && !Svc.PluginInterface.InstalledPlugins.Any(ip => ip.InternalName == dep && ip.IsLoaded))];
        return missingPlugins.Count > 0;
    }

    /// <summary>
    /// Checks if all dependencies for a macro are available and downloads them if needed.
    /// </summary>
    /// <param name="macro">The macro to check dependencies for.</param>
    /// <returns>A tuple containing whether all dependencies are available and a list of missing dependencies.</returns>
    private async Task<(bool areAvailable, List<string> missingDependencies)> AreDependenciesAvailableAsync(IMacro macro)
    {
        var missingDependencies = new List<string>();

        if (macro.Metadata.Dependencies.Count == 0)
            return (true, missingDependencies);

        // Process dependencies in parallel to reduce total time
        var dependencyTasks = macro.Metadata.Dependencies.Select(async dependency =>
        {
            try
            {
                if (!await dependency.IsAvailableAsync())
                {
                    FrameworkLogger.Info($"Dependency {dependency.Name} is not available, attempting to download...");
                    try
                    {
                        await dependency.GetContentAsync();
                        FrameworkLogger.Info($"Successfully downloaded dependency {dependency.Name}");
                    }
                    catch (Exception downloadEx)
                    {
                        FrameworkLogger.Error(downloadEx, $"Failed to download dependency {dependency.Name}");
                        return $"{dependency.Name} ({dependency.Source}) - Download failed: {downloadEx.Message}";
                    }
                }

                if (!await dependency.IsAvailableAsync())
                    return $"{dependency.Name} ({dependency.Source}) - Not available after download attempt";

                return null; // Success
            }
            catch (Exception ex)
            {
                FrameworkLogger.Error(ex, $"Error checking availability of dependency {dependency.Name}");
                return $"{dependency.Name} ({dependency.Source}) - Error: {ex.Message}";
            }
        });

        var results = await Task.WhenAll(dependencyTasks);
        missingDependencies.AddRange(results.Where(r => r != null)!);

        return (missingDependencies.Count == 0, missingDependencies);
    }

    /// <summary>序列化所有壓制與還原，也保護 <see cref="_suppressionCounts"/> 與每一輪的壓制名單。</summary>
    private readonly SemaphoreSlim _suppressionLock = new(1, 1);

    /// <summary>每個插件目前被幾輪巨集壓著：第一輪才真的壓制、最後一輪放手才還原。</summary>
    private readonly Dictionary<string, int> _suppressionCounts = [];

    /// <summary>讓這一輪的插件壓制對上它現在的狀態：執行中＝壓著，暫停、結束或插件卸載＝放開；已經對上就什麼都不做。</summary>
    /// <remarks>
    /// 契約：一輪只放開自己真的壓成功的，所以還原永遠與壓制成對，呼叫幾次、先後順序都不影響結果。
    /// 🔴 還原在卸載期<b>刻意不短路</b>：TextAdvance 的外部控制不會到期也不偵測租用者消失，
    /// 不還原就靜默停擺到使用者自己去設定頁按取消為止。
    /// </remarks>
    private async Task SyncPluginStates(MacroExecutionState run)
    {
        await _suppressionLock.WaitAsync();
        try
        {
            var suppress = !run.Finished && run.PauseEvent.IsSet && !_disposeCts.IsCancellationRequested;
            if (suppress && run.SuppressedPlugins.Count == 0)
            {
                foreach (var name in run.Macro.Metadata.PluginsToDisable.Distinct())
                {
                    if (!_disableablePlugins.TryGetValue(name, out var plugin))
                    {
                        FrameworkLogger.Warning($"Plugin {name} is not registered as disableable");
                        continue;
                    }

                    var holders = _suppressionCounts.GetValueOrDefault(name);
                    if (holders == 0 && !await SwitchPlugin(run.Macro, plugin, false))
                        continue;
                    _suppressionCounts[name] = holders + 1;
                    run.SuppressedPlugins.Add(name);
                }
            }
            else if (!suppress)
            {
                foreach (var name in run.SuppressedPlugins)
                    if (--_suppressionCounts[name] == 0)
                        await SwitchPlugin(run.Macro, _disableablePlugins[name], true);
                run.SuppressedPlugins.Clear();
            }
        }
        finally
        {
            _suppressionLock.Release();
        }
    }

    /// <summary>一個插件失敗不影響其餘插件：不往外擲，回傳有沒有成功。</summary>
    private static async Task<bool> SwitchPlugin(IMacro macro, IDisableable plugin, bool enable)
    {
        var what = enable ? "還原" : "壓制";
        try
        {
            FrameworkLogger.Info($"[{macro.Name}] {(enable ? "Re-enabling" : "Disabling")} plugin {plugin.InternalName}");
            if (enable ? await plugin.EnableAsync() : await plugin.DisableAsync())
                return true;
            FrameworkLogger.Info($"[{macro.Name}] {what} {plugin.InternalName} 沒有成功，其餘插件照常處理");
        }
        catch (Exception ex)
        {
            FrameworkLogger.Info($"[{macro.Name}] {what} {plugin.InternalName} 失敗（{ex.GetType().Name}：{ex.Message}），其餘插件照常處理");
        }
        return false;
    }

    private class MacroExecutionState(IMacro macro, CancellationToken disposing) : IMacroInstance
    {
        public IMacro Macro { get; } = macro;
        public bool PauseAtLoop { get; set; }
        public bool StopAtLoop { get; set; }

        /// <summary>
        /// 這支巨集是被<b>使用者按停</b>的（停止鈕、<c>/snd stop</c>、刪掉巨集、全艦隊急停），
        /// 不是自己跑到結束的。
        /// </summary>
        /// <remarks>
        /// 🔴 設它的是 <see cref="StopMacro"/> 與 <c>RunMacroAsync</c> 攔到刻意停止（含卸載）的分支；必須在把 <c>Macro.State</c> 改成
        /// <c>Completed</c> <b>之前</b>設——那個設定子是<b>同步</b>觸發 <c>StateChanged</c> 的，
        /// 順序反過來的話 <c>OnMacroStateChanged</c> 讀到的還是 <see langword="false"/>，
        /// 而失敗形式是「按停止也會念一句『跑完了』」。
        /// <para>
        /// 📌 <c>CheckLoopStop</c>／<c>OnLoopControlRequested</c>（「跑完這一圈就停」）刻意<b>不</b>設：
        /// 那是使用者事先排好的收工方式，對「人不在鍵盤前」來說就是跑完了。
        /// </para>
        /// </remarks>
        public bool StoppedManually { get; set; }

        /// <summary>引擎回報過這一輪出錯；Lua 引擎出錯後照常返回、不擲例外，收尾靠它分辨「出錯」與「跑完」。</summary>
        public volatile bool Failed;

        /// <summary>這一輪已被停下或跑完，之後晚到的壓制（相依檢查要連網路，可能比巨集本身還慢）不可以再成立。</summary>
        public volatile bool Finished;

        /// <summary>這一輪真的壓著的插件；只在 <c>_suppressionLock</c> 內讀寫。</summary>
        public List<string> SuppressedPlugins { get; } = [];
        public CancellationTokenSource CancellationSource { get; } = CancellationTokenSource.CreateLinkedTokenSource(disposing);
        public ManualResetEventSlim PauseEvent { get; } = new ManualResetEventSlim(true);
        public Task? ExecutionTask { get; set; }

        /// <remarks>
        /// <see cref="PauseEvent"/> 刻意不釋放：引擎可能還在別的執行緒上等它，釋放後那邊擲 <see cref="ObjectDisposedException"/>
        /// （沒用到 <c>WaitHandle</c> 就不持有原生資源）。
        /// </remarks>
        public void Dispose() => CancellationSource.Dispose();
    }

    private void OnEngineError(object? sender, MacroErrorEventArgs e)
    {
        // Lua 出錯只會走到這裡；狀態留給 RunMacroAsync 收尾時設，清理函式與子巨集才照常跑完。
        if (_macroStates.TryGetValue(e.MacroId, out var state))
            state.Failed = true;
        HeldKeys.ReleaseFor(e.MacroId);
        MacroError?.Invoke(this, e);
    }

    private void OnMacroStateChanged(object? sender, MacroStateChangedEventArgs e)
    {
        MacroStateChanged?.Invoke(sender, e);

        if (e.NewState is MacroState.Completed or MacroState.Error)
        {
            // 必須在移除 _macroStates 之前：否則另一條執行緒的啟動會把這一輪當成「已經在跑」而不是排隊等它收完。
            _runGate.MarkEnding(e.MacroId);

            if (sender is TemporaryMacro temp)
            {
                if (e.NewState == MacroState.Error)
                {
                    var rootParent = _hierarchyManager.GetRootParentMacro(temp.Id);
                    if (rootParent is { } parentMacro)
                        parentMacro.State = MacroState.Error;
                }
                _hierarchyManager.UnregisterTemporaryMacro(e.MacroId);
                temp.StateChanged -= OnMacroStateChanged;
            }

            var hadState = _macroStates.Remove(e.MacroId, out var state);
            var stoppedManually = state?.StoppedManually ?? false;
            var macroName = state?.Macro.Name;
            if (hadState && state != null)
            {
                UnregisterFunctionTriggers(state.Macro);
                state.CancellationSource.Cancel();
                state.CancellationSource.Dispose();
                state.Macro.StateChanged -= OnMacroStateChanged;
                state.Macro.ContentChanged -= OnMacroContentChanged;
            }

            _enginesByMacroId.Remove(e.MacroId, out _);

            NotifyTataruPraise(sender, e, hadState, stoppedManually, macroName);

            // 與塔塔露通知同一組去重閘門：子巨集不響、同一支巨集的第二個結束事件不響。
            if (e.NewState == MacroState.Error && hadState && sender is not TemporaryMacro)
                ErrorBeep.TryPlay();
        }
    }

    /// <summary>
    /// 巨集結束時請「塔塔露誇獎」念一句。
    /// </summary>
    /// <param name="sender">觸發狀態變更的巨集物件。</param>
    /// <param name="e">狀態變更事件。</param>
    /// <param name="hadState">這一次狀態變更有沒有真的從 <c>_macroStates</c> 取下一筆執行狀態。</param>
    /// <param name="stoppedManually">是不是被使用者按停的（見 <c>MacroExecutionState.StoppedManually</c>）。</param>
    /// <param name="macroName">巨集名稱，只寫進記錄。</param>
    /// <remarks>
    /// 🔴 本外掛對「巨集跑完了」<b>沒有任何使用者看得見的輸出</b>（<see cref="MacroStateChanged"/>
    /// 在整個外掛裡一個訂閱端都沒有），所以掛著巨集離開鍵盤的人根本不知道它結束了。這裡補上聲音。
    /// <para>
    /// 🔴 三道閘門，缺一就會變成洗版或報錯事：
    /// ①<b>子巨集不算</b>（<c>sender is TemporaryMacro</c>）：一支巨集裡可能跑幾十次，子巨集出錯也已經傳播成母巨集的 <c>Error</c>。
    /// ②<b>沒取到執行狀態就不算</b>（<paramref name="hadState"/>）：巨集出錯時會先走一次 <c>Error</c>（那一次把狀態取下來了），
    /// <c>RunMacroAsync</c> 收尾可能再設一次 <c>Completed</c> ⇒ 同一支巨集會連續來兩個事件；第二次取不到狀態，拿它當去重的判準。
    /// ③<b>使用者按停不算</b>（<paramref name="stoppedManually"/>）：那時候人就在鍵盤前面。「跑完這一圈就停」<b>不</b>設這個旗標，它算跑完。
    /// </para>
    /// <para>
    /// 📌 出錯走的是「需要幫忙」情境、不是「巨集完成」——兩件事念同一句話等於沒講。
    /// ⚠️ 這條路徑常常在<b>執行緒池</b>上（<c>await state.ExecutionTask</c> 之後），
    /// 排到 framework 執行緒是 <see cref="TataruPraiseIPC"/> 內部做的。
    /// </para>
    /// </remarks>
    private static void NotifyTataruPraise(object? sender, MacroStateChangedEventArgs e, bool hadState, bool stoppedManually, string? macroName)
    {
        if (sender is TemporaryMacro) return;
        if (!hadState) return;

        var name = macroName ?? e.MacroId;

        if (e.NewState == MacroState.Error)
        {
            TataruPraiseIPC.TryPraiseMacroError($"巨集「{name}」出錯停下");
            return;
        }

        if (stoppedManually) return;

        TataruPraiseIPC.TryPraiseMacroDone($"巨集「{name}」跑完");
    }

    private void OnMacroContentChanged(object? sender, MacroContentChangedEventArgs e)
    {
        FrameworkLogger.Debug($"Macro content changed for {e.MacroId}, invalidating function cache");
        InvalidateFunctionCache(e.MacroId);
    }

    #region Triggers
    private void OnTriggerEventOccurred(object? sender, TriggerEventArgs e)
    {
        if (sender is IMacro macro)
        {
            if (macro is ConfigMacro && C.GetMacro(macro.Id) is null) // orphaned ConfigMacro
            {
                // don't run triggers for orphaned macros, unregister them
                FrameworkLogger.Warning($"Skipping trigger event {e.EventType} for deleted macro {macro.Name} ({macro.Id}); unregistering orphaned triggers");
                _triggerEventManager.UnregisterAllTriggers(macro);
                return;
            }

            // 唯一的「觸發器啟動巨集」入口：總開關關著就到此為止。
            if (!C.AllowTriggerAutoRun)
            {
                LogTriggerBlockedOnce(macro, e.EventType);
                return;
            }

            if (_macroStates.ContainsKey(macro.Id))
            {
                FrameworkLogger.Debug($"Skipping trigger event for macro {macro.Name} - cannot start");
                _postProcessRuns?.Add(_runGate.WhenFinished(macro.Id));
                return;
            }

            if (macro is TemporaryMacro tempMacro)
            {
                FrameworkLogger.Verbose($"Processing temporary macro {macro.Id}");
                FrameworkLogger.Verbose($"Subscribing to state changes for temporary macro {macro.Id}");
                macro.StateChanged += OnMacroStateChanged;
            }

            var start = StartMacro(macro, e);
            _postProcessRuns?.Add(FollowRun(macro.Id, start));
        }
    }

    /// <summary>啟動被拒（缺插件、設定不合格、閘門拒絕）時 <paramref name="start"/> 會提早完成，這時若同一支巨集還有一輪在跑就等它。</summary>
    private async Task FollowRun(string macroId, Task start)
    {
        await start;
        await _runGate.WhenFinished(macroId);
    }

    /// <summary>
    /// Handles function execution requests from trigger events.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The function execution request event arguments.</param>
    private void OnFunctionExecutionRequested(object? sender, FunctionExecutionRequestedEventArgs e)
    {
        try
        {
            if (GetEngineForMacro(e.MacroId) is not NLuaMacroEngine nluaEngine || nluaEngine.GetLuaEnvironment(e.MacroId) is not Lua lua)
            {
                FrameworkLogger.Debug($"Skipping function {e.FunctionName} for macro {e.MacroId} - Lua environment not available"); // maybe error?
                return;
            }

            if (C.GetMacro(e.MacroId) is { State: MacroState.Running } macro)
            {
                // Check if the function exists in the Lua environment before trying to call it
                // This happens the first few frames if you have a trigger like OnUpdate
                try
                {
                    var exists = lua.DoString($"return {e.FunctionName} ~= nil")[0] as bool?;
                    if (exists != true)
                    {
                        FrameworkLogger.Debug($"Skipping function {e.FunctionName} for macro {e.MacroId} - function not yet defined in Lua environment");
                        return;
                    }
                }
                catch
                {
                    FrameworkLogger.Debug($"Skipping function {e.FunctionName} for macro {e.MacroId} - function not yet defined in Lua environment");
                    return;
                }

                FrameworkLogger.Verbose($"Executing function {e.FunctionName} in macro {macro.Name}");
                lua.SetTriggerEventData(e.TriggerArgs);
                lua.DoString($"{e.FunctionName}()"); // call in the parent's lua state
            }
            else
                FrameworkLogger.Debug($"Skipping function {e.FunctionName} for stopped macro {e.MacroId}");
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error($"Error executing function {e.FunctionName} for macro {e.MacroId}: {ex}");
        }
    }

    private void SubscribeToTriggerEvents()
    {
        foreach (var macro in C.Macros)
        {
            foreach (var triggerEvent in macro.Metadata.TriggerEvents)
                SubscribeToTriggerEvent(macro, triggerEvent);

            macro.ContentChanged += OnMacroContentChanged;
        }

        Svc.Framework.Update += OnFrameworkUpdate;
        Svc.Condition.ConditionChange += OnConditionChange;
        Svc.ClientState.TerritoryChanged += OnTerritoryChanged;
        Svc.Chat.ChatMessage += OnChatMessage;
        Svc.ClientState.Login += OnLogin;
        Svc.ClientState.Logout += OnLogout;
        Svc.DutyState.DutyStarted += OnDutyStarted;
        Svc.DutyState.DutyWiped += OnDutyWiped;
        Svc.DutyState.DutyCompleted += OnDutyCompleted;
    }

    private HashSet<string> _activePlugins = [];
    private bool _activePluginsBaselineStale;
    private long _combatStart = 0;
    private void OnFrameworkUpdate(IFramework framework)
    {
        if (_triggerNoticePending && Svc.ClientState.IsLoggedIn)
            ShowTriggerNoticeOnce();

        if (Svc.Condition[ConditionFlag.InCombat])
        {
            if (_combatStart == 0)
            {
                _combatStart = DateTime.Now.Ticks;
                var startTimestamp = _combatStart;
                var opponents = Svc.Objects.Where(o => o.TargetObjectId == Player.Object.GameObjectId).Select(o => new EntityWrapper(o));
                _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnCombatStart, new { startTimestamp, opponents });
                FrameworkLogger.Verbose($"Combat started against {string.Join(", ", opponents.Select(o => o.Name))} at {startTimestamp}");
            }
        }
        else
        {
            if (_combatStart != 0)
            {
                var endTimestamp = DateTime.Now.Ticks;
                var duration = TimeSpan.FromTicks(endTimestamp - _combatStart).TotalSeconds;
                _combatStart = 0;
                _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnCombatEnd, new { endTimestamp, duration });
                FrameworkLogger.Verbose($"Combat ended at {endTimestamp} in {duration:F2} seconds");
            }
        }

        if (_triggerEventManager.EventHandlers.TryGetValue(TriggerEvent.OnActivePluginsChanged, out var pluginHandlers) && pluginHandlers.Count > 0)
            TrackActivePlugins();
        else
            _activePluginsBaselineStale = true;

        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnUpdate);
    }

    /// <summary>
    /// 沒有巨集訂閱 OnActivePluginsChanged 時整段不跑（每幀抓插件清單的配置量），
    /// 之後第一次有人訂閱時只把當下清單記成基準、不發事件。
    /// </summary>
    private void TrackActivePlugins()
    {
        var lastActivePlugins = _activePlugins;
        var currentActivePlugins = Svc.PluginInterface.InstalledPlugins.Where(p => p.IsLoaded).Select(p => p.InternalName).ToHashSet();
        _activePlugins = currentActivePlugins;
        if (_activePluginsBaselineStale)
        {
            _activePluginsBaselineStale = false;
            return;
        }

        lastActivePlugins.SymmetricExceptWith(currentActivePlugins);
        if (lastActivePlugins.Count > 0)
        {
            var diffs = new List<PluginWrapper>();
            lastActivePlugins.Where(currentActivePlugins.Contains).ToList().ForEach(plugin => diffs.Add(new PluginWrapper() { Name = plugin, IsLoaded = true }));
            lastActivePlugins.Where(plugin => !currentActivePlugins.Contains(plugin)).ToList().ForEach(plugin => diffs.Add(new PluginWrapper() { Name = plugin, IsLoaded = false }));
            var eventData = new Dictionary<string, object> { { "changedPlugins", diffs } };
            _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnActivePluginsChanged, new { eventData });
            FrameworkLogger.Verbose($"[{nameof(TriggerEvent.OnActivePluginsChanged)}] fired [{string.Join(", ", diffs)}]");
        }
    }

    private record class PluginWrapper
    {
        public required string Name;
        public bool IsLoaded;
        public override string ToString() => $"{Name}: {IsLoaded}";
    }

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        var eventData = new Dictionary<string, object> { { "flag", flag }, { "value", value } };
        FrameworkLogger.Verbose($"[{nameof(OnConditionChange)}] fired [{flag}, {value}]");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnConditionChange, eventData);
    }

    private void OnTerritoryChanged(ushort territoryType)
    {
        var eventData = new Dictionary<string, object> { { "territoryType", territoryType } };
        FrameworkLogger.Verbose($"[{nameof(OnTerritoryChanged)}] fired [{territoryType}]");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnTerritoryChange, eventData);
    }

    private void OnChatMessage(XivChatType type, int timestamp, ref SeString sender, ref SeString message, ref bool isHandled)
    {
        // 沒有巨集在聽 OnChatMessage 時不組參數表（RaiseTriggerEvent 本來就會直接返回）；有人聽時給的參數與原本逐項相同。
        if (FrameworkLogger.VerboseEnabled)
            FrameworkLogger.Verbose($"[{nameof(OnChatMessage)}] fired [{type}, {timestamp}, {sender}, {message}, {isHandled}]");
        if (!_triggerEventManager.EventHandlers.TryGetValue(TriggerEvent.OnChatMessage, out var chatHandlers) || chatHandlers.Count == 0)
            return;

        var eventData = new Dictionary<string, object>(5) { { "type", type }, { "timestamp", timestamp }, { "sender", sender.TextValue }, { "message", message.TextValue }, { "isHandled", isHandled } };
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnChatMessage, eventData);
    }

    private void OnLogin()
    {
        FrameworkLogger.Verbose($"[{nameof(OnLogin)}] fired");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnLogin);
    }

    private void OnLogout(int type, int code)
    {
        var eventData = new Dictionary<string, object> { { "type", type }, { "code", code } };
        FrameworkLogger.Verbose($"[{nameof(OnLogout)}] fired [{type}, {code}]");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnLogout, eventData);
    }

    private void OnDutyStarted(object? sender, ushort e)
    {
        FrameworkLogger.Verbose($"[{nameof(OnDutyStarted)}] fired [{e}]");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnDutyStarted);
    }

    private void OnDutyWiped(object? sender, ushort e)
    {
        FrameworkLogger.Verbose($"[{nameof(OnDutyWiped)}] fired [{e}]");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnDutyWiped);
    }

    private void OnDutyCompleted(object? sender, ushort e)
    {
        FrameworkLogger.Verbose($"[{nameof(OnDutyCompleted)}] fired [{e}]");
        _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnDutyCompleted);
    }

    private void CheckCharacterPostProcess(IMacro macro)
    {
        // 總開關關著就不向 AutoRetainer 登記：登記了卻不跑巨集，AutoRetainer 會一直等它結束。
        if (!C.AllowTriggerAutoRun)
        {
            LogTriggerBlockedOnce(macro, TriggerEvent.OnAutoRetainerCharacterPostProcess);
            return;
        }

        if (C.ARCharacterPostProcessExcludedCharacters.Any(x => x == Svc.PlayerState.ContentId))
        {
            FrameworkLogger.Info($"Skipping post process macro {macro.Name} for current character.");
            return;
        }

        // AutoRetainer 是在同一次框架更新裡把登記表清空、再一口氣「同步」廣播給所有訂閱者的
        // （TaskPostprocessCharacterIPC 的第一個任務裡 Clear() 之後直接 SendMessage），
        // 所以「同一次框架更新」正好就是一輪登記的範圍。
        var tick = Svc.Framework.LastUpdateUTC;
        if (_arCharacterPostProcessRequestedTick == tick)
        {
            FrameworkLogger.Info($"這一輪已經向 AutoRetainer 登記過角色後處理，巨集 {macro.Name} 不再重複登記（一次登記就涵蓋所有已訂閱的巨集，它照樣會被執行）。");
            return;
        }

        try
        {
            _arApis[macro.Id].RequestCharacterPostprocess();
            _arCharacterPostProcessRequestedTick = tick;
        }
        catch (TargetInvocationException ex)
        {
            // 🔴 AutoRetainer 的提供端實作自己擲的例外，會被 Dalamud CallGate 的 DynamicInvoke
            //    包成 TargetInvocationException —— 慣用的 catch (IpcError) 攔不到它。
            //    這裡只攔這一種（不要裸 catch (Exception)，那會連該炸的東西一起吞掉），
            //    而且不靜默：登記被拒一定要讓使用者在 log 上看得見。
            _arCharacterPostProcessRequestedTick = tick;
            FrameworkLogger.Info($"AutoRetainer 拒絕了巨集 {macro.Name} 的角色後處理登記：{ex.InnerException?.Message ?? ex.Message}。若本插件這一輪已經登記過，該巨集仍然會被執行。");
        }
    }

    /// <summary>
    /// 一輪角色後處理：觸發全部已訂閱的巨集，等它們都收完（沒啟動成的立刻算收完），再通知 AutoRetainer 一次。
    /// </summary>
    /// <remarks>
    /// 契約：這個插件向 AutoRetainer 登記過的每一輪，只在這裡、恰好通知一次結束。AutoRetainer 會無限期等這個通知，
    /// 提早通知則會在其他巨集還在跑時換角色。
    /// </remarks>
    private async Task DoCharacterPostProcess(AutoRetainerApi arApi)
    {
        var round = Svc.Framework.LastUpdateUTC;
        if (_arCharacterPostProcessRound == round)
            return;
        _arCharacterPostProcessRound = round;

        var runs = new List<Task>();
        try
        {
            if (C.ARCharacterPostProcessExcludedCharacters.Any(x => x == Svc.PlayerState.ContentId))
            {
                FrameworkLogger.Info("Skipping post process macros for current character.");
                return;
            }

            FrameworkLogger.Info("Executing post process macros for current character.");
            var eventData = new Dictionary<string, object> { { "Id", Svc.PlayerState.ContentId }, { "Name", Svc.Objects.LocalPlayer?.Name.TextValue ?? string.Empty } };
            _postProcessRuns = runs;
            try
            {
                _ = _triggerEventManager.RaiseTriggerEvent(TriggerEvent.OnAutoRetainerCharacterPostProcess, eventData);
            }
            finally
            {
                _postProcessRuns = null;
            }

            await Task.WhenAll(runs);
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error(ex, "Character post process macros ended with an error");
        }
        finally
        {
            // 這一輪還沒收完 AutoRetainer 就開了下一輪：結束由下一輪通知，這裡送出會提早放行。
            if (_arCharacterPostProcessRound == round)
                NotifyCharacterPostProcessFinished(arApi, runs.Count);
        }
    }

    private static void NotifyCharacterPostProcessFinished(AutoRetainerApi arApi, int macroCount)
    {
        try
        {
            FrameworkLogger.Info($"Character post process finished ({macroCount} macro(s)), calling FinishCharacterPostProcess()");
            arApi.FinishCharacterPostProcess();
        }
        catch (Exception ex)
        {
            FrameworkLogger.Warning($"通知 AutoRetainer 角色後處理結束失敗：{ex.InnerException?.Message ?? ex.Message}");
        }
    }

    private void OnMacroControlRequested(object? sender, MacroControlEventArgs e)
    {
        FrameworkLogger.Verbose($"Received MacroControlRequested event for macro {e.MacroId} with control type {e.ControlType}");

        if (e.ControlType == MacroControlType.Start)
        {
            if (_macroStates.ContainsKey(e.MacroId))
            {
                FrameworkLogger.Debug($"Skipping start request for macro {e.MacroId} - already running");
                return;
            }

            if (C.GetMacro(e.MacroId) is { } macro)
            {
                FrameworkLogger.Info($"Starting macro {e.MacroId}");
                _ = StartMacro(macro);
            }
            else if (sender is IMacroEngine engine && engine.GetTemporaryMacro(e.MacroId) is { } tempMacro)
            {
                FrameworkLogger.Verbose($"Starting temporary macro {e.MacroId}");
                FrameworkLogger.Verbose($"Subscribing to state changes for temporary macro {e.MacroId}");
                tempMacro.StateChanged += OnMacroStateChanged;
                _ = StartMacro(tempMacro);
            }
            else
                FrameworkLogger.Warning($"Could not find macro {e.MacroId} to start");
        }
        else if (e.ControlType == MacroControlType.Stop)
            StopMacro(e.MacroId);
    }

    private void OnMacroStepCompleted(object? sender, MacroStepCompletedEventArgs e)
        => FrameworkLogger.Verbose($"Macro step completed for {e.MacroId}: {e.StepIndex}/{e.TotalSteps}");

    private void OnLoopControlRequested(object? sender, LoopControlEventArgs e)
    {
        if (_macroStates.TryGetValue(e.MacroId, out var state))
        {
            if (e.ControlType == LoopControlType.Pause && state.PauseAtLoop)
            {
                state.PauseAtLoop = false;
                state.PauseEvent.Reset();
                state.Macro.State = MacroState.Paused;
            }
            else if (e.ControlType == LoopControlType.Stop && state.StopAtLoop)
            {
                state.StopAtLoop = false;
                state.CancellationSource.Cancel();
                state.Macro.State = MacroState.Completed;
            }
        }
    }

    private void OnMacroExecutionRequested(object? sender, MacroExecutionRequestedEventArgs e)
    {
        FrameworkLogger.Verbose($"Received macro execution request for {e.Macro.Name}");

        if (_macroStates.ContainsKey(e.Macro.Id))
        {
            FrameworkLogger.Debug($"Skipping execution request for macro {e.Macro.Name} - already running");
            return;
        }

        if (e.Macro is TemporaryMacro tempMacro)
        {
            FrameworkLogger.Verbose($"Subscribing to state changes for temporary macro {tempMacro.Id}");
            tempMacro.StateChanged += OnMacroStateChanged;
        }

        _ = StartMacro(e.Macro, e.LoopCount, e.TriggerArgs);
    }
    #endregion

    /// <inheritdoc/>
    public void Dispose()
    {
        _nativeEngine.MacroError -= OnEngineError;
        _luaEngine.MacroError -= OnEngineError;
        _triggerEventManager.TriggerEventOccurred -= OnTriggerEventOccurred;

        _nativeEngine.MacroControlRequested -= OnMacroControlRequested;
        _luaEngine.MacroControlRequested -= OnMacroControlRequested;
        _nativeEngine.MacroStepCompleted -= OnMacroStepCompleted;
        _luaEngine.MacroStepCompleted -= OnMacroStepCompleted;

        _nativeEngine.MacroExecutionRequested -= OnMacroExecutionRequested;
        _luaEngine.MacroExecutionRequested -= OnMacroExecutionRequested;

        _nativeEngine.LoopControlRequested -= OnLoopControlRequested;
        _luaEngine.LoopControlRequested -= OnLoopControlRequested;

        _runGate.CancelAllPending();
        // 先清空再取消：取消會就地跑完某些輪的收尾，那時還查得到執行狀態就會念一句「跑完」。
        _macroStates.Clear();
        _enginesByMacroId.Clear();
        try
        {
            _disposeCts.Cancel();
            _luaEngine.StopDetached();
        }
        catch (Exception ex)
        {
            FrameworkLogger.Warning($"Cancelling running macros on dispose failed: {ex.Message}");
        }

        HeldKeys.ReleaseFor();
        C.Macros.ForEach(m => m.ContentChanged -= OnMacroContentChanged);

        Svc.Framework.Update -= OnFrameworkUpdate;
        Svc.Condition.ConditionChange -= OnConditionChange;
        Svc.ClientState.TerritoryChanged -= OnTerritoryChanged;
        Svc.Chat.ChatMessage -= OnChatMessage;
        Svc.ClientState.Login -= OnLogin;
        Svc.ClientState.Logout -= OnLogout;
        Svc.DutyState.DutyStarted -= OnDutyStarted;
        Svc.DutyState.DutyWiped -= OnDutyWiped;
        Svc.DutyState.DutyCompleted -= OnDutyCompleted;

        _nativeEngine.Dispose();
        _luaEngine.Dispose();
        _arApis.Values.Each(a => a.Dispose());
        _arApis.Clear();

        _triggerEventManager.Dispose();
    }

    /// <inheritdoc/>
    public IMacroEngine? GetEngineForMacro(string macroId) => _enginesByMacroId.TryGetValue(macroId, out var engine) ? engine : null;
}
