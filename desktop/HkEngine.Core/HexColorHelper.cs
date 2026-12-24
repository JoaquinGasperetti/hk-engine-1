using System.Globalization;

namespace HkEngine.Core;

public static class HexColorHelper
{
    public static bool TryParseRgbHex(string? value, out byte r, out byte g, out byte b)
    {
        r = 255;
        g = 220;
        b = 175;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var hex = value.Trim();
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return false;

        r = (byte)(rgb >> 16);
        g = (byte)(rgb >> 8);
        b = (byte)rgb;
        return true;
    }

    public static string FormatRgbHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}
