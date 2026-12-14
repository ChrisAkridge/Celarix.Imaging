using Celarix.Imaging.ByteViewObservatory.Core.Bits;

namespace Celarix.Imaging.ByteViewObservatory.Core.Interpretation;

public static class PixelColorMapper
{
    public static RgbaColor Map(ReadOnlySpan<byte> bytes, int bitsPerPixel, ByteOrder byteOrder)
    {
        int byteCount = (bitsPerPixel + 7) / 8;
        if (bitsPerPixel is < 1 or > 256 || bytes.Length < byteCount)
        {
            throw new ArgumentOutOfRangeException(nameof(bitsPerPixel));
        }

        if (bitsPerPixel == 1)
        {
            byte bit = (byte)((bytes[0] >> 7) * 255);
            return new(bit, bit, bit);
        }

        if (bitsPerPixel is 2 or 4 or 8)
        {
            int value = bitsPerPixel == 8
                ? bytes[0]
                : bytes[0] >> (8 - bitsPerPixel);
            byte gray = (byte)(value * 255 / ((1 << bitsPerPixel) - 1));
            return new(gray, gray, gray);
        }

        if (bitsPerPixel == 16)
        {
            ushort value = byteOrder == ByteOrder.BigEndian
                ? (ushort)((bytes[0] << 8) | bytes[1])
                : (ushort)((bytes[1] << 8) | bytes[0]);
            byte red = (byte)(((value >> 11) & 0x1F) * 255 / 31);
            byte green = (byte)(((value >> 5) & 0x3F) * 255 / 63);
            byte blue = (byte)((value & 0x1F) * 255 / 31);
            return new(red, green, blue);
        }

        if (bitsPerPixel == 32)
        {
            return byteOrder == ByteOrder.BigEndian
                ? new(bytes[0], bytes[1], bytes[2], bytes[3])
                : new(bytes[3], bytes[2], bytes[1], bytes[0]);
        }

        // Wider built-ins intentionally summarize the high 24 bits.
        return new(bytes[0], bytes[1], bytes[2]);
    }
}
