using System.Drawing;

namespace Ticky.Internal.Helpers;

public static class ColorHelper
{
    public static string ToColorInputValue(this Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>The color written like <c>#DC2626</c>, or null if it isn't. The reverse of <see cref="ToColorInputValue"/>.</summary>
    public static Color? ParseColorInputValue(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit) ? ColorTranslator.FromHtml(value) : null;
}
