using Celarix.Imaging.ByteViewObservatory.Core.Geometry;

namespace Celarix.Imaging.ByteViewObservatory.Core.Inspector;

public readonly record struct ScrapDefinition(
    int ByteLength,
    int Width,
    int Height,
    int BitsPerPixel)
{
    public static ScrapDefinition ForBitsPerPixel(int bitsPerPixel)
    {
        PageGeometry geometry = PageGeometry.ForBitsPerPixel(bitsPerPixel);
        const int pixelCount = 32 * 32;
        int byteLength = checked((pixelCount * bitsPerPixel + 7) / 8);
        return new(byteLength, 32, 32, bitsPerPixel);
    }

    public ulong AlignOffset(ulong offset) => offset - (offset % (ulong)ByteLength);
}
