using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Celarix.Imaging.ByteViewObservatory.Core.Library;

internal static class RgbaPngEncoder
{
    private static readonly uint[] CrcTable = CreateCrcTable();
    private static readonly byte[] PngSignature = [
        137, 80, 78, 71, 13, 10, 26, 10
    ];

    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        int bytesPerRow = checked(width * 4);
        int expectedLength = checked(bytesPerRow * height);
        if (rgba.Length != expectedLength)
        {
            throw new ArgumentException("The RGBA buffer does not match the requested dimensions.", nameof(rgba));
        }

        using var output = new MemoryStream();
        output.Write(PngSignature);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(output, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var deflater = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                deflater.WriteByte(0);
                deflater.Write(rgba.Slice(y * bytesPerRow, bytesPerRow));
            }
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);

        uint crc = 0xFFFF_FFFF;
        foreach (byte value in typeBytes)
        {
            crc = CrcTable[(int)((crc ^ value) & 0xFF)] ^ (crc >> 8);
        }

        foreach (byte value in data)
        {
            crc = CrcTable[(int)((crc ^ value) & 0xFF)] ^ (crc >> 8);
        }

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, ~crc);
        output.Write(crcBytes);
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0
                    ? 0xEDB8_8320 ^ (value >> 1)
                    : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}
