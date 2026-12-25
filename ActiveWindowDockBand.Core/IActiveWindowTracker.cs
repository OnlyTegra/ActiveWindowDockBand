namespace ActiveWindowDockBand.Core;

public interface IActiveWindowTracker : IDisposable
{
    ActiveWindowInfo CurrentWindow { get; }

    event EventHandler<ActiveWindowInfo>? ActiveWindowChanged;

    void Start();

    void Stop();
}
