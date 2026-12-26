namespace ActiveWindowDockBand.Core;

public sealed record ActiveWindowInfo(
    nint WindowHandle,
    string RawTitle,
    string ProcessName,
    string ExecutablePath,
    string ClassName,
    bool IsDesktopOrShell,
    string ApplicationUserModelId = "")
{
    public static ActiveWindowInfo Empty { get; } = new(
        0,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        true);
}
