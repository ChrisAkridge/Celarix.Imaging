using Celarix.Imaging.ByteViewObservatory.Core.Inspector;
using Celarix.Imaging.ByteViewObservatory.Core.Sources;

namespace Celarix.Imaging.ByteViewObservatory.Test.Inspector;

public sealed class ByteRangeReaderTests
{
    [Fact]
    public async Task ShortSourceReadReportsOnlyCopiedBytes()
    {
        var source = new ShortReadSource();

        ByteRangeReadResult result = await ByteRangeReader.ReadAsync(source, 2, 8, 16);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.BytesAvailable);
        Assert.Equal(new byte[] { 2, 3, 4 }, result.Bytes[..3]);
    }

    private sealed class ShortReadSource : IByteSource
    {
        public ulong Length => 16;

        public SourceSnapshot Snapshot => new(Length, null, null);

        public ValueTask<SourceReadResult> ReadChunkAsync(
            ulong alignedOffset,
            Memory<byte> destination,
            CancellationToken cancellationToken = default)
        {
            destination.Span.Clear();
            for (int index = 0; index < 5; index++)
            {
                destination.Span[index] = (byte)index;
            }
            return ValueTask.FromResult(SourceReadResult.Success(5));
        }

        public SourceChangeResult CheckForChanges() =>
            new(SourceChangeState.Unchanged, Snapshot, null);
    }
}
