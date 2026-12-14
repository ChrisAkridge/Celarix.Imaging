using System.Globalization;
using System.Numerics;

namespace Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

public enum FloatingPointClass
{
    Zero,
    Subnormal,
    Normal,
    Infinity,
    NaN
}

public readonly record struct FloatingPointValue(
    int WidthBits,
    bool IsNegative,
    int StoredExponent,
    int UnbiasedExponent,
    ulong Fraction,
    ulong RawBits,
    FloatingPointClass Class,
    string ExactDecimal,
    string NormalizedBinary)
{
    public string Sign => IsNegative ? "-" : "+";
}

public static class FloatingPointInterpreter
{
    public static FloatingPointValue Decode(ulong rawBits, int widthBits)
    {
        (int exponentBits, int fractionBits, int bias) = widthBits switch
        {
            16 => (5, 10, 15),
            32 => (8, 23, 127),
            64 => (11, 52, 1023),
            _ => throw new ArgumentOutOfRangeException(nameof(widthBits),
                "IEEE binary interpretations are binary16, binary32, or binary64.")
        };

        ulong fractionMask = (1UL << fractionBits) - 1;
        ulong exponentMask = (1UL << exponentBits) - 1;
        ulong fraction = rawBits & fractionMask;
        int storedExponent = (int)((rawBits >> fractionBits) & exponentMask);
        bool negative = ((rawBits >> (fractionBits + exponentBits)) & 1) != 0;
        int maxExponent = (int)exponentMask;

        FloatingPointClass classification;
        int unbiasedExponent;
        string exactDecimal;
        string normalizedBinary;
        if (storedExponent == 0)
        {
            classification = fraction == 0
                ? FloatingPointClass.Zero
                : FloatingPointClass.Subnormal;
            unbiasedExponent = 1 - bias;
            exactDecimal = fraction == 0
                ? (negative ? "-0" : "0")
                : FormatExactPowerOfTwo(fraction, unbiasedExponent - fractionBits, negative);
            normalizedBinary = fraction == 0
                ? "0"
                : $"0.{Convert.ToString((long)fraction, 2).PadLeft(fractionBits, '0')} × 2^{unbiasedExponent}";
        }
        else if (storedExponent == maxExponent)
        {
            classification = fraction == 0 ? FloatingPointClass.Infinity : FloatingPointClass.NaN;
            unbiasedExponent = int.MaxValue;
            exactDecimal = fraction == 0 ? (negative ? "-∞" : "+∞") : "NaN";
            normalizedBinary = fraction == 0 ? "∞" : "NaN";
        }
        else
        {
            classification = FloatingPointClass.Normal;
            unbiasedExponent = storedExponent - bias;
            ulong significand = (1UL << fractionBits) | fraction;
            exactDecimal = FormatExactPowerOfTwo(
                significand,
                unbiasedExponent - fractionBits,
                negative);
            normalizedBinary =
                $"1.{Convert.ToString((long)fraction, 2).PadLeft(fractionBits, '0')} × 2^{unbiasedExponent}";
        }

        return new FloatingPointValue(
            widthBits,
            negative,
            storedExponent,
            unbiasedExponent,
            fraction,
            rawBits,
            classification,
            exactDecimal,
            normalizedBinary);
    }

    public static FloatingPointValue Decode(InterpretationContext context)
    {
        if (context.WidthBits is not (16 or 32 or 64) || !context.IsByteAligned)
        {
            throw new ArgumentException(
                "Floating-point interpretations require a byte-aligned binary16/32/64 range.",
                nameof(context));
        }

        return Decode((ulong)context.ReadUnsigned(), context.WidthBits);
    }

    private static string FormatExactPowerOfTwo(
        ulong significand,
        int binaryExponent,
        bool negative)
    {
        if (significand == 0)
        {
            return negative ? "-0" : "0";
        }

        BigInteger numerator = significand;
        string result;
        if (binaryExponent >= 0)
        {
            result = (numerator << binaryExponent).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            int decimalPlaces = -binaryExponent;
            BigInteger scaled = numerator * BigInteger.Pow(5, decimalPlaces);
            string digits = scaled.ToString(CultureInfo.InvariantCulture).PadLeft(decimalPlaces + 1, '0');
            int decimalIndex = digits.Length - decimalPlaces;
            result = digits.Insert(decimalIndex, ".").TrimEnd('0').TrimEnd('.');
        }

        return negative ? $"-{result}" : result;
    }
}
