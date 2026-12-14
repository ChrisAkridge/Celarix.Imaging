namespace Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

public readonly record struct RgbaColor(byte Red, byte Green, byte Blue, byte Alpha = 255)
{
    public static RgbaColor Lerp(RgbaColor first, RgbaColor second, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return new(
            (byte)Math.Round(first.Red + (second.Red - first.Red) * amount),
            (byte)Math.Round(first.Green + (second.Green - first.Green) * amount),
            (byte)Math.Round(first.Blue + (second.Blue - first.Blue) * amount),
            (byte)Math.Round(first.Alpha + (second.Alpha - first.Alpha) * amount));
    }
}

public sealed class ColorPalette
{
    private readonly RgbaColor[] stops;

    public ColorPalette(string id, string displayName, IReadOnlyList<RgbaColor> stops)
    {
        if (stops is null || stops.Count < 2)
        {
            throw new ArgumentException("A palette needs at least two color stops.", nameof(stops));
        }

        Id = id;
        DisplayName = displayName;
        this.stops = stops.ToArray();
    }

    public string Id { get; }

    public string DisplayName { get; }

    public RgbaColor Map(double value)
    {
        value = Math.Clamp(value, 0, 1);
        double scaled = value * (stops.Length - 1);
        int lower = Math.Min((int)Math.Floor(scaled), stops.Length - 2);
        return RgbaColor.Lerp(stops[lower], stops[lower + 1], scaled - lower);
    }
}

public static class ColorPalettes
{
    public static ColorPalette Float { get; } = new(
        "float",
        "Float",
        [new(0x20, 0x20, 0x20), new(0x2E, 0x86, 0xAB), new(0xF6, 0xC8, 0x5F), new(0xF2, 0x4B, 0x4B)]);

    public static ColorPalette Unicode { get; } = new(
        "unicode",
        "Unicode",
        [new(0x20, 0x20, 0x20), new(0x3A, 0x86, 0xFF), new(0x83, 0x3A, 0xA8), new(0xFF, 0xC3, 0x00)]);

    public static ColorPalette Diagnostic { get; } = new(
        "diagnostic",
        "Diagnostic",
        [new(0x24, 0x24, 0x24), new(0x2D, 0x8C, 0xD8), new(0xF2, 0xC1, 0x4E), new(0xD9, 0x3D, 0x4F)]);

    public static IReadOnlyList<ColorPalette> All { get; } = [Float, Unicode, Diagnostic];
}

public static class ColorMapper
{
    public static RgbaColor MapRgb(ReadOnlySpan<byte> bytes, bool hasAlpha = false)
    {
        if (bytes.Length < (hasAlpha ? 4 : 3))
        {
            throw new ArgumentException("RGB mapping requires three bytes, or four for RGBA.", nameof(bytes));
        }

        return new(bytes[0], bytes[1], bytes[2], hasAlpha ? bytes[3] : (byte)255);
    }

    public static RgbaColor MapSigned(double value, ColorPalette? palette = null)
    {
        palette ??= ColorPalettes.Diagnostic;
        return palette.Map((Math.Clamp(value, -1, 1) + 1) / 2);
    }

    public static byte ToGrayscaleByte(ulong value, int bitCount)
    {
        if (bitCount is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(bitCount));
        }

        ulong maximum = bitCount == 64 ? ulong.MaxValue : (1UL << bitCount) - 1;
        return (byte)Math.Clamp(
            Math.Round(value / (double)maximum * 255, MidpointRounding.AwayFromZero),
            0,
            255);
    }
}
