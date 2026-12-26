using System.Runtime.InteropServices;

namespace ActiveWindowDockBand.Core;

public static class UwpAppIconExtractor
{
    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);

    private const uint SIIGBF_RESIZETOFIT = 0x00;
    private const uint SIIGBF_BIGGERSIZEOK = 0x01;
    private const uint SIIGBF_ICONONLY = 0x04;

    private const uint SHGFI_PIDL = 0x000000008;
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;

    private static readonly Guid IidShellItemImageFactory = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE(int cx, int cy)
    {
        public int Cx = cx;
        public int Cy = cy;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint HIcon;
        public int IIcon;
        public uint DwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string SzTypeName;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, uint flags, out nint phbm);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoTaskMemFree(nint pv);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        nint pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHParseDisplayName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszName,
        nint pbc,
        out nint ppidl,
        uint sfgaoIn,
        out uint psfgaoOut);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SHGetFileInfoW(
        nint pidl,
        uint dwFileAttributes,
        ref SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    public static byte[]? TryExtractAumidIconPng(string? aumid, int size = 48)
    {
        if (string.IsNullOrWhiteSpace(aumid) || size <= 0)
        {
            return null;
        }

        try
        {
            string parsingName = $"shell:AppsFolder\\{aumid.Trim()}";

            int coHr = CoInitializeEx(0, COINIT_APARTMENTTHREADED);
            bool shouldUninit = coHr is 0 or 1;
            if (coHr < 0 && coHr != RPC_E_CHANGED_MODE)
            {
                return null;
            }

            try
            {
                byte[]? fromFactory = TryExtractViaShellItemImageFactory(parsingName, size);
                if (fromFactory is { Length: > 0 })
                {
                    return fromFactory;
                }

                return TryExtractViaShellGetFileInfo(parsingName);
            }
            finally
            {
                if (shouldUninit)
                {
                    CoUninitialize();
                }
            }
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? TryExtractViaShellItemImageFactory(string parsingName, int size)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            Guid riid = IidShellItemImageFactory;
            int hr = SHCreateItemFromParsingName(parsingName, 0, ref riid, out factory);
            if (hr < 0 || factory is null)
            {
                return null;
            }

            byte[]? iconOnly = TryGetFactoryBitmapPng(factory, size, SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY);
            if (iconOnly is { Length: > 0 })
            {
                return iconOnly;
            }

            return TryGetFactoryBitmapPng(factory, size, SIIGBF_BIGGERSIZEOK | SIIGBF_RESIZETOFIT);
        }
        finally
        {
            if (factory is not null)
            {
                _ = Marshal.ReleaseComObject(factory);
            }
        }
    }

    private static byte[]? TryGetFactoryBitmapPng(IShellItemImageFactory factory, int size, uint flags)
    {
        nint hBitmap = 0;
        try
        {
            int hr = factory.GetImage(new SIZE(size, size), flags, out hBitmap);
            if (hr < 0 || hBitmap == 0)
            {
                return null;
            }

            return WindowIconExtractor.TryConvertBitmapToPng(hBitmap);
        }
        finally
        {
            if (hBitmap != 0)
            {
                _ = NativeMethods.DeleteObject(hBitmap);
            }
        }
    }

    private static byte[]? TryExtractViaShellGetFileInfo(string parsingName)
    {
        nint pidl = 0;
        try
        {
            int hr = SHParseDisplayName(parsingName, 0, out pidl, 0, out _);
            if (hr < 0 || pidl == 0)
            {
                return null;
            }

            var shfi = new SHFILEINFO
            {
                SzDisplayName = string.Empty,
                SzTypeName = string.Empty,
            };

            nint result = SHGetFileInfoW(
                pidl,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<SHFILEINFO>(),
                SHGFI_PIDL | SHGFI_ICON | SHGFI_LARGEICON);

            try
            {
                if (result == 0 || shfi.HIcon == 0)
                {
                    return null;
                }

                return WindowIconExtractor.TryConvertIconToPng(shfi.HIcon);
            }
            finally
            {
                if (shfi.HIcon != 0)
                {
                    _ = NativeMethods.DestroyIcon(shfi.HIcon);
                }
            }
        }
        finally
        {
            if (pidl != 0)
            {
                CoTaskMemFree(pidl);
            }
        }
    }
}
