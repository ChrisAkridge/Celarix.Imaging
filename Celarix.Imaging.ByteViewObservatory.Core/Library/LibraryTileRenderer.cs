using Celarix.Imaging.ByteViewObservatory.Core.Bits;
using Celarix.Imaging.ByteViewObservatory.Core.Geometry;
using Celarix.Imaging.ByteViewObservatory.Core.Interpretation;
using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory.Core.Library;

/// <summary>
/// Renders the first ByteVO Library slice: binary-family pages with a simple
/// built-in color mapper. Work is serialized and completed tiles are retained in an
/// experimental LRU cache.
/// </summary>
public sealed class LibraryTileRenderer
{
    public const int DefaultTileSize = 256;
    public const int DefaultCacheCapacity = 50;

    private const int PagesPerBookcaseSide = 32 * 32;
    private const int PagesPerVolumeSide = 32;
    private const ulong PagesPerVolume = PagesPerVolumeSide * PagesPerVolumeSide;
    private const long PagesPerBookcase = (long)PagesPerBookcaseSide * PagesPerBookcaseSide;
    private const double PageMargin = (double)LibraryTileRequest.PageMarginPixels / LibraryTileRequest.ReferencePageSize;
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
                    geometry.Width,
                    GetPageDisplaySize(geometry).Width);
                int pagePixelY = GetPagePixelCoordinate(
                    request.TileY,
                    request.TileSize,
                    pixelsPerPage,
                    y,
                    page.Y,
                    geometry.Height,
                    GetPageDisplaySize(geometry).Height);
                long pixelBitOffset = ((long)pagePixelY * geometry.Width + pagePixelX) * geometry.BitsPerPixel;
                if (pixelBitOffset >= (long)readResult.BytesWritten * 8)
                {
                    SetPixel(image, request.TileSize, x, y, BackgroundColor);
                    continue;
                }
                RgbaColor color = GetPixelColor(
                    readResult.Buffer,
                    readResult.BytesWritten,
                    readResult.PageOffset,
                    pagePixelX,
                    pagePixelY,
                    geometry,
                    request.ByteOrder);
                SetPixel(image, request.TileSize, x, y, color);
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
        (double pageWidth, double pageHeight) = GetPageDisplaySize(geometry);
        double pitchX = pageWidth + PageMargin;
        double pitchY = pageHeight + PageMargin;
        double worldStartX = request.TileX * request.TileSize / pixelsPerPage;
        double worldStartY = request.TileY * request.TileSize / pixelsPerPage;
        double worldEndX = (request.TileX + 1d) * request.TileSize / pixelsPerPage;
        double worldEndY = (request.TileY + 1d) * request.TileSize / pixelsPerPage;

        long firstPageX = checked((long)Math.Floor(worldStartX / pitchX));
        long firstPageY = checked((long)Math.Floor(worldStartY / pitchY));
        long lastPageX = checked((long)Math.Floor((worldEndX - 1e-9) / pitchX));
        long lastPageY = checked((long)Math.Floor((worldEndY - 1e-9) / pitchY));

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
        long bookcaseLocalX = coordinate.X % PagesPerBookcaseSide;
        long volumeX = bookcaseLocalX / PagesPerVolumeSide;
        long pageX = bookcaseLocalX % PagesPerVolumeSide;
        long volumeY = coordinate.Y / PagesPerVolumeSide;
        long pageY = coordinate.Y % PagesPerVolumeSide;

        ulong pageIndex;
        try
        {
            pageIndex = checked(
                (ulong)bookcaseX * (ulong)PagesPerBookcase +
                ((ulong)volumeY * PagesPerVolumeSide + (ulong)volumeX) * PagesPerVolume +
                (ulong)pageY * PagesPerVolumeSide +
                (ulong)pageX);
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
        PageGeometry geometry = PageGeometry.ForBitsPerPixel(request.BitsPerPixel);
        (double pageWidth, double pageHeight) = GetPageDisplaySize(geometry);
        double pitchX = pageWidth + PageMargin;
        double pitchY = pageHeight + PageMargin;
        double worldX = (request.TileX * request.TileSize + pixelX + 0.5) / pixelsPerPage;
        double worldY = (request.TileY * request.TileSize + pixelY + 0.5) / pixelsPerPage;
        long pageX = checked((long)Math.Floor(worldX / pitchX));
        long pageY = checked((long)Math.Floor(worldY / pitchY));
        double pageLocalX = worldX - (pageX * pitchX);
        double pageLocalY = worldY - (pageY * pitchY);

        if (pageLocalX >= pageWidth || pageLocalY >= pageHeight)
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
        int pageDimension,
        double pageDisplayDimension)
    {
        double worldCoordinate = (tileCoordinate * tileSize + tilePixel + 0.5) / pixelsPerPage;
        double pitch = pageDisplayDimension + PageMargin;
        double pageLocalCoordinate = worldCoordinate - (pageCoordinate * pitch);
        int pagePixel = (int)Math.Floor(pageLocalCoordinate / pageDisplayDimension * pageDimension);
        return Math.Clamp(pagePixel, 0, pageDimension - 1);
    }

    private static (double Width, double Height) GetPageDisplaySize(PageGeometry geometry)
    {
        int longestSide = Math.Max(geometry.Width, geometry.Height);
        return ((double)geometry.Width / longestSide, (double)geometry.Height / longestSide);
    }

    private static RgbaColor GetPixelColor(
        byte[] buffer,
        int validBytes,
        ulong pageOffset,
        int pagePixelX,
        int pagePixelY,
        PageGeometry geometry,
        ByteOrder byteOrder)
    {
        long pixelIndex = ((long)pagePixelY * geometry.Width) + pagePixelX;
        long bitOffset = pixelIndex * geometry.BitsPerPixel;
        var start = new BitAddress(
            pageOffset + (ulong)(bitOffset / 8),
            (int)(bitOffset % 8));

        Span<byte> value = stackalloc byte[(geometry.BitsPerPixel + 7) / 8];
        BitPacking.CopyBits(
            buffer,
            pageOffset,
            validBytes,
            start,
            geometry.BitsPerPixel,
            value);
        return PixelColorMapper.Map(value, geometry.BitsPerPixel, byteOrder);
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
        int TileSize,
        ByteOrder ByteOrder)
    {
        public LibraryTileKey(LibraryTileRequest request)
            : this(request.TileX, request.TileY, request.Zoom, request.BitsPerPixel, request.TileSize, request.ByteOrder)
        {
        }
    }

    private readonly record struct PageCoordinate(long X, long Y);

    private readonly record struct PageInfo(ulong Index, ulong Offset);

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
