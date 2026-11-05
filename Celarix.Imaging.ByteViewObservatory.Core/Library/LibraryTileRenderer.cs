using Celarix.Imaging.ByteViewObservatory.Core.Bits;
using Celarix.Imaging.ByteViewObservatory.Core.Geometry;
using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory.Core.Library;

/// <summary>
/// Renders the first ByteVO Library slice: binary-family pages with a simple
/// grayscale mapper. Work is serialized and completed tiles are retained in an
/// experimental LRU cache.
/// </summary>
public sealed class LibraryTileRenderer
{
    public const int DefaultTileSize = 256;
    public const int DefaultCacheCapacity = 50;

    private const int PagesPerBookcaseSide = 32 * 32;
    private const long PagesPerBookcase = (long)PagesPerBookcaseSide * PagesPerBookcaseSide;
    private const double PagePitch = LibraryTileRequest.PagePitch;
    private static readonly RgbaColor BackgroundColor = new(0x17, 0x17, 0x17, 0xFF);
    private static readonly RgbaColor OccupiedPageColor = new(0x4A, 0x4A, 0x4A, 0xFF);
    private static readonly RgbaColor FailedPageColor = new(0x70, 0x22, 0x22, 0xFF);

    private readonly IByteSource source;
    private readonly int cacheCapacity;
    private readonly LruTileCache<LibraryTileKey, LibraryTileResult> cache;
    private readonly SemaphoreSlim serializedQueue = new(1, 1);

    public LibraryTileRenderer(
        IByteSource source,
        int cacheCapacity = DefaultCacheCapacity)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        if (cacheCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cacheCapacity));
        }

        this.cacheCapacity = cacheCapacity;
        cache = new LruTileCache<LibraryTileKey, LibraryTileResult>(cacheCapacity);
    }

    public int CacheCapacity => cacheCapacity;

    public async Task<LibraryTileResult> RenderAsync(
        LibraryTileRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        LibraryTileKey key = new(request);
        if (cache.TryGet(key, out LibraryTileResult? cached))
        {
            return cached;
        }

        await serializedQueue.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cache.TryGet(key, out cached))
            {
                return cached;
            }

            LibraryTileResult result = await RenderTileAsync(request, cancellationToken)
                .ConfigureAwait(false);

            cache.Add(key, result);
            return result;
        }
        finally
        {
            serializedQueue.Release();
        }
    }

    private async Task<LibraryTileResult> RenderTileAsync(
        LibraryTileRequest request,
        CancellationToken cancellationToken)
    {
        PageGeometry geometry = PageGeometry.ForBitsPerPixel(request.BitsPerPixel);
        if (geometry.IsTernaryMultiple)
        {
            throw new ArgumentException(
                "The first Library renderer supports binary-family depths only.",
                nameof(request));
        }

        byte[] image = CreateBackground(request.TileSize);
        double pixelsPerPage = request.PixelsPerPage;

        if (pixelsPerPage < request.TileSize)
        {
            RenderSampledPageOccupancy(image, request, geometry, pixelsPerPage);
            return new LibraryTileResult(LibraryTileStatus.Sampled, EncodePng(image, request.TileSize));
        }

        var pageData = new Dictionary<PageCoordinate, PageReadResult>();
        await LoadVisiblePagesAsync(
            request,
            geometry,
            pixelsPerPage,
            pageData,
            cancellationToken).ConfigureAwait(false);

        bool hasFailure = pageData.Values.Any(value => !value.Succeeded);
        string? errorMessage = pageData.Values
            .Where(value => !value.Succeeded)
            .Select(value => value.ErrorMessage)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        RenderDetailedPages(image, request, geometry, pixelsPerPage, pageData);

        return new LibraryTileResult(
            hasFailure ? LibraryTileStatus.Failed : LibraryTileStatus.Complete,
            EncodePng(image, request.TileSize),
            errorMessage);
    }

    private void RenderSampledPageOccupancy(
        byte[] image,
        LibraryTileRequest request,
        PageGeometry geometry,
        double pixelsPerPage)
    {
        for (int y = 0; y < request.TileSize; y++)
        {
            for (int x = 0; x < request.TileSize; x++)
            {
                if (!TryGetPageAtPixel(request, pixelsPerPage, x, y, out PageCoordinate page) ||
                    !IsOccupied(page, geometry.BytesPerPage))
                {
                    SetPixel(image, request.TileSize, x, y, BackgroundColor);
                    continue;
                }

                SetPixel(image, request.TileSize, x, y, OccupiedPageColor);
            }
        }
    }

    private void RenderDetailedPages(
        byte[] image,
        LibraryTileRequest request,
        PageGeometry geometry,
        double pixelsPerPage,
        IReadOnlyDictionary<PageCoordinate, PageReadResult> pageData)
    {
        for (int y = 0; y < request.TileSize; y++)
        {
            for (int x = 0; x < request.TileSize; x++)
            {
                if (!TryGetPageAtPixel(request, pixelsPerPage, x, y, out PageCoordinate page) ||
                    !pageData.TryGetValue(page, out PageReadResult? readResult))
                {
                    SetPixel(image, request.TileSize, x, y, BackgroundColor);
                    continue;
                }

                if (!readResult.Succeeded)
                {
                    SetPixel(image, request.TileSize, x, y, FailedPageColor);
                    continue;
                }

                int pagePixelX = GetPagePixelCoordinate(
                    request.TileX,
                    request.TileSize,
                    pixelsPerPage,
                    x,
                    page.X,
                    geometry.Width);
                int pagePixelY = GetPagePixelCoordinate(
                    request.TileY,
                    request.TileSize,
                    pixelsPerPage,
                    y,
                    page.Y,
                    geometry.Height);
                byte grayscale = GetGrayscaleValue(
                    readResult.Buffer,
                    readResult.BytesWritten,
                    readResult.PageOffset,
                    pagePixelX,
                    pagePixelY,
                    geometry);
                SetPixel(image, request.TileSize, x, y, new RgbaColor(grayscale, grayscale, grayscale, 0xFF));
            }
        }
    }

    private async Task LoadVisiblePagesAsync(
        LibraryTileRequest request,
        PageGeometry geometry,
        double pixelsPerPage,
        IDictionary<PageCoordinate, PageReadResult> pageData,
        CancellationToken cancellationToken)
    {
        double worldStartX = request.TileX * request.TileSize / pixelsPerPage;
        double worldStartY = request.TileY * request.TileSize / pixelsPerPage;
        double worldEndX = (request.TileX + 1d) * request.TileSize / pixelsPerPage;
        double worldEndY = (request.TileY + 1d) * request.TileSize / pixelsPerPage;

        long firstPageX = checked((long)Math.Floor(worldStartX / PagePitch));
        long firstPageY = checked((long)Math.Floor(worldStartY / PagePitch));
        long lastPageX = checked((long)Math.Floor((worldEndX - 1e-9) / PagePitch));
        long lastPageY = checked((long)Math.Floor((worldEndY - 1e-9) / PagePitch));

        for (long pageY = firstPageY; pageY <= lastPageY; pageY++)
        {
            for (long pageX = firstPageX; pageX <= lastPageX; pageX++)
            {
                var coordinate = new PageCoordinate(pageX, pageY);
                if (pageData.ContainsKey(coordinate))
                {
                    continue;
                }

                if (!TryGetPageInfo(coordinate, geometry.BytesPerPage, out PageInfo pageInfo))
                {
                    continue;
                }

                byte[] buffer = new byte[geometry.BytesPerPage];
                SourceReadResult readResult = await source.ReadChunkAsync(
                    pageInfo.Offset,
                    buffer,
                    cancellationToken).ConfigureAwait(false);

                pageData[coordinate] = readResult.Succeeded
                    ? PageReadResult.Success(pageInfo.Offset, buffer, readResult.BytesWritten)
                    : PageReadResult.Failure(readResult.Error?.Message ?? "The page could not be read.");
            }
        }
    }

    private bool IsOccupied(PageCoordinate coordinate, int pageBytes)
    {
        return TryGetPageInfo(coordinate, pageBytes, out _);
    }

    private bool TryGetPageInfo(PageCoordinate coordinate, int pageBytes, out PageInfo pageInfo)
    {
        pageInfo = default;
        if (coordinate.X < 0 || coordinate.Y < 0 || coordinate.Y >= PagesPerBookcaseSide)
        {
            return false;
        }

        long bookcaseX = coordinate.X / PagesPerBookcaseSide;
        long localX = coordinate.X % PagesPerBookcaseSide;
        long localY = coordinate.Y % PagesPerBookcaseSide;

        ulong pageIndex;
        try
        {
            pageIndex = checked(
                (ulong)bookcaseX * (ulong)PagesPerBookcase +
                (ulong)localY * PagesPerBookcaseSide +
                (ulong)localX);
        }
        catch (OverflowException)
        {
            return false;
        }

        ulong pageCount = ByteSourceChunkMath.GetChunkCount(source.Length, pageBytes);
        if (pageIndex >= pageCount)
        {
            return false;
        }

        ulong offset;
        try
        {
            offset = checked(pageIndex * (ulong)pageBytes);
        }
        catch (OverflowException)
        {
            return false;
        }

        pageInfo = new PageInfo(pageIndex, offset);
        return true;
    }

    private static bool TryGetPageAtPixel(
        LibraryTileRequest request,
        double pixelsPerPage,
        int pixelX,
        int pixelY,
        out PageCoordinate page)
    {
        double worldX = (request.TileX * request.TileSize + pixelX + 0.5) / pixelsPerPage;
        double worldY = (request.TileY * request.TileSize + pixelY + 0.5) / pixelsPerPage;
        long pageX = checked((long)Math.Floor(worldX / PagePitch));
        long pageY = checked((long)Math.Floor(worldY / PagePitch));
        double pageLocalX = worldX - (pageX * PagePitch);
        double pageLocalY = worldY - (pageY * PagePitch);

        if (pageLocalX >= 1d || pageLocalY >= 1d)
        {
            page = default;
            return false;
        }

        page = new PageCoordinate(pageX, pageY);
        return true;
    }

    private static int GetPagePixelCoordinate(
        long tileCoordinate,
        int tileSize,
        double pixelsPerPage,
        int tilePixel,
        long pageCoordinate,
        int pageDimension)
    {
        double worldCoordinate = (tileCoordinate * tileSize + tilePixel + 0.5) / pixelsPerPage;
        double pageLocalCoordinate = worldCoordinate - (pageCoordinate * PagePitch);
        int pagePixel = (int)Math.Floor(pageLocalCoordinate * pageDimension);
        return Math.Clamp(pagePixel, 0, pageDimension - 1);
    }

    private static byte GetGrayscaleValue(
        byte[] buffer,
        int validBytes,
        ulong pageOffset,
        int pagePixelX,
        int pagePixelY,
        PageGeometry geometry)
    {
        long pixelIndex = ((long)pagePixelY * geometry.Width) + pagePixelX;
        long bitOffset = pixelIndex * geometry.BitsPerPixel;
        var start = new BitAddress(
            pageOffset + (ulong)(bitOffset / 8),
            (int)(bitOffset % 8));

        if (geometry.BitsPerPixel <= 64)
        {
            ulong value = BitPacking.ReadUInt64(
                buffer,
                pageOffset,
                validBytes,
                start,
                geometry.BitsPerPixel);

            if (geometry.BitsPerPixel <= 8)
            {
                ulong maximum = (1UL << geometry.BitsPerPixel) - 1;
                return (byte)((value * 255) / maximum);
            }

            return (byte)(value >> (geometry.BitsPerPixel - 8));
        }

        Span<byte> prefix = stackalloc byte[1];
        BitPacking.CopyBits(buffer, pageOffset, validBytes, start, 8, prefix);
        return prefix[0];
    }

    private static byte[] EncodePng(byte[] image, int tileSize)
    {
        return RgbaPngEncoder.Encode(image, tileSize, tileSize);
    }

    private static byte[] CreateBackground(int tileSize)
    {
        byte[] image = new byte[checked(tileSize * tileSize * 4)];
        for (int y = 0; y < tileSize; y++)
        {
            for (int x = 0; x < tileSize; x++)
            {
                SetPixel(image, tileSize, x, y, BackgroundColor);
            }
        }

        return image;
    }

    private static void SetPixel(byte[] image, int tileSize, int x, int y, RgbaColor color)
    {
        int index = ((y * tileSize) + x) * 4;
        image[index] = color.Red;
        image[index + 1] = color.Green;
        image[index + 2] = color.Blue;
        image[index + 3] = color.Alpha;
    }

    private static void ValidateRequest(LibraryTileRequest request)
    {
        if (request.TileSize <= 0 || (request.TileSize & (request.TileSize - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                "Library tile dimensions must be a positive power of two.");
        }

        if (request.Zoom is < -30 or > 30)
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                "Library zoom must remain within the supported power-of-two range.");
        }

        if (request.BitsPerPixel is not (1 or 2 or 4 or 8 or 16 or 32 or 64 or 128 or 256))
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                "The first Library renderer supports binary-family depths only.");
        }
    }

    private readonly record struct LibraryTileKey(
        long TileX,
        long TileY,
        int Zoom,
        int BitsPerPixel,
        int TileSize)
    {
        public LibraryTileKey(LibraryTileRequest request)
            : this(request.TileX, request.TileY, request.Zoom, request.BitsPerPixel, request.TileSize)
        {
        }
    }

    private readonly record struct PageCoordinate(long X, long Y);

    private readonly record struct PageInfo(ulong Index, ulong Offset);

    private readonly record struct RgbaColor(byte Red, byte Green, byte Blue, byte Alpha);

    private sealed record PageReadResult(
        bool Succeeded,
        ulong PageOffset,
        byte[] Buffer,
        int BytesWritten,
        string? ErrorMessage)
    {
        public static PageReadResult Success(ulong pageOffset, byte[] buffer, int bytesWritten) =>
            new(true, pageOffset, buffer, bytesWritten, null);

        public static PageReadResult Failure(string message) =>
            new(false, 0, [], 0, message);
    }
}
