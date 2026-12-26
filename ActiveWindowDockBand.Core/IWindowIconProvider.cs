namespace ActiveWindowDockBand.Core;

public interface IWindowIconProvider
{
    string? GetCacheKey(ActiveWindowInfo info);

    byte[]? TryGetPngBytes(ActiveWindowInfo info);

    byte[]? TryGetDesktopIconPngBytes();
}
