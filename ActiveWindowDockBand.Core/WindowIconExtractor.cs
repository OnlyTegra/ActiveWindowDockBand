using System.Runtime.InteropServices;

namespace ActiveWindowDockBand.Core;

public sealed class WindowIconExtractor : IWindowIconProvider
{
    public const int DefaultMaxCacheEntries = 128;
    private const int MaxIconDimension = 256;
    private const uint SendMessageTimeoutMs = 100;

    private readonly Func<ActiveWindowInfo, byte[]?> _extractor;
    private readonly Func<byte[]?> _desktopIconExtractor;
    private readonly int _maxCacheEntries;
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, byte[]> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _insertionOrder = new();

    public WindowIconExtractor(int maxCacheEntries = DefaultMaxCacheEntries)
        : this(ExtractFromWin32, maxCacheEntries, DesktopIconExtractor.TryGetDesktopIconPngBytes)
    {
    }

    public WindowIconExtractor(
        Func<ActiveWindowInfo, byte[]?> extractor,
        int maxCacheEntries = DefaultMaxCacheEntries,
        Func<byte[]?>? desktopIconExtractor = null)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCacheEntries);

        _extractor = extractor;
        _maxCacheEntries = maxCacheEntries;
        _desktopIconExtractor = desktopIconExtractor ?? DesktopIconExtractor.TryGetDesktopIconPngBytes;
    }

    public int CachedCount
    {
        get
        {
            lock (_cacheLock)
            {
                return _cache.Count;
            }
        }
    }

    public string? GetCacheKey(ActiveWindowInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        if (info.IsDesktopOrShell || info.WindowHandle == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(info.ApplicationUserModelId))
        {
            return "aumid:" + info.ApplicationUserModelId.Trim().ToUpperInvariant();
        }

        if (string.Equals(info.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(info.ExecutablePath))
        {
            return info.ExecutablePath.Trim().ToUpperInvariant();
        }

        if (!string.IsNullOrWhiteSpace(info.ProcessName))
        {
            return "proc:" + info.ProcessName.Trim().ToUpperInvariant();
        }

        return null;
    }

    public byte[]? TryGetPngBytes(ActiveWindowInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        string? cacheKey = GetCacheKey(info);
        if (cacheKey is null)
        {
            return null;
        }

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(cacheKey, out byte[]? cached))
            {
                return cached;
            }
        }

        byte[]? extracted;
        try
        {
            extracted = _extractor(info);
        }
        catch
        {
            return null;
        }

        if (extracted is null || extracted.Length == 0)
        {
            return null;
        }

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(cacheKey, out byte[]? existing))
            {
                return existing;
            }

            while (_cache.Count >= _maxCacheEntries && _insertionOrder.TryDequeue(out string? oldest))
            {
                _cache.Remove(oldest);
            }

            _cache[cacheKey] = extracted;
            _insertionOrder.Enqueue(cacheKey);
        }

        return extracted;
    }

    public byte[]? TryGetDesktopIconPngBytes()
    {
        try
        {
            return _desktopIconExtractor();
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        lock (_cacheLock)
        {
            _cache.Clear();
            _insertionOrder.Clear();
        }
    }

    private static byte[]? ExtractFromWin32(ActiveWindowInfo info)
    {
        if (!string.IsNullOrWhiteSpace(info.ApplicationUserModelId))
        {
            byte[]? fromAumid = UwpAppIconExtractor.TryExtractAumidIconPng(info.ApplicationUserModelId);
            if (fromAumid is { Length: > 0 })
            {
                return fromAumid;
            }
        }

        nint hIcon = TryGetWindowOrClassIcon(info.WindowHandle);
        if (hIcon != 0)
        {
            byte[]? fromWindow = TryConvertIconToPng(hIcon);
            if (fromWindow is not null)
            {
                return fromWindow;
            }
        }

        if (!string.IsNullOrWhiteSpace(info.ExecutablePath))
        {
            return TryExtractExecutableIconPng(info.ExecutablePath);
        }

        return null;
    }

    private static nint TryGetWindowOrClassIcon(nint hwnd)
    {
        if (hwnd == 0)
        {
            return 0;
        }

        nint hIcon = SendGetIcon(hwnd, NativeMethods.ICON_SMALL2);
        if (hIcon == 0)
        {
            hIcon = SendGetIcon(hwnd, NativeMethods.ICON_SMALL);
        }

        if (hIcon == 0)
        {
            hIcon = SendGetIcon(hwnd, NativeMethods.ICON_BIG);
        }

        if (hIcon == 0)
        {
            hIcon = NativeMethods.GetClassLongPtrW(hwnd, NativeMethods.GCLP_HICONSM);
        }

        if (hIcon == 0)
        {
            hIcon = NativeMethods.GetClassLongPtrW(hwnd, NativeMethods.GCLP_HICON);
        }

        return hIcon;
    }

    private static nint SendGetIcon(nint hwnd, nuint iconType)
    {
        nint result = NativeMethods.SendMessageTimeoutW(
            hwnd,
            NativeMethods.WM_GETICON,
            iconType,
            0,
            NativeMethods.SMTO_ABORTIFHUNG,
            SendMessageTimeoutMs,
            out nint lpdwResult);

        return result != 0 ? lpdwResult : 0;
    }

    private static byte[]? TryExtractExecutableIconPng(string executablePath)
    {
        nint[] largeIcons = [0];
        nint[] smallIcons = [0];
        try
        {
            uint extractedCount = NativeMethods.ExtractIconExW(executablePath, 0, largeIcons, smallIcons, 1);
            if (extractedCount == 0)
            {
                return null;
            }

            nint chosen = largeIcons[0] != 0 ? largeIcons[0] : smallIcons[0];
            return chosen != 0 ? TryConvertIconToPng(chosen) : null;
        }
        finally
        {
            if (largeIcons[0] != 0)
            {
                _ = NativeMethods.DestroyIcon(largeIcons[0]);
            }

            if (smallIcons[0] != 0)
            {
                _ = NativeMethods.DestroyIcon(smallIcons[0]);
            }
        }
    }

    internal static byte[]? TryConvertBitmapToPng(nint hBitmap)
    {
        if (hBitmap == 0)
        {
            return null;
        }

        if (!TryGetBitmapSize(hBitmap, out int width, out int height))
        {
            return null;
        }

        if (width <= 0 || height <= 0 || width > MaxIconDimension || height > MaxIconDimension)
        {
            return null;
        }

        nint hdc = NativeMethods.GetDC(0);
        if (hdc == 0)
        {
            return null;
        }

        try
        {
            var bmi = CreateTopDownBgra32BitmapInfo(width, height);
            byte[] pixels = new byte[width * height * 4];
            int scanlines = NativeMethods.GetDIBits(
                hdc,
                hBitmap,
                0,
                (uint)height,
                pixels,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS);

            if (scanlines == 0)
            {
                return null;
            }

            if (IsAlphaChannelEmpty(pixels))
            {
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    pixels[i] = 255;
                }
            }

            return PngEncoder.EncodeBgra32(pixels, width, height);
        }
        finally
        {
            _ = NativeMethods.ReleaseDC(0, hdc);
        }
    }

    internal static byte[]? TryConvertIconToPng(nint hIcon)
    {
        if (!NativeMethods.GetIconInfo(hIcon, out NativeMethods.ICONINFO iconInfo))
        {
            return null;
        }

        try
        {
            int width;
            int height;
            nint sourceBitmap;
            bool isMonochromeMaskOnly = false;

            if (iconInfo.HbmColor != 0)
            {
                sourceBitmap = iconInfo.HbmColor;
                if (!TryGetBitmapSize(sourceBitmap, out width, out height))
                {
                    return null;
                }
            }
            else if (iconInfo.HbmMask != 0)
            {
                sourceBitmap = iconInfo.HbmMask;
                if (!TryGetBitmapSize(sourceBitmap, out width, out height))
                {
                    return null;
                }

                // Monochrome icons stack AND mask above XOR mask vertically.
                height /= 2;
                isMonochromeMaskOnly = true;
            }
            else
            {
                return null;
            }

            if (width <= 0 || height <= 0 || width > MaxIconDimension || height > MaxIconDimension)
            {
                return null;
            }

            nint hdc = NativeMethods.GetDC(0);
            if (hdc == 0)
            {
                return null;
            }

            try
            {
                var bmi = CreateTopDownBgra32BitmapInfo(width, height);
                byte[] pixels = new byte[width * height * 4];
                int scanlines = NativeMethods.GetDIBits(
                    hdc,
                    sourceBitmap,
                    0,
                    (uint)height,
                    pixels,
                    ref bmi,
                    NativeMethods.DIB_RGB_COLORS);

                if (scanlines == 0)
                {
                    return null;
                }

                if (isMonochromeMaskOnly)
                {
                    ApplyMonochromeMask(hdc, iconInfo.HbmMask, width, height, pixels);
                }
                else if (IsAlphaChannelEmpty(pixels))
                {
                    ApplyLegacyMaskOrOpaque(hdc, iconInfo.HbmMask, width, height, pixels);
                }

                return PngEncoder.EncodeBgra32(pixels, width, height);
            }
            finally
            {
                _ = NativeMethods.ReleaseDC(0, hdc);
            }
        }
        finally
        {
            if (iconInfo.HbmColor != 0)
            {
                _ = NativeMethods.DeleteObject(iconInfo.HbmColor);
            }

            if (iconInfo.HbmMask != 0)
            {
                _ = NativeMethods.DeleteObject(iconInfo.HbmMask);
            }
        }
    }

    private static bool TryGetBitmapSize(nint hBitmap, out int width, out int height)
    {
        width = 0;
        height = 0;
        int structSize = Marshal.SizeOf<NativeMethods.BITMAP>();
        if (NativeMethods.GetObjectW(hBitmap, structSize, out NativeMethods.BITMAP bmp) == 0)
        {
            return false;
        }

        width = bmp.BmWidth;
        height = Math.Abs(bmp.BmHeight);
        return width > 0 && height > 0;
    }

    private static NativeMethods.BITMAPINFO CreateTopDownBgra32BitmapInfo(int width, int height) =>
        new()
        {
            BmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                BiSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                BiWidth = width,
                BiHeight = -height, // negative height = top-down scanlines
                BiPlanes = 1,
                BiBitCount = 32,
                BiCompression = NativeMethods.BI_RGB,
            },
        };

    private static bool IsAlphaChannelEmpty(ReadOnlySpan<byte> bgraPixels)
    {
        for (int i = 3; i < bgraPixels.Length; i += 4)
        {
            if (bgraPixels[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static void ApplyLegacyMaskOrOpaque(nint hdc, nint hbmMask, int width, int height, byte[] pixels)
    {
        if (hbmMask == 0)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            return;
        }

        var maskBmi = CreateTopDownBgra32BitmapInfo(width, height);
        byte[] maskPixels = new byte[pixels.Length];
        int maskLines = NativeMethods.GetDIBits(
            hdc,
            hbmMask,
            0,
            (uint)height,
            maskPixels,
            ref maskBmi,
            NativeMethods.DIB_RGB_COLORS);

        if (maskLines == 0)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            return;
        }

        for (int i = 0; i < pixels.Length; i += 4)
        {
            bool transparent = maskPixels[i] != 0 || maskPixels[i + 1] != 0 || maskPixels[i + 2] != 0;
            pixels[i + 3] = transparent ? (byte)0 : (byte)255;
        }
    }

    private static void ApplyMonochromeMask(nint hdc, nint hbmMask, int width, int height, byte[] pixels)
    {
        // Monochrome icons have AND mask in [0..height) and XOR mask in [height..2*height).
        var fullBmi = CreateTopDownBgra32BitmapInfo(width, height * 2);
        byte[] fullPixels = new byte[width * height * 2 * 4];
        int lines = NativeMethods.GetDIBits(
            hdc,
            hbmMask,
            0,
            (uint)(height * 2),
            fullPixels,
            ref fullBmi,
            NativeMethods.DIB_RGB_COLORS);

        if (lines == 0)
        {
            ApplyLegacyMaskOrOpaque(hdc, hbmMask, width, height, pixels);
            return;
        }

        int xorOffset = width * height * 4;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            bool andWhite = fullPixels[i] != 0 || fullPixels[i + 1] != 0 || fullPixels[i + 2] != 0;
            bool xorWhite = fullPixels[xorOffset + i] != 0
                || fullPixels[xorOffset + i + 1] != 0
                || fullPixels[xorOffset + i + 2] != 0;

            if (andWhite && !xorWhite)
            {
                pixels[i] = 0;
                pixels[i + 1] = 0;
                pixels[i + 2] = 0;
                pixels[i + 3] = 0;
            }
            else if (!andWhite && xorWhite)
            {
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
                pixels[i + 3] = 255;
            }
            else
            {
                pixels[i] = 0;
                pixels[i + 1] = 0;
                pixels[i + 2] = 0;
                pixels[i + 3] = 255;
            }
        }
    }
}
