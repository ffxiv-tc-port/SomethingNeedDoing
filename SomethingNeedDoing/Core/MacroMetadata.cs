using Dalamud.Game.Addon.Lifecycle;
using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.Core;
/// <summary>
/// Represents metadata for a macro.
/// </summary>
public class MacroMetadata
{
    /// <summary>
    /// Gets or sets any <see cref="TriggerEvent"/> that determine when a macro can automatically be triggered.
    /// </summary>
    /// <remarks>只由使用者在設定頁勾選（或按「套用腳本要求的觸發器」）改變；解析腳本內容不會改它。</remarks>
    public List<TriggerEvent> TriggerEvents { get; set; } = [];

    /// <summary>
    /// 腳本中繼資料 <c>triggers</c> 列出的觸發器：只供設定頁顯示「這支腳本要求這些觸發器」，本身不會生效。
    /// </summary>
    public List<TriggerEvent> RequestedTriggerEvents { get; set; } = [];

    /// <summary>
    /// Gets or sets whether this macro should loop automatically during crafting.
    /// </summary>
    public bool CraftingLoop { get; set; }

    /// <summary>
    /// Gets or sets how many loops this macro should run if crafting loop is enabled.
    /// </summary>
    public int CraftLoopCount { get; set; }

    /// <summary>
    /// Gets or sets the description of the macro.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the author of the macro.
    /// </summary>
    public string Author { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the version of the macro.
    /// </summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>
    /// Gets or sets the last modified date of the macro.
    /// </summary>
    public DateTime LastModified { get; set; } = DateTime.Now;

    /// <summary>
    /// Gets or sets any additional metadata as a dictionary.
    /// </summary>
    public Dictionary<string, string> AdditionalData { get; set; } = [];

    /// <summary>
    /// Gets or sets the macro configuration items.
    /// </summary>
    public Dictionary<string, MacroConfigItem> Configs { get; set; } = [];

    /// <summary>
    /// Gets or sets the addon event configuration for this macro.
    /// </summary>
    public AddonEventConfig? AddonEventConfig { get; set; }

    /// <summary>
    /// Gets or sets the plugin dependencies for this macro.
    /// </summary>
    /// <remarks>string is the InternalName of a plugin</remarks>
    public string[] PluginDependecies { get; set; } = [];

    /// <summary>
    /// Gets or sets the plugins that should be disabled while this macro is running.
    /// </summary>
    /// <remarks>string is the InternalName of a plugin that implements IDisableable</remarks>
    public string[] PluginsToDisable { get; set; } = [];

    /// <summary>
    /// 腳本中繼資料 <c>plugins_to_disable</c> 列出的插件。Git 匯入／更新只寫這裡、不動 <see cref="PluginsToDisable"/>，由使用者在設定頁確認套用。
    /// </summary>
    public string[] RequestedPluginsToDisable { get; set; } = [];

    /// <summary>
    /// Gets or sets the macro dependencies.
    /// </summary>
    public List<IMacroDependency> Dependencies { get; set; } = [];
}

/// <summary>
/// Configuration for addon event triggers.
/// </summary>
public class AddonEventConfig
{
    /// <summary>
    /// Gets or sets the name of the addon to monitor.
    /// </summary>
    public string AddonName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the type of addon event to monitor.
    /// </summary>
    public AddonEvent EventType { get; set; } = AddonEvent.PostSetup;
}
