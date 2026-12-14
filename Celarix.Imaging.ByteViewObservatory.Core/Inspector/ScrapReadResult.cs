using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory.Core.Inspector;

public sealed record ScrapReadResult(
    ulong Offset,
    byte[] Bytes,
    int BytesAvailable,
    SourceReadError? Error)
{
    public bool Succeeded => Error is null;
}
