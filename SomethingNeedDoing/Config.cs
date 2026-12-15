using Dalamud.Game.Text;
using ECommons.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using SomethingNeedDoing.Core.Interfaces;
using System.IO;

namespace SomethingNeedDoing;
/// <summary>
/// Configuration for the plugin.
/// </summary>
public class Config
{
    public int Version { get; set; } = 2;

    public static event Action? ConfigFileChanged;

    private static FileSystemWatcher? _configWatcher;
    private static DateTime _lastConfigChange = DateTime.MinValue;
    private static int _watcherFailureReported;

    public static void InitializeFileWatcher()
    {
        try
        {
            var dir = EzConfig.GetPluginConfigDirectory();
            _configWatcher = new FileSystemWatcher(dir, EzConfig.DefaultSerializationFactory.DefaultConfigFileName)
            {
                EnableRaisingEvents = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
            };

            _configWatcher.Changed += OnConfigFileChanged;
            _configWatcher.Created += OnConfigFileChanged;
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "Failed to initialize config file watcher");
        }
    }

    public static void DisposeFileWatcher()
    {
        _configWatcher?.Dispose();
        _configWatcher = null;
    }

    private static void OnConfigFileChanged(object sender, FileSystemEventArgs e)
    {
        // 跑在執行緒池回呼上：例外穿出去＝整個遊戲結束，所以整段包住。背景執行緒不可用 EzThrottler，自帶旗標只記一次。
        try
        {
            if ((DateTime.Now - _lastConfigChange).TotalMilliseconds < 500) // debounce rapid changes
                return;

            _lastConfigChange = DateTime.Now;
            // 監聽器的回呼在它自己的執行緒上；卸載窗內轉派會就地在那條執行緒跑。
            if (FrameworkUnloadGuard.ShouldSkip("設定檔變更"))
                return;

            Svc.Framework.RunOnTick(() => ConfigFileChanged?.Invoke());
        }
        catch (Exception ex)
        {
            if (System.Threading.Interlocked.Exchange(ref _watcherFailureReported, 1) != 0)
                return;
            try { Svc.Log.Error(ex, "Config file watcher handler failed; further failures will not be logged"); }
            catch { /* 卸載中連 log 都可能不可用；這裡只求不讓例外穿出去。 */ }
        }
    }

    #region General Settings
    public XivChatType ChatType { get; set; } = XivChatType.Debug;
    public XivChatType ErrorChatType { get; set; } = XivChatType.Urgent;

    /// <summary>
    /// Gets or sets whether pausing a macro should also pause its child macros.
    /// </summary>
    public bool PropagateControlsToChildren { get; set; } = true;
    public bool HasCompletedTutorial { get; set; } = false;
    public bool AcknowledgedLegacyWarning { get; set; } = false;

    /// <summary>
    /// 巨集<b>自己跑到結束</b>時，請「塔塔露誇獎」(TataruPraise) 念一句。
    /// </summary>
    /// <remarks>
    /// 📌 預設開著，與艦隊裡其他接了 TataruPraise 的外掛一致。
    /// 🔴 <b>開著也不會憑空多出聲音</b>：沒安裝 TataruPraise 時整條路徑是安靜的 no-op；
    /// 裝了的人也要等「巨集完成」這個情境真的合成過語音才會響（那是 TataruPraise 那側的閘門）。
    /// </remarks>
    public bool TataruPraiseOnMacroComplete { get; set; } = true;

    /// <summary>
    /// 巨集<b>因為錯誤而停下來</b>時，請「塔塔露誇獎」念一句（走「需要幫忙」情境，不是「巨集完成」）。
    /// </summary>
    /// <remarks>
    /// 📌 出錯本來就會印一行紅字到聊天視窗，但人不在鍵盤前的時候看不到；這是給那種情況的。
    /// </remarks>
    public bool TataruPraiseOnMacroError { get; set; } = true;
    #endregion

    #region Crafting Settings
    /// <summary>
    /// Gets or sets a value indicating whether to skip craft actions when not crafting.
    /// </summary>
    public bool CraftSkip { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to intelligently wait for crafting actions to complete instead of using wait modifiers.
    /// </summary>
    public bool SmartWait { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to skip quality increasing actions when at 100% HQ chance.
    /// </summary>
    public bool QualitySkip { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to count the /loop number as the total iterations, rather than the amount to loop.
    /// </summary>
    public bool LoopTotal { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to always echo /loop commands.
    /// </summary>
    public bool LoopEcho { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the "CraftLoop" template.
    /// </summary>
    public bool UseCraftLoopTemplate { get; set; }

    /// <summary>
    /// Gets or sets the "CraftLoop" template.
    /// </summary>
    public string CraftLoopTemplate { get; set; } =
        "/craft {{count}}\n" +
        "/waitaddon \"RecipeNote\" <maxwait.5>\n" +
        "/click RecipeNote Synthesize\n" +
        "/waitaddon \"Synthesis\" <maxwait.5>\n" +
        "{{macro}}\n" +
        "/loop";

    /// <summary>
    /// Gets or sets a value indicating whether to start crafting loops from the recipe note window.
    /// </summary>
    public bool CraftLoopFromRecipeNote { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum wait value for the "CraftLoop" maxwait modifier.
    /// </summary>
    public int CraftLoopMaxWait { get; set; } = 5;

    /// <summary>
    /// Gets or sets a value indicating whether the "CraftLoop" loop should have an echo modifier.
    /// </summary>
    public bool CraftLoopEcho { get; set; }
    #endregion

    #region Error Handling
    /// <summary>
    /// Gets or sets a value indicating whether to stop the macro on error (only used for natives)
    /// </summary>
    public bool StopOnError { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of retries when an action does not receive a timely response.
    /// </summary>
    public int MaxTimeoutRetries { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether errors should be audible.
    /// </summary>
    public bool NoisyErrors { get; set; }

    /// <summary>
    /// Gets or sets the beep frequency.
    /// </summary>
    public int BeepFrequency { get; set; } = 900;

    /// <summary>
    /// Gets or sets the beep duration.
    /// </summary>
    public int BeepDuration { get; set; } = 250;

    /// <summary>
    /// Gets or sets the beep count.
    /// </summary>
    public int BeepCount { get; set; } = 3;
    #endregion

    #region Triggers
    /// <summary>
    /// 總開關：關著時任何巨集層級觸發器都不會啟動巨集（勾選照樣保留）。預設關＝不讓事件自動接手。
    /// </summary>
    public bool AllowTriggerAutoRun { get; set; } = false;

    /// <summary>「觸發器自動執行已預設關閉」的聊天提示是否已經顯示過（只提示一次）。</summary>
    public bool TriggerAutoRunNoticeShown { get; set; } = false;
    #endregion

    #region AutoRetainer Integration
    public List<ulong> ARCharacterPostProcessExcludedCharacters { get; set; } = [];
    #endregion

    #region Lua Settings
    public string[] LuaRequirePaths { get; set; } = [];
    #endregion

    #region Changelog
    public string LastSeenVersion = string.Empty;
    #endregion

    public List<ConfigMacro> Macros { get; set; } = [];

    public void Save() => EzConfig.Save();

    /// <summary>
    /// Gets all macros in a specific folder.
    /// </summary>
    public IEnumerable<ConfigMacro> GetMacrosInFolder(string folderPath) => Macros.Where(m => m.FolderPath == folderPath);

    /// <summary>
    /// Gets all folder paths.
    /// </summary>
    public IEnumerable<string> GetFolderPaths() => Macros.Select(m => m.FolderPath).Distinct();

    #region Helper Methods

    /// <summary>
    /// Gets a macro by its ID.
    /// </summary>
    public ConfigMacro? GetMacro(string macroId)
        => Macros.FirstOrDefault(m => m.Id == macroId);

    /// <summary>
    /// Gets a macro by its name, optionally in a specific folder.
    /// </summary>
    public ConfigMacro? GetMacroByName(string name, string? folderPath = null)
        => Macros.FirstOrDefault(m =>
            m.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            (folderPath == null || m.FolderPath == folderPath));

    /// <summary>
    /// Validates if a macro name is valid for the given folder.
    /// </summary>
    public bool IsValidMacroName(string name, string folderPath, string? excludeMacroId = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return !Macros.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && m.Id != excludeMacroId);
    }

    /// <summary>
    /// Gets the number of macros in a folder.
    /// </summary>
    public int GetMacroCount(string folderPath)
        => GetMacrosInFolder(folderPath).Count();

    /// <summary>
    /// Gets all macros that contain a specific text in their content.
    /// </summary>
    public IEnumerable<ConfigMacro> SearchMacros(string searchText, bool caseSensitive = false)
    {
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return Macros.Where(m =>
            m.Name.Contains(searchText, comparison) ||
            m.Content.Contains(searchText, comparison));
    }

    /// <summary>
    /// Gets a unique macro name by appending a number if the base name already exists.
    /// </summary>
    public string GetUniqueMacroName(string baseName, string? excludeMacroId = null)
    {
        var name = baseName;
        var counter = 1;
        while (!IsValidMacroName(name, string.Empty, excludeMacroId))
        {
            name = $"{baseName} ({counter})";
            counter++;
        }
        return name;
    }

    /// <summary>
    /// Renames a folder by updating all macros in that folder.
    /// </summary>
    public void RenameFolder(string oldFolderPath, string newFolderPath)
    {
        if (string.IsNullOrWhiteSpace(oldFolderPath) || string.IsNullOrWhiteSpace(newFolderPath))
            return;

        if (oldFolderPath == newFolderPath)
            return;

        if (GetFolderPaths().Any(f => f == newFolderPath))
            return;

        foreach (var macro in GetMacrosInFolder(oldFolderPath).ToList())
            macro.FolderPath = newFolderPath;

        Save();
    }
    #endregion

    #region Migrations
    public static void Migrate(Config c)
    {
        if (c.Version is 1)
        {
            FrameworkLogger.Info("Migration config v1 -> v2");
            var oldTemplate =
                "/craft {{count}}\n" +
                "/waitaddon \"RecipeNote\" <maxwait.5>" +
                "/click \"RecipeNote Synthesize\"" +
                "/waitaddon \"Synthesis\" <maxwait.5>" +
                "{{macro}}" +
                "/loop";

            if (string.Join("", oldTemplate.Where(c => !char.IsWhiteSpace(c))) == string.Join("", c.CraftLoopTemplate.Where(c => !char.IsWhiteSpace(c))))
            {
                c.CraftLoopTemplate =
                    "/craft {{count}}\n" +
                    "/waitaddon \"RecipeNote\" <maxwait.5>\n" +
                    "/click RecipeNote Synthesize\n" +
                    "/waitaddon \"Synthesis\" <maxwait.5>\n" +
                    "{{macro}}\n" +
                    "/loop";
                FrameworkLogger.Info("Migrated broken craft loop template");
            }
            c.Version = 2;
        }
        foreach (var macro in c.Macros)
            foreach (var item in macro.Metadata.Configs.Values)
                item.FixUnconvertible();
        c.Save();
    }
    #endregion
}

public class ConfigFactory : DefaultSerializationFactory, ISerializationFactory
{
    public new string DefaultConfigFileName => "ezSomethingNeedDoing.json";

    public new T? Deserialize<T>(string inputData)
    {
        try
        {
            return JsonConvert.DeserializeObject<T>(inputData, JsonSerializerSettings);
        }
        catch
        {
            return JsonConvert.DeserializeObject<T>(inputData);
        }
    }

    public new string? Serialize(object data, bool pretty = false)
        => JsonConvert.SerializeObject(data, JsonSerializerSettings);

    public static readonly JsonSerializerSettings JsonSerializerSettings = new()
    {
        TypeNameHandling = TypeNameHandling.Auto,
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        SerializationBinder = new CustomSerializationBinder(),
        Formatting = Formatting.Indented,
        Converters = [new IMacroDependencyConverter()],
    };

    public class CustomSerializationBinder : DefaultSerializationBinder
    {
        public override Type BindToType(string? assemblyName, string typeName)
        {
            try
            {
                return base.BindToType(assemblyName, typeName);
            }
            catch (Exception)
            {
                if (assemblyName == null || assemblyName == typeof(Plugin).Assembly.GetName().Name)
                    return typeof(Plugin).Assembly.GetTypes().First(x => x.FullName == typeName);
                throw;
            }
        }
    }

    /// <summary>
    /// 把 JSON 還原成具體的 <see cref="IMacroDependency"/> 實作型別。
    /// 舊設定檔裡的依賴項可能沒有 $type 標記(例如手改過、或由 git 巨集的 metadata 帶進來),
    /// 這時 Newtonsoft 會因為無法實例化介面而整份反序列化失敗 ⇒ 使用者的巨集清單會消失。
    /// ⚠️ $type 優先,沒有時才用 Source 字串猜:一律用猜的會把本來有 $type 的設定猜錯
    /// (例如 GitLab 上的 GitDependency 會因為開頭是 https:// 而被當成 HttpDependency)。
    /// </summary>
    public class IMacroDependencyConverter : JsonConverter
    {
        public override bool CanConvert(Type objectType) => objectType == typeof(IMacroDependency);

        public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
                return null;

            var jObject = JObject.Load(reader);

            var concreteType = ResolveByTypeTag(jObject, serializer) ?? ResolveBySource(jObject);

            using var newReader = jObject.CreateReader();
            return serializer.Deserialize(newReader, concreteType);
        }

        private static Type? ResolveByTypeTag(JObject jObject, JsonSerializer serializer)
        {
            if (jObject["$type"]?.ToString() is not { Length: > 0 } tag)
                return null;
            try
            {
                var comma = tag.IndexOf(',');
                var typeName = comma < 0 ? tag : tag[..comma].Trim();
                var assemblyName = comma < 0 ? null : tag[(comma + 1)..].Trim();
                var resolved = serializer.SerializationBinder.BindToType(assemblyName, typeName);
                return typeof(IMacroDependency).IsAssignableFrom(resolved) ? resolved : null;
            }
            catch (Exception ex)
            {
                Svc.Log.Warning($"[{nameof(IMacroDependencyConverter)}] $type [{tag}] could not be resolved, falling back to Source sniffing: {ex.Message}");
                return null;
            }
        }

        private static Type ResolveBySource(JObject jObject)
        {
            var source = jObject["Source"]?.ToString() ?? string.Empty;
            return source switch
            {
                var s when s.StartsWith("git://") || s.Contains("github.com") => typeof(GitDependency),
                var s when Guid.TryParse(s, out _) => typeof(LocalMacroDependency),
                var s when s.StartsWith("http://") || s.StartsWith("https://") => typeof(HttpDependency),
                var s when !string.IsNullOrEmpty(s) && (s.Contains('\\') || s.Contains('/')) => typeof(LocalDependency),
                _ => throw new JsonException($"Unknown dependency source type [{source}]."),
            };
        }

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) => serializer.Serialize(writer, value);
    }
}

