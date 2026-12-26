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

    [Theory]
    [InlineData("ApplicationFrameHost")]
    [InlineData("applicationframehost")]
    [InlineData("APPLICATIONFRAMEHOST")]
    public void GetCacheKey_ApplicationFrameHost_ReturnsNull(string processName)
    {
        var extractor = new WindowIconExtractor(_ => [1, 2, 3]);
        var info = new ActiveWindowInfo(
            0x200,
            "Impostazioni",
            processName,
            @"C:\Windows\System32\ApplicationFrameHost.exe",
            "ApplicationFrameWindow",
            IsDesktopOrShell: false);

        Assert.Null(extractor.GetCacheKey(info));
    }

    [Fact]
    public void TryGetDesktopIconPngBytes_UsesInjectedProviderAndSwallowsExceptions()
    {
        byte[] expected = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var extractor = new WindowIconExtractor(_ => null, desktopIconExtractor: () => expected);
        var throwingExtractor = new WindowIconExtractor(_ => null, desktopIconExtractor: () => throw new InvalidOperationException("boom"));

        Assert.Same(expected, extractor.TryGetDesktopIconPngBytes());
        Assert.Null(throwingExtractor.TryGetDesktopIconPngBytes());
    }

    [Fact]
    public void DesktopIconExtractor_TryGetDesktopIconPngBytes_ReturnsValidCachedPng()
    {
        byte[]? first = DesktopIconExtractor.TryGetDesktopIconPngBytes();
        byte[]? second = DesktopIconExtractor.TryGetDesktopIconPngBytes();

        if (first is null)
        {
            // Tolerate environments without desktop shell icon resources.
            Assert.Null(second);
            return;
        }

        Assert.True(first.Length > 8);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, first[0..8]);
        Assert.Same(first, second);
    }

    [Fact]
    public void GetCacheKey_WithApplicationUserModelId_PrioritizesNormalizedAumid()
    {
        var extractor = new WindowIconExtractor(_ => [1, 2, 3]);

        var withExe = new ActiveWindowInfo(
            0x300,
            "Settings",
            "SystemSettings",
            @"C:\Windows\ImmersiveControlPanel\SystemSettings.exe",
            "ApplicationFrameWindow",
            IsDesktopOrShell: false,
            ApplicationUserModelId: "  windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel  ");

        var withFrameHost = new ActiveWindowInfo(
            0x301,
            "Calculator",
            "ApplicationFrameHost",
            @"C:\Windows\System32\ApplicationFrameHost.exe",
            "ApplicationFrameWindow",
            IsDesktopOrShell: false,
            ApplicationUserModelId: "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");

        Assert.Equal(
            "aumid:WINDOWS.IMMERSIVECONTROLPANEL_CW5N1H2TXYEWY!MICROSOFT.WINDOWS.IMMERSIVECONTROLPANEL",
            extractor.GetCacheKey(withExe));
        Assert.Equal(
            "aumid:MICROSOFT.WINDOWSCALCULATOR_8WEKYB3D8BBWE!APP",
            extractor.GetCacheKey(withFrameHost));
    }

    [Fact]
    public void TryConvertBitmapToPng_ZeroHandle_ReturnsNull()
    {
        Assert.Null(WindowIconExtractor.TryConvertBitmapToPng(0));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("NonExistent.FakePackage_0000000000000!App")]
    public void UwpAppIconExtractor_NonExistentOrBlankAumid_ReturnsNullWithoutThrowing(string? aumid)
    {
        Assert.Null(UwpAppIconExtractor.TryExtractAumidIconPng(aumid));
    }

    [Fact]
    public void UwpAppIconExtractor_SystemSettingsAumid_ExtractsValidPng()
    {
        const string settingsAumid =
            "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

        byte[]? png = UwpAppIconExtractor.TryExtractAumidIconPng(settingsAumid);

        Assert.NotNull(png);
        Assert.True(png.Length > 24);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[0..8]);
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal("IEND"u8.ToArray(), png[^8..^4]);
    }
}
