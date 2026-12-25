using System.Buffers.Binary;
using ActiveWindowDockBand.Core;

namespace ActiveWindowDockBand.Tests;

public sealed class WindowIconExtractorTests
{
    [Fact]
    public void PngEncoder_ValidBgraPixels_WritesValidPngSignatureAndChunks()
    {
        // 2x2 BGRA image
        byte[] pixels =
        [
            255, 0, 0, 255,   0, 255, 0, 255,
            0, 0, 255, 255,   255, 255, 255, 128,
        ];

        byte[] png = PngEncoder.EncodeBgra32(pixels, 2, 2);

        // PNG signature: 89 50 4E 47 0D 0A 1A 0A
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[0..8]);
        // IHDR length (13) + type ("IHDR") + width (2) + height (2)
        Assert.Equal(13, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8, 4)));
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        // Ends with IEND chunk (length 0, type "IEND", CRC 4 bytes)
        Assert.Equal("IEND"u8.ToArray(), png[^8..^4]);
    }

    [Fact]
    public void PngEncoder_InvalidArguments_Throws()
    {
        byte[] tiny = new byte[4];
        Assert.Throws<ArgumentOutOfRangeException>(() => PngEncoder.EncodeBgra32(tiny, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PngEncoder.EncodeBgra32(tiny, 1, -1));
        Assert.Throws<ArgumentException>(() => PngEncoder.EncodeBgra32(tiny, 2, 2));
    }

    [Fact]
    public void GetCacheKey_DesktopOrZeroHandle_ReturnsNull()
    {
        var extractor = new WindowIconExtractor(_ => [1, 2, 3]);

        Assert.Null(extractor.GetCacheKey(ActiveWindowInfo.Empty));
        Assert.Null(extractor.GetCacheKey(new ActiveWindowInfo(0x10, "Desktop", "explorer", @"C:\Windows\explorer.exe", "Progman", true)));
        Assert.Null(extractor.GetCacheKey(new ActiveWindowInfo(0, "No handle", "app", @"C:\app.exe", "Cls", false)));
    }

    [Fact]
    public void TryGetPngBytes_CachesByExecutablePathCaseInsensitive()
    {
        int calls = 0;
        var extractor = new WindowIconExtractor(_ =>
        {
            calls++;
            return [9, 8, 7];
        });

        var first = new ActiveWindowInfo(0x1, "File A", "Code", @"C:\Apps\Code.exe", "Cls", false);
        var second = new ActiveWindowInfo(0x2, "File B", "Code", @"c:\apps\code.exe", "Cls", false);

        byte[]? icon1 = extractor.TryGetPngBytes(first);
        byte[]? icon2 = extractor.TryGetPngBytes(second);

        Assert.Equal(1, calls);
        Assert.Equal(1, extractor.CachedCount);
        Assert.Same(icon1, icon2);
    }

    [Fact]
    public void TryGetPngBytes_ExtractorReturnsNullOrThrows_ReturnsNullWithoutCaching()
    {
        var nullExtractor = new WindowIconExtractor(_ => null);
        var throwingExtractor = new WindowIconExtractor(_ => throw new InvalidOperationException("boom"));
        var info = new ActiveWindowInfo(0x1, "App", "app", @"C:\app.exe", "Cls", false);

        Assert.Null(nullExtractor.TryGetPngBytes(info));
        Assert.Equal(0, nullExtractor.CachedCount);

        Assert.Null(throwingExtractor.TryGetPngBytes(info));
        Assert.Equal(0, throwingExtractor.CachedCount);
    }

    [Fact]
    public void TryGetPngBytes_EvictsOldestEntriesAtMaxCapacity()
    {
        int calls = 0;
        var extractor = new WindowIconExtractor(_ => [(byte)++calls], maxCacheEntries: 2);

        var a = new ActiveWindowInfo(0x1, "A", "a", @"C:\a.exe", "Cls", false);
        var b = new ActiveWindowInfo(0x2, "B", "b", @"C:\b.exe", "Cls", false);
        var c = new ActiveWindowInfo(0x3, "C", "c", @"C:\c.exe", "Cls", false);

        _ = extractor.TryGetPngBytes(a); // call 1 -> cache [a]
        _ = extractor.TryGetPngBytes(b); // call 2 -> cache [a, b]
        _ = extractor.TryGetPngBytes(c); // call 3 -> evicts a, cache [b, c]

        Assert.Equal(2, extractor.CachedCount);
        Assert.Equal(3, calls);

        _ = extractor.TryGetPngBytes(b); // hit
        Assert.Equal(3, calls);

        _ = extractor.TryGetPngBytes(a); // miss (was evicted) -> call 4
        Assert.Equal(4, calls);

        extractor.Clear();
        Assert.Equal(0, extractor.CachedCount);
    }
}
