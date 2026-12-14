namespace Celarix.Imaging.ByteViewObservatory.Core.Library;

public sealed record LibraryTileResult(
    LibraryTileStatus Status,
    byte[] PngBytes,
    string? ErrorMessage = null);
