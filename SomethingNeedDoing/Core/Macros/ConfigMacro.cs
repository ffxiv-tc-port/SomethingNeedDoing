using Newtonsoft.Json;
using SomethingNeedDoing.Core.Events;
using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.Core;
/// <summary>
/// Represents a macro that is stored in the config.
/// </summary>
public class ConfigMacro : MacroBase
{
    public const string Root = "";

    /// <inheritdoc/>
    /// <remarks>唯讀屬性存檔時寫得出去、載入時收不回來，所以由私有欄位讀寫設定檔裡的 <c>Id</c>；別的巨集的相依項目用它指名這支巨集。</remarks>
    [JsonIgnore]
    public override string Id => _id;

    [JsonProperty("Id", NullValueHandling = NullValueHandling.Ignore)]
    private string _id = Guid.NewGuid().ToString();

    /// <inheritdoc/>
    public override string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    public override MacroType Type { get; set; }

    /// <inheritdoc/>
    public override MacroMetadata Metadata { get; set; } = new();

    /// <summary>
    /// Gets or sets the folder path of the macro.
    /// </summary>
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Git repository information for this macro, if it is sourced from Git.
    /// </summary>
    public GitInfo GitInfo { get; set; } = new();

    public bool IsGitMacro => !GitInfo.RepositoryUrl.IsNullOrEmpty();

    /// <inheritdoc/>
    public override void Delete()
    {
        // Remove this macro from the configuration
        C.Macros.RemoveAll(m => m.Id == Id);
        C.Save();
    }
}
