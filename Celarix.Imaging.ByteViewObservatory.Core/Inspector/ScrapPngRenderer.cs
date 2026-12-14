using Celarix.Imaging.ByteViewObservatory.Core.Library;
using Celarix.Imaging.ByteViewObservatory.Core.Interpretation;
using Celarix.Imaging.ByteViewObservatory.Core.Bits;

namespace Celarix.Imaging.ByteViewObservatory.Core.Inspector;

public static class ScrapPngRenderer
{
    public static byte[] RenderBytes(ReadOnlySpan<byte> bytes, ScrapDefinition definition)
    {
        int pixelCount = checked(definition.Width * definition.Height);
        if (bytes.Length < definition.ByteLength)
        {
            throw new ArgumentException(
                "The scrap buffer is smaller than the requested image.",
                nameof(bytes));
        }

        byte[] rgba = new byte[checked(pixelCount * 4)];
        Span<byte> value = stackalloc byte[32];
        for (int index = 0; index < pixelCount; index++)
        {
            int bitOffset = index * definition.BitsPerPixel;
            int byteOffset = bitOffset / 8;
            int bitIndex = bitOffset % 8;
            int requiredBytes = (bitIndex + definition.BitsPerPixel + 7) / 8;
            if (byteOffset >= definition.ByteLength)
            {
                continue;
            }
            value.Clear();
            BitPacking.CopyBits(
                bytes,
                0,
                definition.ByteLength,
                new BitAddress((ulong)byteOffset, bitIndex),
                definition.BitsPerPixel,
                value[..((definition.BitsPerPixel + 7) / 8)]);
            RgbaColor color = PixelColorMapper.Map(
                value[..requiredBytes], definition.BitsPerPixel, ByteOrder.BigEndian);
            int rgbaIndex = index * 4;
            rgba[rgbaIndex] = color.Red;
            rgba[rgbaIndex + 1] = color.Green;
            rgba[rgbaIndex + 2] = color.Blue;
            rgba[rgbaIndex + 3] = color.Alpha;
        }

        return RgbaPngEncoder.Encode(rgba, definition.Width, definition.Height);
    }
}
