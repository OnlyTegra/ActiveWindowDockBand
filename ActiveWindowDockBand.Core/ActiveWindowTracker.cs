using System.Buffers;
using System.Runtime.InteropServices;

namespace ActiveWindowDockBand.Core;

public sealed class ActiveWindowTracker : IActiveWindowTracker
{
    private const string CoreWindowClassName = "Windows.UI.Core.CoreWindow";
    private const string ApplicationFrameHostProcessName = "ApplicationFrameHost";
    private const string ExplorerProcessName = "explorer";
    private const int MaxProcessPathChars = 32768;

    private readonly object _lifecycleLock = new();
    private readonly object _stateLock = new();
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private readonly nint _winEventDelegatePtr;
    private readonly NativeMethods.EnumChildProc _enumChildDelegate;
    private readonly nint _enumChildDelegatePtr;

    private volatile Func<string, bool>? _shouldIgnoreProcess;
    private ActiveWindowInfo _currentWindow = ActiveWindowInfo.Empty;
    private Thread? _pumpThread;
    private uint _pumpThreadId;
    private ManualResetEventSlim? _pumpStarted;
    private bool _running;
    private bool _stopRequested;
    private int _disposed;

    public ActiveWindowTracker(Func<string, bool>? shouldIgnoreProcess = null)
    {
        _shouldIgnoreProcess = shouldIgnoreProcess;
        _winEventDelegate = OnWinEvent;
        _winEventDelegatePtr = Marshal.GetFunctionPointerForDelegate(_winEventDelegate);
        _enumChildDelegate = OnEnumChildWindow;
        _enumChildDelegatePtr = Marshal.GetFunctionPointerForDelegate(_enumChildDelegate);
    }

    public Func<string, bool>? ShouldIgnoreProcess
    {
        get => _shouldIgnoreProcess;
        set => _shouldIgnoreProcess = value;
    }

    public ActiveWindowInfo CurrentWindow
    {
        get
        {
            lock (_stateLock)
            {
                return _currentWindow;
            }
        }
    }

    public event EventHandler<ActiveWindowInfo>? ActiveWindowChanged;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        ManualResetEventSlim startedSignal;
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_running)
            {
                return;
            }

            _stopRequested = false;
            startedSignal = new ManualResetEventSlim(false);
            _pumpStarted = startedSignal;

            var thread = new Thread(() => MessagePumpThreadProc(startedSignal))
            {
                Name = "ActiveWindowTracker.MessagePump",
                IsBackground = true,
            };

            _pumpThread = thread;
            _running = true;
            thread.Start();
        }

        _ = startedSignal.Wait(TimeSpan.FromSeconds(2));
    }

    public void Stop()
    {
        Thread? thread;
        ManualResetEventSlim? startedSignal;
        uint threadId;

        lock (_lifecycleLock)
        {
            Volatile.Write(ref _stopRequested, true);
            if (!_running)
            {
                return;
            }

            thread = _pumpThread;
            startedSignal = _pumpStarted;
            threadId = Volatile.Read(ref _pumpThreadId);
            _pumpThread = null;
            _pumpStarted = null;
            _running = false;
        }

        if (threadId != 0)
        {
            PostQuitMessage(threadId);
        }

        bool joined = true;
        if (thread is not null && thread.ManagedThreadId != Environment.CurrentManagedThreadId)
        {
            joined = thread.Join(TimeSpan.FromSeconds(2));
        }

        if (joined)
        {
            startedSignal?.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
        GC.KeepAlive(_winEventDelegate);
        GC.KeepAlive(_enumChildDelegate);
    }

    private static void PostQuitMessage(uint threadId)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (NativeMethods.PostThreadMessageW(threadId, NativeMethods.WM_QUIT, 0, 0))
            {
                return;
            }

            Thread.Sleep(5);
        }
    }

    private void MessagePumpThreadProc(ManualResetEventSlim startedSignal)
    {
        nint foregroundHook = 0;
        nint nameChangeHook = 0;

        try
        {
            Volatile.Write(ref _pumpThreadId, NativeMethods.GetCurrentThreadId());

            // Force creation of the thread message queue before signaling Start()
            // so an immediate Stop() can reliably post WM_QUIT.
            _ = NativeMethods.PeekMessageW(out _, 0, 0, 0, NativeMethods.PM_NOREMOVE);

            const uint hookFlags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;

            foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                0,
                _winEventDelegatePtr,
                0,
                0,
                hookFlags);

            nameChangeHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_NAMECHANGE,
                NativeMethods.EVENT_OBJECT_NAMECHANGE,
                0,
                _winEventDelegatePtr,
                0,
                0,
                hookFlags);

            if (!Volatile.Read(ref _stopRequested))
            {
                RefreshCurrentWindow();
            }

            startedSignal.Set();

            while (!Volatile.Read(ref _stopRequested))
            {
                int result = NativeMethods.GetMessageW(out var msg, 0, 0, 0);
                if (result <= 0)
                {
                    break;
                }

                _ = NativeMethods.TranslateMessage(in msg);
                _ = NativeMethods.DispatchMessageW(in msg);
            }
        }
        finally
        {
            if (foregroundHook != 0)
            {
                _ = NativeMethods.UnhookWinEvent(foregroundHook);
            }

            if (nameChangeHook != 0)
            {
                _ = NativeMethods.UnhookWinEvent(nameChangeHook);
            }

            Volatile.Write(ref _pumpThreadId, 0);
            startedSignal.Set();
        }
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopRequested))
            {
                return;
            }

            if (eventType == NativeMethods.EVENT_OBJECT_NAMECHANGE)
            {
                if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF || hwnd == 0)
                {
                    return;
                }

                if (hwnd != NativeMethods.GetForegroundWindow())
                {
                    return;
                }

                RefreshCurrentWindow(hwnd);
            }
            else if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
            {
                nint targetHwnd = hwnd != 0 ? hwnd : NativeMethods.GetForegroundWindow();
                RefreshCurrentWindow(targetHwnd);
            }
        }
        catch
        {
            // Never let a managed exception cross the native WinEvent callback boundary.
        }
    }

    private void RefreshCurrentWindow(nint hintHwnd = 0)
    {
        nint hwnd = hintHwnd != 0 ? hintHwnd : NativeMethods.GetForegroundWindow();
        ActiveWindowInfo next = ReadWindowInfo(hwnd);

        if (!next.IsDesktopOrShell && _shouldIgnoreProcess?.Invoke(next.ProcessName) == true)
        {
            return;
        }

        bool changed;
        lock (_stateLock)
        {
            if (Equals(_currentWindow, next))
            {
                changed = false;
            }
            else
            {
                _currentWindow = next;
                changed = true;
            }
        }

        if (changed)
        {
            ActiveWindowChanged?.Invoke(this, next);
        }
    }

    private ActiveWindowInfo ReadWindowInfo(nint hwnd)
    {
        if (hwnd == 0)
        {
            return ActiveWindowInfo.Empty;
        }

        string className = ReadClassName(hwnd);
        string rawTitle = ReadWindowTitle(hwnd);

        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        string exePath = ReadProcessImagePath(pid);
        string processName = GetProcessNameFromPath(exePath);

        if (pid != 0 && string.Equals(processName, ApplicationFrameHostProcessName, StringComparison.OrdinalIgnoreCase))
        {
            uint resolvedPid = ResolveUwpChildProcessId(hwnd, pid);
            if (resolvedPid != 0)
            {
                string resolvedExePath = ReadProcessImagePath(resolvedPid);
                if (!string.IsNullOrEmpty(resolvedExePath))
                {
                    exePath = resolvedExePath;
                    processName = GetProcessNameFromPath(resolvedExePath);
                }
            }
        }

        bool isDesktopOrShell =
            WindowTitleFormatter.IsShellOrDesktopClass(className) ||
            (string.Equals(className, CoreWindowClassName, StringComparison.OrdinalIgnoreCase) &&
             (string.IsNullOrWhiteSpace(rawTitle) || WindowTitleFormatter.IsShellProcessName(processName))) ||
            WindowTitleFormatter.IsShellProcessName(processName) ||
            (string.Equals(processName, ExplorerProcessName, StringComparison.OrdinalIgnoreCase) &&
             string.IsNullOrWhiteSpace(rawTitle));

        return new ActiveWindowInfo(hwnd, rawTitle, processName, exePath, className, isDesktopOrShell);
    }

    private uint ResolveUwpChildProcessId(nint hostHwnd, uint hostProcessId)
    {
        var state = new ChildWindowSearchState(hostProcessId);
        var stateHandle = GCHandle.Alloc(state);
        try
        {
            _ = NativeMethods.EnumChildWindows(hostHwnd, _enumChildDelegatePtr, GCHandle.ToIntPtr(stateHandle));
        }
        finally
        {
            stateHandle.Free();
        }

        return state.CoreWindowProcessId != 0
            ? state.CoreWindowProcessId
            : state.FallbackProcessId;
    }

    private static bool OnEnumChildWindow(nint hwnd, nint lParam)
    {
        try
        {
            if (lParam == 0)
            {
                return false;
            }

            var handle = GCHandle.FromIntPtr(lParam);
            if (handle.Target is not ChildWindowSearchState state)
            {
                return false;
            }

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint childPid);
            if (childPid == 0 || childPid == state.HostProcessId)
            {
                return true;
            }

            string childClass = ReadClassName(hwnd);
            if (string.Equals(childClass, CoreWindowClassName, StringComparison.OrdinalIgnoreCase))
            {
                state.CoreWindowProcessId = childPid;
                return false;
            }

            if (state.FallbackProcessId == 0)
            {
                state.FallbackProcessId = childPid;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadClassName(nint hwnd)
    {
        Span<ushort> buffer = stackalloc ushort[256];
        int length = NativeMethods.GetClassNameW(hwnd, ref MemoryMarshal.GetReference(buffer), buffer.Length);
        return length > 0
            ? new string(MemoryMarshal.Cast<ushort, char>(buffer[..Math.Min(length, buffer.Length - 1)]))
            : string.Empty;
    }

    private static string ReadWindowTitle(nint hwnd)
    {
        int textLength = NativeMethods.GetWindowTextLengthW(hwnd);
        if (textLength <= 0)
        {
            return string.Empty;
        }

        int required = textLength + 1;
        if (required <= 256)
        {
            Span<ushort> stackBuffer = stackalloc ushort[required];
            int copied = NativeMethods.GetWindowTextW(hwnd, ref MemoryMarshal.GetReference(stackBuffer), required);
            return copied > 0
                ? new string(MemoryMarshal.Cast<ushort, char>(stackBuffer[..Math.Min(copied, required - 1)]))
                : string.Empty;
        }

        ushort[] rented = ArrayPool<ushort>.Shared.Rent(required);
        try
        {
            Span<ushort> buffer = rented.AsSpan(0, required);
            int copied = NativeMethods.GetWindowTextW(hwnd, ref MemoryMarshal.GetReference(buffer), required);
            return copied > 0
                ? new string(MemoryMarshal.Cast<ushort, char>(buffer[..Math.Min(copied, required - 1)]))
                : string.Empty;
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(rented);
        }
    }

    private static string ReadProcessImagePath(uint processId)
    {
        if (processId == 0)
        {
            return string.Empty;
        }

        nint processHandle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            processId);
        if (processHandle == 0)
        {
            return string.Empty;
        }

        try
        {
            int capacity = 512;
            while (capacity <= MaxProcessPathChars)
            {
                ushort[] rented = ArrayPool<ushort>.Shared.Rent(capacity);
                try
                {
                    uint size = (uint)rented.Length;
                    if (NativeMethods.QueryFullProcessImageNameW(
                        processHandle,
                        0,
                        ref MemoryMarshal.GetReference(rented.AsSpan()),
                        ref size))
                    {
                        return size > 0
                            ? new string(MemoryMarshal.Cast<ushort, char>(rented.AsSpan(0, (int)size)))
                            : string.Empty;
                    }

                    if (Marshal.GetLastPInvokeError() != NativeMethods.ERROR_INSUFFICIENT_BUFFER)
                    {
                        return string.Empty;
                    }
                }
                finally
                {
                    ArrayPool<ushort>.Shared.Return(rented);
                }

                capacity *= 2;
            }

            return string.Empty;
        }
        finally
        {
            _ = NativeMethods.CloseHandle(processHandle);
        }
    }

    private static string GetProcessNameFromPath(string executablePath) =>
        string.IsNullOrEmpty(executablePath)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(executablePath);

    private sealed class ChildWindowSearchState(uint hostProcessId)
    {
        public uint HostProcessId { get; } = hostProcessId;
        public uint CoreWindowProcessId { get; set; }
        public uint FallbackProcessId { get; set; }
    }
}
