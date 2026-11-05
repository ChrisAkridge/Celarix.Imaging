namespace Celarix.Imaging.ByteViewObservatory.Core.Library;

public readonly record struct LibraryTileRequest(
    long TileX,
    long TileY,
    int Zoom,
    int BitsPerPixel,
    int TileSize = 256)
{
    public const int ReferencePageSize = 256;
    public const int PageMarginPixels = 16;
    public const double PagePitch =
        1d + ((double)PageMarginPixels / ReferencePageSize);

    public double PixelsPerPage => Math.Pow(2, Zoom);
}
