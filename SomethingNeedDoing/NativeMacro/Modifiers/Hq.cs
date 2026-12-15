using SomethingNeedDoing.Core.Interfaces;

namespace SomethingNeedDoing.NativeMacro.Modifiers;
/// <summary>
/// Modifier for specifying high-quality items.
/// </summary>
[GenericDoc(
    "Specify high-quality items",
    [],
    ["/item Calamari Ripieni <hq>"]
)]
public class HqModifier(string text, bool isHq) : MacroModifierBase(text)
{
    /// <summary>
    /// Gets whether the item should be high quality.
    /// </summary>
    public bool IsHighQuality { get; } = isHq;
}
