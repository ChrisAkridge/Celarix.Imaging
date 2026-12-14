using System.Numerics;
using Celarix.Imaging.ByteViewObservatory.Core.Bits;

namespace Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

/// <summary>
/// Describes one bit range and the source bytes available around it. Reads are
/// MSB-first; byte order is applied only after the bits have been grouped.
/// </summary>
public readonly record struct InterpretationContext(
    ReadOnlyMemory<byte> Bytes,
    ulong SourceOffset,
    int ValidBytes,
    BitAddress Start,
    int WidthBits,
    ByteOrder ByteOrder = ByteOrder.BigEndian)
{
    public bool IsByteAligned => Start.BitIndex == 0 && WidthBits % 8 == 0;

    public BigInteger ReadUnsigned()
    {
        ValidateWidth();
        byte[] buffer = new byte[(WidthBits + 7) / 8];
        BitPacking.CopyBits(
            Bytes.Span,
            SourceOffset,
            ValidBytes,
            Start,
            WidthBits,
            buffer,
            ByteOrder);

        BigInteger value = new(buffer, isUnsigned: true, isBigEndian: true);
        int paddingBits = buffer.Length * 8 - WidthBits;
        return paddingBits == 0 ? value : value >> paddingBits;
    }

    public BigInteger ReadSigned()
    {
        BigInteger unsigned = ReadUnsigned();
        BigInteger signBit = BigInteger.One << (WidthBits - 1);
        return (unsigned & signBit) == 0
            ? unsigned
            : unsigned - (BigInteger.One << WidthBits);
    }

    public byte[] ReadWholeBytes()
    {
        if (!IsByteAligned)
        {
            throw new InvalidOperationException(
                "A byte interpretation requires a byte-aligned bit range.");
        }

        byte[] buffer = new byte[WidthBits / 8];
        BitPacking.CopyBits(
            Bytes.Span,
            SourceOffset,
            ValidBytes,
            Start,
            WidthBits,
            buffer,
            ByteOrder.BigEndian);
        return buffer;
    }

    private void ValidateWidth()
    {
        if (WidthBits is < 1 or > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(WidthBits));
        }

        if (ValidBytes is < 0 or > int.MaxValue || ValidBytes > Bytes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(ValidBytes));
        }
    }
}
