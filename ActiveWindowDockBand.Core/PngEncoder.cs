using System.Buffers.Binary;
using System.IO.Compression;

namespace ActiveWindowDockBand.Core;

/// <summary>
/// Pure managed 32-bit RGBA PNG encoder with no external dependencies (AOT/trim-safe).
/// </summary>
public static class PngEncoder
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] EncodeBgra32(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        long expectedLength = (long)width * height * 4;
        if (bgraPixels.Length < expectedLength)
        {
            throw new ArgumentException(
                $"Pixel buffer is too small. Expected at least {expectedLength} bytes, got {bgraPixels.Length}.",
                nameof(bgraPixels));
        }

        byte[] idatPayload = CompressRgbaScanlines(bgraPixels, width, height);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8; // Bit depth: 8
        ihdr[9] = 6; // Color type: Truecolor with alpha (RGBA)
        ihdr[10] = 0; // Compression method: deflate
        ihdr[11] = 0; // Filter method: adaptive
        ihdr[12] = 0; // Interlace method: none

        using var output = new MemoryStream(PngSignature.Length + 25 + (12 + idatPayload.Length) + 12);
        output.Write(PngSignature);
        WriteChunk(output, "IHDR"u8, ihdr);
        WriteChunk(output, "IDAT"u8, idatPayload);
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static byte[] CompressRgbaScanlines(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        int stride = width * 4;
        byte[] scanline = new byte[stride + 1];
        scanline[0] = 0; // Filter type: None

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                int rowOffset = y * stride;
                for (int x = 0; x < stride; x += 4)
                {
                    int src = rowOffset + x;
                    int dst = x + 1;
                    scanline[dst] = bgraPixels[src + 2];     // R
                    scanline[dst + 1] = bgraPixels[src + 1]; // G
                    scanline[dst + 2] = bgraPixels[src];     // B
                    scanline[dst + 3] = bgraPixels[src + 3]; // A
                }

                zlib.Write(scanline, 0, scanline.Length);
            }
        }

        return compressed.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(type);
        if (!data.IsEmpty)
        {
            stream.Write(data);
        }

        uint crc = ComputeCrc32(type, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        foreach (byte b in type)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? 0xEDB8_8320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
