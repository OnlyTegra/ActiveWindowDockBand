using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.CommandPalette.Extensions;

namespace ActiveWindowDockBand;

[ComVisible(true)]
[Guid(ActiveWindowIds.Clsid)]
[ComDefaultInterface(typeof(IExtension))]
public sealed partial class ActiveWindowDockBandExtension : IExtension, IDisposable
{
    private readonly ManualResetEvent _extensionDisposedEvent;
    private readonly ActiveWindowCommandsProvider _provider = new();
    private int _disposed;

    public ActiveWindowDockBandExtension(ManualResetEvent extensionDisposedEvent)
    {
        ArgumentNullException.ThrowIfNull(extensionDisposedEvent);
        _extensionDisposedEvent = extensionDisposedEvent;
    }

    public object? GetProvider(ProviderType providerType) =>
        providerType switch
        {
            ProviderType.Commands => _provider,
            _ => null,
        };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _provider.Dispose();
        _extensionDisposedEvent.Set();
    }
}
