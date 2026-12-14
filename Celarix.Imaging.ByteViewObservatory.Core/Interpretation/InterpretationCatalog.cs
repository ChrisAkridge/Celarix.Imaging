using System.Globalization;
using System.Numerics;
using System.Text;
using Celarix.Imaging.ByteViewObservatory.Core.Bits;

namespace Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

/// <summary>
/// The shared registry for ByteVO interpretations. Views should identify an
/// interpretation by its stable id rather than embedding decoding rules.
/// </summary>
public static class InterpretationCatalog
{
    public static IReadOnlyList<InterpretationMetadata> Registered { get; } =
    [
        Metadata("unsigned", "Unsigned integer", InterpretationCategory.Numeric, 64, "MSB-first unsigned value."),
        Metadata("signed", "Signed integer", InterpretationCategory.Numeric, 64, "Two's-complement signed value."),
        Metadata("hex", "Hexadecimal", InterpretationCategory.Numeric, 64, "Raw bits grouped into hexadecimal digits."),
        Metadata("octal", "Octal", InterpretationCategory.Numeric, 64, "Raw bits grouped into octal digits."),
        Metadata("bit-string", "Bit string", InterpretationCategory.Numeric, 64, "Bits in the order consumed."),
        Metadata("boolean", "Boolean", InterpretationCategory.Numeric, 1, "The selected bit."),
        Metadata("ascii", "ASCII", InterpretationCategory.Text, 8, "ASCII character when the byte is valid."),
        Metadata("iso-8859-1", "ISO-8859-1", InterpretationCategory.Text, 8, "One ISO-8859-1 code unit."),
        Metadata("utf8", "UTF-8", InterpretationCategory.Unicode, 8, "Byte role and complete-sequence validation."),
        Metadata("utf16", "UTF-16", InterpretationCategory.Unicode, 16, "Code-unit and surrogate classification."),
        Metadata("utf32", "UTF-32", InterpretationCategory.Unicode, 32, "Unicode scalar validity."),
        Metadata("binary16", "IEEE binary16", InterpretationCategory.FloatingPoint, 16, "Fields, class, and exact decimal."),
        Metadata("binary32", "IEEE binary32", InterpretationCategory.FloatingPoint, 32, "Fields, class, and exact decimal."),
        Metadata("binary64", "IEEE binary64", InterpretationCategory.FloatingPoint, 64, "Fields, class, and exact decimal."),
        Metadata("rgb", "RGB", InterpretationCategory.Color, 24, "Three bytes mapped to red, green, and blue."),
        Metadata("rgba", "RGBA", InterpretationCategory.Color, 32, "Four bytes mapped to red, green, blue, and alpha."),
        Metadata("diagnostic", "Diagnostic palette", InterpretationCategory.Diagnostic, 8, "Palette for invalid or exceptional values.")
    ];

    public static InterpretationResult Interpret(string id, InterpretationContext context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return id.ToLowerInvariant() switch
        {
            "unsigned" => Unsigned(context),
            "signed" => Signed(context),
            "hex" => Hex(context),
            "octal" => Octal(context),
            "bit-string" => Bits(context),
            "boolean" => Boolean(context),
            "ascii" => Ascii(context),
            "iso-8859-1" => Latin1(context),
            "utf8" => Utf8(context),
            "utf16" => Utf16(context),
            "utf32" => Utf32(context),
            "binary16" or "binary32" or "binary64" => FloatingPoint(context),
            "rgb" => Rgb(context, false),
            "rgba" => Rgb(context, true),
            _ => throw new KeyNotFoundException($"No interpretation is registered as '{id}'.")
        };
    }

    private static InterpretationResult Unsigned(InterpretationContext context) =>
        Result("unsigned", context.ReadUnsigned().ToString(CultureInfo.InvariantCulture));

    private static InterpretationResult Signed(InterpretationContext context) =>
        Result("signed", context.ReadSigned().ToString(CultureInfo.InvariantCulture));

    private static InterpretationResult Hex(InterpretationContext context) =>
        Result("hex", $"0x{context.ReadUnsigned().ToString("X", CultureInfo.InvariantCulture)}");

    private static InterpretationResult Octal(InterpretationContext context) =>
        Result("octal", FormatBase(context.ReadUnsigned(), 8));

    private static InterpretationResult Bits(InterpretationContext context)
    {
        BigInteger value = context.ReadUnsigned();
        return Result("bit-string", FormatBase(value, 2).PadLeft(context.WidthBits, '0'));
    }

    private static InterpretationResult Boolean(InterpretationContext context) =>
        Result("boolean", context.ReadUnsigned() == 0 ? "false" : "true");

    private static InterpretationResult Ascii(InterpretationContext context)
    {
        byte[] bytes = context.ReadWholeBytes();
        bool valid = bytes.All(value => value <= 0x7F);
        string text = string.Concat(bytes.Select(value =>
            value <= 0x7F ? ControlPicture((char)value) : '�'));
        return Result("ascii", Quote(text), valid ? null : "Non-ASCII bytes are shown as replacement characters.", valid);
    }

    private static InterpretationResult Latin1(InterpretationContext context)
    {
        string text = string.Concat(Encoding.Latin1.GetString(context.ReadWholeBytes())
            .Select(ControlPicture));
        return Result("iso-8859-1", Quote(text));
    }

    private static InterpretationResult Utf8(InterpretationContext context)
    {
        byte[] bytes = context.ReadWholeBytes();
        byte first = bytes[0];
        string role = first switch
        {
            <= 0x7F => "ASCII byte",
            >= 0xC2 and <= 0xDF => "2-byte sequence lead",
            >= 0xE0 and <= 0xEF => "3-byte sequence lead",
            >= 0xF0 and <= 0xF4 => "4-byte sequence lead",
            >= 0x80 and <= 0xBF => "continuation byte",
            _ => "invalid UTF-8 lead byte"
        };

        try
        {
            string text = new UTF8Encoding(false, true).GetString(bytes);
            return Result("utf8", Quote(text), role + "; complete valid sequence");
        }
        catch (DecoderFallbackException)
        {
            return Result("utf8", "invalid", role + "; selected region is not a complete valid sequence", false);
        }
    }

    private static InterpretationResult Utf16(InterpretationContext context)
    {
        byte[] bytes = context.ReadWholeBytes();
        if (bytes.Length < 2)
        {
            return Result("utf16", "incomplete", "A UTF-16 code unit needs two bytes.", false);
        }

        ushort codeUnit = context.ByteOrder == ByteOrder.LittleEndian
            ? (ushort)(bytes[0] | (bytes[1] << 8))
            : (ushort)((bytes[0] << 8) | bytes[1]);
        string classification = codeUnit switch
        {
            >= 0xD800 and <= 0xDBFF => "high surrogate",
            >= 0xDC00 and <= 0xDFFF => "low surrogate",
            _ => "non-surrogate code unit"
        };
        return Result("utf16", $"U+{codeUnit:X4}", classification);
    }

    private static InterpretationResult Utf32(InterpretationContext context)
    {
        uint codePoint = checked((uint)context.ReadUnsigned());
        bool scalar = codePoint <= 0x10FFFF && codePoint is < 0xD800 or > 0xDFFF;
        return Result(
            "utf32",
            $"U+{codePoint:X8}",
            scalar ? "valid Unicode scalar value" : "not a valid Unicode scalar value",
            scalar);
    }

    private static InterpretationResult FloatingPoint(InterpretationContext context)
    {
        FloatingPointValue value = FloatingPointInterpreter.Decode(context);
        string detail =
            $"{value.Class}; sign {value.Sign}; stored exponent {value.StoredExponent}; " +
            $"unbiased exponent {value.UnbiasedExponent}; exact {value.ExactDecimal}; " +
            $"{value.NormalizedBinary}";
        return Result($"binary{context.WidthBits}", value.ExactDecimal, detail, value.Class != FloatingPointClass.NaN);
    }

    private static InterpretationResult Rgb(InterpretationContext context, bool hasAlpha)
    {
        RgbaColor color = ColorMapper.MapRgb(context.ReadWholeBytes(), hasAlpha);
        string value = hasAlpha
            ? $"rgba({color.Red}, {color.Green}, {color.Blue}, {color.Alpha})"
            : $"rgb({color.Red}, {color.Green}, {color.Blue})";
        return Result(hasAlpha ? "rgba" : "rgb", value, $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}");
    }

    private static InterpretationResult Result(string id, string value, string? detail = null, bool valid = true) =>
        new(Registered.First(metadata => metadata.Id == id), value, detail, valid);

    private static InterpretationMetadata Metadata(
        string id,
        string displayName,
        InterpretationCategory category,
        int widthBits,
        string legend) =>
        new(id, displayName, category, widthBits, legend);

    private static string Quote(string value)
    {
        var output = new StringBuilder(value.Length + 2);
        output.Append('"');
        foreach (char character in value)
        {
            if (character is >= '\u0000' and <= '\u001F')
            {
                output.Append(ControlPicture(character));
            }
            else if (character == '\u007F')
            {
                output.Append(ControlPicture(character));
            }
            else if (character == '"')
            {
                output.Append("\\\"");
            }
            else
            {
                output.Append(character);
            }
        }

        output.Append('"');
        return output.ToString();
    }

    private static char ControlPicture(char character) => character switch
    {
        >= '\u0000' and <= '\u001F' => (char)('␀' + character),
        '\u007F' => '␡',
        _ => character
    };

    private static string FormatBase(BigInteger value, int radix)
    {
        if (value == 0)
        {
            return "0";
        }

        const string digits = "0123456789ABCDEF";
        var output = new StringBuilder();
        while (value > 0)
        {
            BigInteger remainder;
            value = BigInteger.DivRem(value, radix, out remainder);
            output.Insert(0, digits[(int)remainder]);
        }

        return output.ToString();
    }
}
