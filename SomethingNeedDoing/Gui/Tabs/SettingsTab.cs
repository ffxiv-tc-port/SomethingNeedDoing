using Dalamud.Game.Text;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ECommons.ImGuiMethods;
using ECommons.LanguageHelpers;
using SomethingNeedDoing.Gui.Modals;

namespace SomethingNeedDoing.Gui.Tabs;
public static class SettingsTab
{
    // 有官方或既有繁中翻譯依據的聊天頻道才收錄；沒收錄的成員(例如 SystemError、CrossParty)
    // 交給 ECommons EnumCombo 的內建 fallback 顯示原始英文成員名,避免猜錯造成誤導。
    private static readonly Dictionary<XivChatType, string> ChatTypeNames = new()
    {
        [XivChatType.None] = "None".Loc(),
        [XivChatType.Debug] = "Debug".Loc(),
        [XivChatType.Urgent] = "Urgent".Loc(),
        [XivChatType.Notice] = "Notice".Loc(),
        [XivChatType.Say] = "Say".Loc(),
        [XivChatType.Shout] = "Shout".Loc(),
        [XivChatType.TellOutgoing] = "Tell (Outgoing)".Loc(),
        [XivChatType.TellIncoming] = "Tell (Incoming)".Loc(),
        [XivChatType.Party] = "Party".Loc(),
        [XivChatType.Alliance] = "Alliance".Loc(),
        [XivChatType.Ls1] = "Linkshell 1".Loc(),
        [XivChatType.Ls2] = "Linkshell 2".Loc(),
        [XivChatType.Ls3] = "Linkshell 3".Loc(),
        [XivChatType.Ls4] = "Linkshell 4".Loc(),
        [XivChatType.Ls5] = "Linkshell 5".Loc(),
        [XivChatType.Ls6] = "Linkshell 6".Loc(),
        [XivChatType.Ls7] = "Linkshell 7".Loc(),
        [XivChatType.Ls8] = "Linkshell 8".Loc(),
        [XivChatType.FreeCompany] = "Free Company".Loc(),
        [XivChatType.NoviceNetwork] = "Novice Network".Loc(),
        [XivChatType.CustomEmote] = "Custom Emotes".Loc(),
        [XivChatType.StandardEmote] = "Standard Emotes".Loc(),
        [XivChatType.Yell] = "Yell".Loc(),
        [XivChatType.PvPTeam] = "PvP Team".Loc(),
        [XivChatType.CrossLinkShell1] = "Crossworld Linkshell 1".Loc(),
        [XivChatType.CrossLinkShell2] = "Crossworld Linkshell 2".Loc(),
        [XivChatType.CrossLinkShell3] = "Crossworld Linkshell 3".Loc(),
        [XivChatType.CrossLinkShell4] = "Crossworld Linkshell 4".Loc(),
        [XivChatType.CrossLinkShell5] = "Crossworld Linkshell 5".Loc(),
        [XivChatType.CrossLinkShell6] = "Crossworld Linkshell 6".Loc(),
        [XivChatType.CrossLinkShell7] = "Crossworld Linkshell 7".Loc(),
        [XivChatType.CrossLinkShell8] = "Crossworld Linkshell 8".Loc(),
        [XivChatType.Echo] = "Echo".Loc(),
        [XivChatType.SystemMessage] = "System Message".Loc(),
        [XivChatType.GatheringSystemMessage] = "Gathering System Message".Loc(),
        [XivChatType.ErrorMessage] = "Error Message".Loc(),
        [XivChatType.NPCDialogue] = "NPC Dialogue".Loc(),
        [XivChatType.NPCDialogueAnnouncements] = "NPC Dialogue (Announcements)".Loc(),
        [XivChatType.RetainerSale] = "Retainer Sale".Loc(),
    };

    public static void DrawTab()
    {
        using var _ = ImRaii.Child("SettingsTab", Vector2.Create(-1), false);

        ImGuiUtils.Section("General Settings".Loc(), () =>
        {
            var chatChannel = C.ChatType;
            // "###ChatType" keeps the ImGui id (and ECommons' EnumComboSearch dictionary
            // key) language-independent; only the visible label is translated.
            if (ImGuiEx.EnumCombo("ChatType".Loc() + "###ChatType", ref chatChannel, names: ChatTypeNames))
            {
                C.ChatType = chatChannel;
                C.Save();
            }

            var errorChannel = C.ErrorChatType;
            if (ImGuiEx.EnumCombo("ErrorChatType".Loc() + "###ErrorChatType", ref errorChannel, names: ChatTypeNames))
            {
                C.ErrorChatType = errorChannel;
                C.Save();
            }

            var propagatePause = C.PropagateControlsToChildren;
            if (ImGui.Checkbox("Propagate Controls to Child Macros".Loc(), ref propagatePause))
            {
                C.PropagateControlsToChildren = propagatePause;
                C.Save();
            }
            ImGuiEx.Tooltip("When enabled, pausing, resuming and stopping macros will also pause, resume and stop the child macros.".Loc());

            var praiseDone = C.TataruPraiseOnMacroComplete;
            if (ImGui.Checkbox("Have Tataru speak when a macro finishes".Loc(), ref praiseDone))
            {
                C.TataruPraiseOnMacroComplete = praiseDone;
                C.Save();
            }
            ImGuiEx.Tooltip("Requires the TataruPraise plugin. Only fires when a macro runs to its end by itself; stopping it yourself and child macros started by /runmacro stay silent.".Loc());

            var praiseError = C.TataruPraiseOnMacroError;
            if (ImGui.Checkbox("Have Tataru speak when a macro stops on an error".Loc(), ref praiseError))
            {
                C.TataruPraiseOnMacroError = praiseError;
                C.Save();
            }
            ImGuiEx.Tooltip("Requires the TataruPraise plugin. Uses its \"need help\" line rather than the \"macro finished\" one.".Loc());

            var allowTriggers = C.AllowTriggerAutoRun;
            if (ImGui.Checkbox("Allow triggers to run macros automatically".Loc(), ref allowTriggers))
            {
                C.AllowTriggerAutoRun = allowTriggers;
                C.Save();
            }
            ImGuiEx.Tooltip("When off, no trigger ticked in a macro's settings (login, territory change, AutoRetainer post process, ...) will start that macro; the ticks are kept. Macros you start yourself are not affected.".Loc());
        });

        ImGuiUtils.Section("Crafting Settings".Loc(), () =>
        {
            var craftSkip = C.CraftSkip;
            if (ImGui.Checkbox("Skip craft actions when not crafting".Loc(), ref craftSkip))
            {
                C.CraftSkip = craftSkip;
                C.Save();
            }

            var smartWait = C.SmartWait;
            if (ImGui.Checkbox("Smart wait for crafting actions".Loc(), ref smartWait))
            {
                C.SmartWait = smartWait;
                C.Save();
            }

            var qualitySkip = C.QualitySkip;
            if (ImGui.Checkbox("Skip quality increasing actions when at 100% HQ chance".Loc(), ref qualitySkip))
            {
                C.QualitySkip = qualitySkip;
                C.Save();
            }

            var loopTotal = C.LoopTotal;
            if (ImGui.Checkbox("Count /loop number as total iterations".Loc(), ref loopTotal))
            {
                C.LoopTotal = loopTotal;
                C.Save();
            }

            var loopEcho = C.LoopEcho;
            if (ImGui.Checkbox("Always echo /loop commands".Loc(), ref loopEcho))
            {
                C.LoopEcho = loopEcho;
                C.Save();
            }

            var useCraftLoopTemplate = C.UseCraftLoopTemplate;
            if (ImGui.Checkbox("Use CraftLoop template".Loc(), ref useCraftLoopTemplate))
            {
                C.UseCraftLoopTemplate = useCraftLoopTemplate;
                C.Save();
            }

            if (useCraftLoopTemplate)
            {
                var craftLoopTemplate = C.CraftLoopTemplate;
                if (ImGui.InputTextMultiline("CraftLoop Template".Loc(), ref craftLoopTemplate, 1000, new Vector2(0, 100)))
                {
                    C.CraftLoopTemplate = craftLoopTemplate;
                    C.Save();
                }
            }
            else
            {
                // 下面三項只有不用範本時引擎才讀（NativeMacroEngine.ModifyMacroForCraftLoop），範本模式照範本內容跑。
                var craftLoopFromRecipeNote = C.CraftLoopFromRecipeNote;
                using (ImRaii.Disabled())
                    ImGui.Checkbox("Start crafting loops from recipe note window".Loc(), ref craftLoopFromRecipeNote);
                NoEffectMark("This option currently has no effect: crafting loops detect by themselves, when they start, whether the Crafting Log is open.".Loc());

                var craftLoopMaxWait = C.CraftLoopMaxWait;
                if (ImGui.SliderInt("CraftLoop maxwait value".Loc(), ref craftLoopMaxWait, 1, 10))
                    C.CraftLoopMaxWait = craftLoopMaxWait;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    C.Save();

                var craftLoopEcho = C.CraftLoopEcho;
                if (ImGui.Checkbox("CraftLoop echo".Loc(), ref craftLoopEcho))
                {
                    C.CraftLoopEcho = craftLoopEcho;
                    C.Save();
                }
            }
        });

        ImGuiUtils.Section("Error Handling".Loc(), () =>
        {
            var stopOnError = C.StopOnError;
            if (ImGui.Checkbox("Stop on error".Loc(), ref stopOnError))
            {
                C.StopOnError = stopOnError;
                C.Save();
            }
            ImGuiEx.Tooltip("Only meant for native macros.".Loc());

            var maxTimeoutRetries = C.MaxTimeoutRetries;
            using (ImRaii.Disabled())
                ImGui.SliderInt("Max Timeout Retries".Loc(), ref maxTimeoutRetries, 0, 10);
            NoEffectMark("This option currently has no effect: a timed-out action is never retried. The macro stops with an error only when \"Stop on error\" is ticked or the line uses <errorif.actiontimeout>; otherwise it moves on to the next line.".Loc());

            var noisyErrors = C.NoisyErrors;
            if (ImGui.Checkbox("Noisy Errors".Loc(), ref noisyErrors))
            {
                C.NoisyErrors = noisyErrors;
                C.Save();
            }

            if (noisyErrors)
            {
                var beepFrequency = C.BeepFrequency;
                if (ImGui.SliderInt("Beep Frequency".Loc(), ref beepFrequency, 0, 1000))
                    C.BeepFrequency = beepFrequency;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    C.Save();

                var beepDuration = C.BeepDuration;
                if (ImGui.SliderInt("Beep Duration".Loc(), ref beepDuration, 0, 1000))
                    C.BeepDuration = beepDuration;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    C.Save();

                var beepCount = C.BeepCount;
                if (ImGui.SliderInt("Beep Count".Loc(), ref beepCount, 0, 10))
                    C.BeepCount = beepCount;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    C.Save();
            }
        });

        ImGuiUtils.Section("Lua Options".Loc(), () =>
        {
            ImGui.TextWrapped("Lua require paths (where to look for Lua modules):".Loc());

            var paths = C.LuaRequirePaths.ToArray();
            using (ImRaii.Table("LuaRequirePaths", 2, ImGuiTableFlags.SizingStretchProp))
            {
                for (var index = 0; index < paths.Length; index++)
                {
                    var path = PathHelper.NormalizePath(paths[index]);

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();

                    var isValid = PathHelper.ValidatePath(path);
                    ImGui.TextColored(isValid ? ImGuiColors.HealerGreen : ImGuiColors.DalamudRed, "Path #??".Loc(index));
                    ImGuiEx.Tooltip(isValid ? "This path is valid.".Loc() : "This path is invalid.".Loc());

                    ImGui.TableNextColumn();

                    if (ImGui.InputText($"##Path{index}", ref path, 200))
                    {
                        var newPaths = paths.ToList();
                        newPaths[index] = PathHelper.NormalizePath(path);
                        C.LuaRequirePaths = [.. newPaths.Where(p => !string.IsNullOrWhiteSpace(p))];
                        C.Save();
                    }
                }
            }

            if (ImGui.Button("Add Path".Loc()))
            {
                var newPaths = paths.ToList();
                newPaths.Add(string.Empty);
                C.LuaRequirePaths = [.. newPaths];
                C.Save();
            }
        });

        ImGuiUtils.Section("Legacy Macro Import".Loc(), () =>
        {
            ImGui.TextWrapped("Import macros from the old version of ??. These are not guaranteed to work any more but can be imported as a reference.\nYou can copy an old config to clipboard and click the import button, or it will automatically attempt to find the old config file.".Loc(P.Name));
            ImGui.Spacing();

            if (ImGuiUtils.IconButton(FontAwesomeHelper.IconImport, "Import".Loc()))
                MigrationModal.Open(ImGui.GetClipboardText());
        });
    }

    /// <summary>
    /// 接在一個停用的舊選項後面：滑過顯示實際行為、旁邊灰字標「（無作用）」。
    /// </summary>
    /// <remarks>舊選項畫的是設定值複本、不寫回，使用者存的值原樣保留。</remarks>
    private static void NoEffectMark(string note)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            using var tooltip = ImRaii.Tooltip();
            using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 30);
            ImGui.TextUnformatted(note);
        }
        ImGui.SameLine();
        ImGuiEx.Text(ImGuiColors.DalamudGrey, "(No effect)".Loc());
    }
}
