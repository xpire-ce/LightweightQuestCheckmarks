using System.Globalization;
using System.Text;

namespace LightweightQuestCheckmarks;

internal static class TooltipNumbers
{
    private static readonly NumberFormatInfo Format = new()
    {
        NumberGroupSeparator = "\u00A0"
    };

    public static StringBuilder AppendQuantity(this StringBuilder text, int value)
    {
        return value is > -1000 and < 1000
            ? text.Append(value)
            : text.Append(value.ToString("N0", Format));
    }

    public static StringBuilder AppendQuantity(this StringBuilder text, float value)
    {
        return value is > -1000 and < 1000
            ? text.Append(value)
            : text.Append(value.ToString("#,0.####", Format));
    }
}
