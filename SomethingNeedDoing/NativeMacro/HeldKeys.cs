using Dalamud.Game.ClientState.Keys;
using ECommons.Automation;
using SomethingNeedDoing.Core.Interfaces;
using System.Collections.Concurrent;

namespace SomethingNeedDoing.NativeMacro;

/// <summary>記住 <c>/hold</c> 還按著哪些鍵、是哪支巨集按的，巨集被停下時補放開。</summary>
/// <remarks>
/// 契約：巨集自己跑完<b>不</b>放開，也不再記得——單獨一行 <c>/hold W</c> 就是要一直按著，等另一支 <c>/release W</c>；
/// 還記著的話，之後「全部停止」會把使用者自己正按著的同一個鍵也放掉。
/// 送按鍵會等遊戲的主執行緒處理，所以這裡不用鎖，免得兩邊互等。
/// </remarks>
public static class HeldKeys
{
    private static readonly ConcurrentDictionary<VirtualKey, IMacro> _held = [];

    public static void Hold(IMacro macro, VirtualKey key, VirtualKey[] modifiers)
    {
        if (!WindowsKeypress.SendKeyHold(key, modifiers)) return;
        foreach (var k in modifiers.Append(key))
            _held[k] = macro;
    }

    public static void Release(VirtualKey key, VirtualKey[] modifiers)
    {
        WindowsKeypress.SendKeyRelease(key, modifiers);
        foreach (var k in modifiers.Append(key))
            _held.TryRemove(k, out _);
    }

    /// <summary>這支巨集（含它起的內容）按著的鍵不再歸我們管，鍵照樣按著。</summary>
    public static void Forget(string macroId)
    {
        foreach (var (key, owner) in _held)
            if (Chain(owner).Any(m => m.Id == macroId))
                _held.TryRemove(key, out _);
    }

    /// <summary>放開這支巨集（含它起的內容）還按著的鍵；不給 Id 就全部放開。</summary>
    public static void ReleaseFor(string? macroId = null)
    {
        // 遊戲關閉時主執行緒可能正等著插件卸載，這時送按鍵會互等；反正遊戲要關了，不必放開。
        if (_held.IsEmpty || FrameworkUnloadGuard.ShouldSkip("放開按著的鍵")) return;
        foreach (var (key, owner) in _held)
        {
            if (macroId != null && Chain(owner).All(m => m.Id != macroId) || !_held.TryRemove(key, out _)) continue;
            WindowsKeypress.SendKeyRelease(key, null);
            FrameworkLogger.Info($"巨集「{Chain(owner).Last().Name}」停下時還按著 {key}，已經放開");
        }
    }

    /// <summary>自己、起它的巨集……一路到使用者存的那一支。</summary>
    private static IEnumerable<IMacro> Chain(IMacro? macro)
    {
        for (; macro != null; macro = (macro as TemporaryMacro)?.Parent)
            yield return macro;
    }
}
