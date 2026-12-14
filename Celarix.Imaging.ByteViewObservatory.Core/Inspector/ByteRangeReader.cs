using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory.Core.Inspector;

public static class ByteRangeReader
{
    public static async ValueTask<ByteRangeReadResult> ReadAsync(
        IByteSource source,
        ulong offset,
        int length,
        int chunkSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);

        byte[] bytes = new byte[length];
        if (length == 0 || offset >= source.Length)
        {
            return new ByteRangeReadResult(offset, bytes, 0, null);
        }

        ulong requestedLength = (ulong)length;
        ulong requestedEnd = offset > ulong.MaxValue - requestedLength
            ? ulong.MaxValue
            : offset + requestedLength;
        requestedEnd = Math.Min(source.Length, requestedEnd);
        int bytesAvailable = 0;
        ulong alignedOffset = offset / (ulong)chunkSize * (ulong)chunkSize;

        while (alignedOffset < requestedEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] chunk = new byte[chunkSize];
            SourceReadResult readResult = await source.ReadChunkAsync(
                alignedOffset,
                chunk,
                cancellationToken).ConfigureAwait(false);

            if (!readResult.Succeeded)
            {
                return new ByteRangeReadResult(offset, bytes, 0, readResult.Error);
            }

            ulong chunkEnd = Math.Min(
                alignedOffset + (ulong)readResult.BytesWritten,
                requestedEnd);
            ulong copyStart = Math.Max(offset, alignedOffset);
            if (chunkEnd > copyStart)
            {
                int sourceIndex = checked((int)(copyStart - alignedOffset));
                int destinationIndex = checked((int)(copyStart - offset));
                int copyLength = checked((int)(chunkEnd - copyStart));
                chunk.AsSpan(sourceIndex, copyLength)
                    .CopyTo(bytes.AsSpan(destinationIndex, copyLength));
                bytesAvailable = destinationIndex + copyLength;
            }

            if (readResult.BytesWritten < chunkSize)
            {
                break;
            }

            alignedOffset = checked(alignedOffset + (ulong)chunkSize);
        }

        return new ByteRangeReadResult(offset, bytes, bytesAvailable, null);
    }
}
