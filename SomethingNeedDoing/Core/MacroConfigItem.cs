namespace SomethingNeedDoing.Core;

/// <summary>
/// Represents a configuration item for a macro.
/// </summary>
public class MacroConfigItem
{
    /// <summary>
    /// Gets or sets the current value of the config item.
    /// </summary>
    public object Value { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the default value of the config item.
    /// </summary>
    public object DefaultValue { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the description of the config item.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the type of the config item (e.g., "string", "int", "bool", "float").
    /// </summary>
    public string Type { get; set; } = "string";

    /// <summary>
    /// Gets or sets the minimum value for numeric types.
    /// </summary>
    public object? MinValue { get; set; }

    /// <summary>
    /// Gets or sets the maximum value for numeric types.
    /// </summary>
    public object? MaxValue { get; set; }

    /// <summary>
    /// Gets or sets whether this config item is required.
    /// </summary>
    public bool Required { get; set; }

    /// <summary>
    /// Gets or sets the validation pattern for string types (regex).
    /// </summary>
    public string? ValidationPattern { get; set; }

    /// <summary>
    /// Gets or sets the validation error message.
    /// </summary>
    public string? ValidationMessage { get; set; }

    /// <summary>
    /// 把轉不成 <see cref="Type"/> 的值（例：type 是 int、default 或 min 空著）換成 0／關／不限制。
    /// 設定頁畫每一列都直接轉型，留著的話整頁畫不出來；腳本中繼資料與設定檔讀進來時各呼叫一次。
    /// </summary>
    public void FixUnconvertible()
    {
        if (!Converts(DefaultValue))
            DefaultValue = Type.ToLower() switch
            {
                "int" => 0,
                "float" or "double" => 0f,
                _ => false,
            };
        if (!Converts(Value))
            Value = DefaultValue;
        if (!Converts(MinValue))
            MinValue = null;
        if (!Converts(MaxValue))
            MaxValue = null;
    }

    /// <summary><paramref name="value"/> 轉得成這一項的型別嗎；文字類一律可以。</summary>
    public bool Converts(object? value)
    {
        try
        {
            _ = Type.ToLower() switch
            {
                "int" => Convert.ToInt32(value),
                "float" or "double" => Convert.ToSingle(value),
                "bool" or "boolean" => Convert.ToBoolean(value),
                _ => value,
            };
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }

    public bool IsValueDefault()
    {
        if (Value == null && DefaultValue == null)
            return true;
        if (Value == null || DefaultValue == null)
            return false;
        return Type.ToLower() switch
        {
            "int" => Convert.ToInt32(Value) == Convert.ToInt32(DefaultValue),
            "float" or "double" => Math.Abs(Convert.ToSingle(Value) - Convert.ToSingle(DefaultValue)) < 0.0001f,
            "bool" or "boolean" => Convert.ToBoolean(Value) == Convert.ToBoolean(DefaultValue),
            _ => string.Equals(Value.ToString() ?? "", DefaultValue.ToString() ?? "", StringComparison.Ordinal),
        };
    }
}
