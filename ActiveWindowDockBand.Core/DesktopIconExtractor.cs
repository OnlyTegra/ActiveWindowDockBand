using System.Runtime.InteropServices;

namespace ActiveWindowDockBand.Core;

public static class DesktopIconExtractor
{
    private const uint SIID_DESKTOPPC = 94;
    private const uint SHGSI_ICON = 0x00000100;
    private const uint SHGSI_LARGEICON = 0x00000000;

    private static readonly Lazy<byte[]?> CachedIcon = new(ExtractDesktopIconPngBytes);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint CbSize;
        public nint HIcon;
        public int ISysImageIndex;
        public int IIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzPath;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    public static byte[]? TryGetDesktopIconPngBytes() => CachedIcon.Value;

    private static byte[]? ExtractDesktopIconPngBytes()
    {
        byte[]? stockIcon = TryExtractStockIcon();
        if (stockIcon is { Length: > 0 })
        {
            return stockIcon;
        }

        byte[]? shell32Icon = TryExtractIconFromLibrary("shell32.dll", 34);
        if (shell32Icon is { Length: > 0 })
        {
            return shell32Icon;
        }

        byte[]? imageresIcon = TryExtractIconFromLibrary("imageres.dll", 109);
        return imageresIcon is { Length: > 0 } ? imageresIcon : null;
    }

    private static byte[]? TryExtractStockIcon()
    {
        nint hIcon = 0;
        try
        {
            var sii = new SHSTOCKICONINFO
            {
                CbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>(),
                SzPath = string.Empty,
            };

            int hr = SHGetStockIconInfo(SIID_DESKTOPPC, SHGSI_ICON | SHGSI_LARGEICON, ref sii);
            hIcon = sii.HIcon;
            if (hr >= 0 && hIcon != 0)
            {
                return WindowIconExtractor.TryConvertIconToPng(hIcon);
            }

            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != 0)
            {
                _ = NativeMethods.DestroyIcon(hIcon);
            }
        }
    }

    private static byte[]? TryExtractIconFromLibrary(string fileName, int iconIndex)
    {
        nint[] largeIcons = [0];
        nint[] smallIcons = [0];
        try
        {
            uint extractedCount = NativeMethods.ExtractIconExW(fileName, iconIndex, largeIcons, smallIcons, 1);
            if (extractedCount == 0)
            {
                return null;
            }

            nint chosen = largeIcons[0] != 0 ? largeIcons[0] : smallIcons[0];
            return chosen != 0 ? WindowIconExtractor.TryConvertIconToPng(chosen) : null;
        }
        catch
        {
            return null;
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
}
