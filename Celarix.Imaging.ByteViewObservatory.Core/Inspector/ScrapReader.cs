using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory.Core.Inspector;

public static class ScrapReader
{
    public static async ValueTask<ScrapReadResult> ReadAsync(
        IByteSource source,
        ulong offset,
        ScrapDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        ByteSourceFamily family = definition.ByteLength == ByteSourceChunkSizes.TernaryMultiple / 1024
            ? ByteSourceFamily.TernaryMultiple
            : ByteSourceFamily.BinaryPowerOfTwo;
        int chunkSize = ByteSourceChunkSizes.ForFamily(family);
        ByteRangeReadResult result = await ByteRangeReader.ReadAsync(
            source,
            offset,
            definition.ByteLength,
            chunkSize,
            cancellationToken).ConfigureAwait(false);
        return new ScrapReadResult(
            result.Offset,
            result.Bytes,
            result.BytesAvailable,
            result.Error);
    }
}
