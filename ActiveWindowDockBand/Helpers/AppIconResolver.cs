using System;
using System.Collections.Generic;
using System.Threading;
using ActiveWindowDockBand.Core;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.Storage.Streams;

namespace ActiveWindowDockBand.Helpers;

internal sealed partial class AppIconResolver : IDisposable
{
    public const string DefaultIconKey = "__default__";
    public const string DesktopIconKey = "__desktop__";
    private const int DefaultMaxCacheEntries = 64;

    private readonly IWindowIconProvider _iconProvider;
    private readonly IconInfo _fallbackIcon;
    private readonly int _maxCacheEntries;
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, CachedIconEntry> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _insertionOrder = new();
    private bool _disposed;

    public IconInfo FallbackIcon => _fallbackIcon;

    public AppIconResolver(IWindowIconProvider iconProvider, IconInfo fallbackIcon, int maxCacheEntries = DefaultMaxCacheEntries)
    {
        ArgumentNullException.ThrowIfNull(iconProvider);
        ArgumentNullException.ThrowIfNull(fallbackIcon);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCacheEntries);

        _iconProvider = iconProvider;
        _fallbackIcon = fallbackIcon;
        _maxCacheEntries = maxCacheEntries;
    }

    public (IconInfo Icon, string IconKey) Resolve(ActiveWindowInfo info, bool useAppIcon)
    {
        ArgumentNullException.ThrowIfNull(info);

        if (!useAppIcon)
        {
            return (_fallbackIcon, DefaultIconKey);
        }

        if (info.IsDesktopOrShell || info.WindowHandle == 0)
        {
            return ResolveDesktopIcon();
        }

        string? cacheKey = _iconProvider.GetCacheKey(info);
        if (cacheKey is null)
        {
            return (_fallbackIcon, DefaultIconKey);
        }

        lock (_cacheLock)
        {
            if (_disposed)
            {
                return (_fallbackIcon, DefaultIconKey);
            }

            if (_cache.TryGetValue(cacheKey, out CachedIconEntry? cached))
            {
                return (cached.Icon, cacheKey);
            }
        }

        byte[]? pngBytes = _iconProvider.TryGetPngBytes(info);
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return (_fallbackIcon, DefaultIconKey);
        }

        CachedIconEntry? created = TryCreateIconEntry(pngBytes);
        if (created is null)
        {
            return (_fallbackIcon, DefaultIconKey);
        }

        CachedIconEntry? evicted = null;
        bool disposeCreated = false;
        CachedIconEntry result;

        lock (_cacheLock)
        {
            if (_disposed)
            {
                disposeCreated = true;
                result = created;
            }
            else if (_cache.TryGetValue(cacheKey, out CachedIconEntry? existing))
            {
                disposeCreated = true;
                result = existing;
            }
            else
            {
                while (_cache.Count >= _maxCacheEntries && _insertionOrder.TryDequeue(out string? oldest))
                {
                    if (_cache.Remove(oldest, out CachedIconEntry? removed))
                    {
                        removed.Stream.Dispose();
                    }
                }

                _cache[cacheKey] = created;
                _insertionOrder.Enqueue(cacheKey);
                result = created;
            }
        }

        if (disposeCreated)
        {
            created.Stream.Dispose();
            return ReferenceEquals(result, created) ? (_fallbackIcon, DefaultIconKey) : (result.Icon, cacheKey);
        }

        _ = evicted;
        return (result.Icon, cacheKey);
    }

    private (IconInfo Icon, string IconKey) ResolveDesktopIcon()
    {
        lock (_cacheLock)
        {
            if (_disposed)
            {
                return (_fallbackIcon, DefaultIconKey);
            }

            if (_cache.TryGetValue(DesktopIconKey, out CachedIconEntry? cached))
            {
                return (cached.Icon, DesktopIconKey);
            }
        }

        byte[]? pngBytes = _iconProvider.TryGetDesktopIconPngBytes();
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return (_fallbackIcon, DefaultIconKey);
        }

        CachedIconEntry? created = TryCreateIconEntry(pngBytes);
        if (created is null)
        {
            return (_fallbackIcon, DefaultIconKey);
        }

        bool disposeCreated = false;
        CachedIconEntry result;

        lock (_cacheLock)
        {
            if (_disposed)
            {
                disposeCreated = true;
                result = created;
            }
            else if (_cache.TryGetValue(DesktopIconKey, out CachedIconEntry? existing))
            {
                disposeCreated = true;
                result = existing;
            }
            else
            {
                // Pin the desktop icon in _cache without adding it to _insertionOrder so normal app evictions never drop it.
                _cache[DesktopIconKey] = created;
                result = created;
            }
        }

        if (disposeCreated)
        {
            created.Stream.Dispose();
            return ReferenceEquals(result, created) ? (_fallbackIcon, DefaultIconKey) : (result.Icon, DesktopIconKey);
        }

        return (result.Icon, DesktopIconKey);
    }

    public void Dispose()
    {
        lock (_cacheLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (CachedIconEntry entry in _cache.Values)
            {
                entry.Stream.Dispose();
            }

            _cache.Clear();
            _insertionOrder.Clear();
        }
    }

    private static CachedIconEntry? TryCreateIconEntry(byte[] pngBytes)
    {
        InMemoryRandomAccessStream? stream = null;
        try
        {
            stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(pngBytes);
                _ = writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                _ = writer.DetachStream();
            }

            stream.Seek(0);
            RandomAccessStreamReference streamRef = RandomAccessStreamReference.CreateFromStream(stream);
            IconInfo icon = new(new IconData(streamRef));
            CachedIconEntry entry = new(icon, stream);
            stream = null;
            return entry;
        }
        catch
        {
            stream?.Dispose();
            return null;
        }
    }

    private sealed record CachedIconEntry(IconInfo Icon, InMemoryRandomAccessStream Stream);
}
