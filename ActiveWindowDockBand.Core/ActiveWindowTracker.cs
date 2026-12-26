using System.Buffers;
using System.Runtime.InteropServices;

namespace ActiveWindowDockBand.Core;

public sealed class ActiveWindowTracker : IActiveWindowTracker
{
    private const string CoreWindowClassName = "Windows.UI.Core.CoreWindow";
    private const string ApplicationFrameHostProcessName = "ApplicationFrameHost";
    private const string ExplorerProcessName = "explorer";
    private const int MaxProcessPathChars = 32768;
    private const int ForegroundRecheckDelayMs = 150;
    private const int ForegroundRecheckSecondDelayMs = 400;
    private const int ForegroundRecheckThirdDelayMs = 800;
    private const int UwpResolveFirstRetryDelayMs = 150;
    private const int UwpResolveSecondRetryDelayMs = 400;
    private const int BareTitleFirstRetryDelayMs = 150;
    private const int BareTitleSecondRetryDelayMs = 400;

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "firefox",
        "chrome",
        "msedge",
        "brave",
        "opera",
        "opera_gx",
        "vivaldi",
        "zen",
        "arc",
        "floorp",
        "librewolf",
        "waterfox",
    };

    private static readonly HashSet<string> BareBrowserTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Firefox",
        "Mozilla Firefox",
        "Google Chrome",
        "Chrome",
        "Microsoft Edge",
        "Edge",
        "Brave",
        "Brave Browser",
        "Opera",
        "Opera GX",
        "Vivaldi",
        "Zen",
        "Zen Browser",
        "Arc",
        "Floorp",
        "LibreWolf",
        "Waterfox",
    };

    private readonly object _lifecycleLock = new();
    private readonly object _stateLock = new();
    private readonly object _retryLock = new();
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private readonly nint _winEventDelegatePtr;
    private readonly NativeMethods.EnumChildProc _enumChildDelegate;
    private readonly nint _enumChildDelegatePtr;

    private volatile Func<string, bool>? _shouldIgnoreProcess;
    private ActiveWindowInfo _currentWindow = ActiveWindowInfo.Empty;
    private CancellationTokenSource? _retryCts;
    private nint _pendingUwpRetryHwnd;
    private nint _pendingBareTitleRetryHwnd;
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
        bool wasRunning;

        lock (_lifecycleLock)
        {
            Volatile.Write(ref _stopRequested, true);
            wasRunning = _running;
            thread = _pumpThread;
            startedSignal = _pumpStarted;
            threadId = Volatile.Read(ref _pumpThreadId);
            _pumpThread = null;
            _pumpStarted = null;
            _running = false;
        }

        CancelPendingRetry();

        if (!wasRunning)
        {
            return;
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

        CancelPendingRetry();
        Stop();
        GC.KeepAlive(_winEventDelegate);
        GC.KeepAlive(_enumChildDelegate);
    }

    public static bool IsBareAppTitle(string? rawTitle, string? processName)
    {
        string normalizedTitle = WindowTitleFormatter.NormalizeWhitespace(rawTitle);
        if (string.IsNullOrEmpty(normalizedTitle))
        {
            return true;
        }

        if (BareBrowserTitles.Contains(normalizedTitle))
        {
            return true;
        }

        string normalizedProcess = WindowTitleFormatter.NormalizeWhitespace(processName);
        if (normalizedProcess.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            normalizedProcess = normalizedProcess[..^4];
        }

        if (string.IsNullOrEmpty(normalizedProcess))
        {
            return false;
        }

        if (string.Equals(normalizedTitle, normalizedProcess, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string resolvedAppName = AppTitleNormalizer.Default.ResolveAppName(
            new ActiveWindowInfo(0, string.Empty, normalizedProcess, string.Empty, string.Empty, false));
        return !string.IsNullOrEmpty(resolvedAppName) &&
               string.Equals(normalizedTitle, resolvedAppName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidActiveWindow(nint hwnd) =>
        hwnd != 0 &&
        NativeMethods.IsWindow(hwnd) &&
        NativeMethods.IsWindowVisible(hwnd) &&
        !NativeMethods.IsIconic(hwnd);

    private static nint ResolveRootWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return 0;
        }

        nint root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        return root != 0 ? root : hwnd;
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
        nint destroyHook = 0;
        nint showHook = 0;
        nint hideHook = 0;
        nint minimizeHook = 0;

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

            destroyHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_DESTROY,
                NativeMethods.EVENT_OBJECT_DESTROY,
                0,
                _winEventDelegatePtr,
                0,
                0,
                hookFlags);

            showHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_SHOW,
                NativeMethods.EVENT_OBJECT_SHOW,
                0,
                _winEventDelegatePtr,
                0,
                0,
                hookFlags);

            hideHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_HIDE,
                NativeMethods.EVENT_OBJECT_HIDE,
                0,
                _winEventDelegatePtr,
                0,
                0,
                hookFlags);

            minimizeHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
                NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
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

            if (destroyHook != 0)
            {
                _ = NativeMethods.UnhookWinEvent(destroyHook);
            }

            if (showHook != 0)
            {
                _ = NativeMethods.UnhookWinEvent(showHook);
            }

            if (hideHook != 0)
            {
                _ = NativeMethods.UnhookWinEvent(hideHook);
            }

            if (minimizeHook != 0)
            {
                _ = NativeMethods.UnhookWinEvent(minimizeHook);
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

            switch (eventType)
            {
                case NativeMethods.EVENT_OBJECT_NAMECHANGE:
                    {
                        if (hwnd == 0)
                        {
                            return;
                        }

                        nint rootHwnd = ResolveRootWindow(hwnd);
                        nint rootFg = ResolveRootWindow(NativeMethods.GetForegroundWindow());
                        if (rootHwnd == 0 || rootHwnd != rootFg)
                        {
                            return;
                        }

                        if (idObject != NativeMethods.OBJID_WINDOW &&
                            idObject != NativeMethods.OBJID_CLIENT &&
                            hwnd != rootFg)
                        {
                            return;
                        }

                        RefreshCurrentWindow(rootFg);
                        break;
                    }

                case NativeMethods.EVENT_SYSTEM_FOREGROUND:
                    {
                        nint targetHwnd = ResolveRootWindow(hwnd != 0 ? hwnd : NativeMethods.GetForegroundWindow());
                        if (IsValidActiveWindow(targetHwnd))
                        {
                            CancelPendingRetry();
                        }

                        RefreshCurrentWindow(targetHwnd);
                        break;
                    }

                case NativeMethods.EVENT_OBJECT_SHOW:
                    {
                        if (hwnd == 0 || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
                        {
                            return;
                        }

                        nint rootHwnd = ResolveRootWindow(hwnd);
                        nint rootFg = ResolveRootWindow(NativeMethods.GetForegroundWindow());
                        if (rootHwnd != 0 && rootHwnd == rootFg && IsValidActiveWindow(rootFg))
                        {
                            CancelPendingRetry();
                            RefreshCurrentWindow(rootFg);
                        }

                        break;
                    }

                case NativeMethods.EVENT_OBJECT_DESTROY:
                case NativeMethods.EVENT_OBJECT_HIDE:
                case NativeMethods.EVENT_SYSTEM_MINIMIZESTART:
                    HandleWindowDismissed(eventType, hwnd, idObject, idChild);
                    break;
            }
        }
        catch
        {
            // Never let a managed exception cross the native WinEvent callback boundary.
        }
    }

    private void HandleWindowDismissed(uint eventType, nint hwnd, int idObject, int idChild)
    {
        if (hwnd == 0 || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
        {
            return;
        }

        nint rootHwnd = ResolveRootWindow(hwnd);
        if (hwnd != rootHwnd || rootHwnd != CurrentWindow.WindowHandle)
        {
            return;
        }

        nint fg = ResolveRootWindow(NativeMethods.GetForegroundWindow());
        bool fgValid = IsValidActiveWindow(fg);

        if (eventType == NativeMethods.EVENT_OBJECT_HIDE)
        {
            if (fgValid)
            {
                CancelPendingRetry();
                RefreshCurrentWindow(fg);
                return;
            }
        }
        else if (fgValid && fg != rootHwnd)
        {
            CancelPendingRetry();
            RefreshCurrentWindow(fg);
            return;
        }

        ClearCurrentWindow();
        ScheduleForegroundRecheck();
    }

    private void ScheduleForegroundRecheck() =>
        StartRetryTask(async token =>
        {
            int[] delaysMs =
            [
                ForegroundRecheckDelayMs,
                ForegroundRecheckSecondDelayMs - ForegroundRecheckDelayMs,
                ForegroundRecheckThirdDelayMs - ForegroundRecheckSecondDelayMs,
            ];

            foreach (int delayMs in delaysMs)
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested ||
                    Volatile.Read(ref _disposed) != 0 ||
                    Volatile.Read(ref _stopRequested))
                {
                    return;
                }

                nint fg = ResolveRootWindow(NativeMethods.GetForegroundWindow());
                if (IsValidActiveWindow(fg))
                {
                    RefreshCurrentWindow(fg);
                    return;
                }
            }
        });

    private void ScheduleUwpResolveRetry(nint hwnd) =>
        StartRetryTask(async token =>
        {
            int[] delaysMs =
            [
                UwpResolveFirstRetryDelayMs,
                UwpResolveSecondRetryDelayMs - UwpResolveFirstRetryDelayMs,
            ];

            foreach (int delayMs in delaysMs)
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested ||
                    Volatile.Read(ref _disposed) != 0 ||
                    Volatile.Read(ref _stopRequested))
                {
                    return;
                }

                if (ResolveRootWindow(NativeMethods.GetForegroundWindow()) != hwnd ||
                    !IsValidActiveWindow(hwnd))
                {
                    return;
                }

                bool stillUnresolved = RefreshCurrentWindowCore(hwnd, allowUwpRetry: false);
                if (!stillUnresolved)
                {
                    return;
                }
            }
        }, uwpRetryHwnd: hwnd);

    private void ScheduleBareTitleRetry(nint hwnd) =>
        StartRetryTask(async token =>
        {
            int[] delaysMs =
            [
                BareTitleFirstRetryDelayMs,
                BareTitleSecondRetryDelayMs - BareTitleFirstRetryDelayMs,
            ];

            for (int i = 0; i < delaysMs.Length; i++)
            {
                await Task.Delay(delaysMs[i], token).ConfigureAwait(false);
                if (token.IsCancellationRequested ||
                    Volatile.Read(ref _disposed) != 0 ||
                    Volatile.Read(ref _stopRequested))
                {
                    return;
                }

                if (ResolveRootWindow(NativeMethods.GetForegroundWindow()) != hwnd ||
                    !IsValidActiveWindow(hwnd))
                {
                    return;
                }

                bool isFinalAttempt = i == delaysMs.Length - 1;
                _ = RefreshCurrentWindowCore(
                    hwnd,
                    allowUwpRetry: false,
                    allowBareTitleHold: !isFinalAttempt,
                    out bool heldBareTitle);
                if (!heldBareTitle)
                {
                    return;
                }
            }
        }, bareTitleRetryHwnd: hwnd);

    private void ScheduleRetry(TimeSpan delay, Action<CancellationToken> action) =>
        StartRetryTask(async token =>
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
            if (token.IsCancellationRequested ||
                Volatile.Read(ref _disposed) != 0 ||
                Volatile.Read(ref _stopRequested))
            {
                return;
            }

            action(token);
        });

    private void StartRetryTask(
        Func<CancellationToken, Task> runner,
        nint uwpRetryHwnd = 0,
        nint bareTitleRetryHwnd = 0)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopRequested))
        {
            return;
        }

        var newCts = new CancellationTokenSource();
        CancellationToken token;
        CancellationTokenSource? previousCts;

        lock (_retryLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopRequested))
            {
                newCts.Dispose();
                return;
            }

            if (uwpRetryHwnd != 0 && _pendingUwpRetryHwnd == uwpRetryHwnd && _retryCts is not null)
            {
                newCts.Dispose();
                return;
            }

            if (bareTitleRetryHwnd != 0 && _pendingBareTitleRetryHwnd == bareTitleRetryHwnd && _retryCts is not null)
            {
                newCts.Dispose();
                return;
            }

            previousCts = _retryCts;
            _retryCts = newCts;
            _pendingUwpRetryHwnd = uwpRetryHwnd;
            _pendingBareTitleRetryHwnd = bareTitleRetryHwnd;
            token = newCts.Token;
        }

        CancelAndDispose(previousCts);

        _ = Task.Run(async () =>
        {
            try
            {
                await runner(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                bool shouldDispose = false;
                lock (_retryLock)
                {
                    if (ReferenceEquals(_retryCts, newCts))
                    {
                        _retryCts = null;
                        _pendingUwpRetryHwnd = 0;
                        _pendingBareTitleRetryHwnd = 0;
                        shouldDispose = true;
                    }
                }

                if (shouldDispose)
                {
                    newCts.Dispose();
                }
            }
        }, CancellationToken.None);
    }

    private void CancelPendingRetry()
    {
        CancellationTokenSource? cts;
        lock (_retryLock)
        {
            cts = _retryCts;
            _retryCts = null;
            _pendingUwpRetryHwnd = 0;
            _pendingBareTitleRetryHwnd = 0;
        }

        CancelAndDispose(cts);
    }

    private void CancelPendingBareTitleRetry(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        CancellationTokenSource? cts = null;
        lock (_retryLock)
        {
            if (_pendingBareTitleRetryHwnd == hwnd)
            {
                cts = _retryCts;
                _retryCts = null;
                _pendingUwpRetryHwnd = 0;
                _pendingBareTitleRetryHwnd = 0;
            }
        }

        CancelAndDispose(cts);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void ClearCurrentWindow()
    {
        bool changed;
        lock (_stateLock)
        {
            if (Equals(_currentWindow, ActiveWindowInfo.Empty))
            {
                changed = false;
            }
            else
            {
                _currentWindow = ActiveWindowInfo.Empty;
                changed = true;
            }
        }

        if (changed)
        {
            ActiveWindowChanged?.Invoke(this, ActiveWindowInfo.Empty);
        }
    }

    private void RefreshCurrentWindow(nint hintHwnd = 0) =>
        _ = RefreshCurrentWindowCore(hintHwnd, allowUwpRetry: true);

    private bool RefreshCurrentWindowCore(
        nint hintHwnd,
        bool allowUwpRetry,
        bool allowBareTitleHold = true) =>
        RefreshCurrentWindowCore(hintHwnd, allowUwpRetry, allowBareTitleHold, out _);

    private bool RefreshCurrentWindowCore(
        nint hintHwnd,
        bool allowUwpRetry,
        bool allowBareTitleHold,
        out bool heldBareTitle)
    {
        heldBareTitle = false;
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopRequested))
        {
            return false;
        }

        nint hwnd = ResolveRootWindow(hintHwnd != 0 ? hintHwnd : NativeMethods.GetForegroundWindow());
        if (!IsValidActiveWindow(hwnd))
        {
            ClearCurrentWindow();
            if (allowUwpRetry)
            {
                ScheduleForegroundRecheck();
            }

            return false;
        }

        ActiveWindowInfo next = ReadWindowInfo(hwnd, out bool isUnresolvedUwpHost);

        if (!next.IsDesktopOrShell && _shouldIgnoreProcess?.Invoke(next.ProcessName) == true)
        {
            return false;
        }

        ActiveWindowInfo previous;
        lock (_stateLock)
        {
            previous = _currentWindow;
        }

        bool nextIsBareTitle = IsBareAppTitle(next.RawTitle, next.ProcessName);
        if (allowBareTitleHold &&
            !next.IsDesktopOrShell &&
            previous.WindowHandle == next.WindowHandle &&
            next.WindowHandle != 0 &&
            !IsBareAppTitle(previous.RawTitle, previous.ProcessName) &&
            nextIsBareTitle &&
            IsValidActiveWindow(next.WindowHandle))
        {
            heldBareTitle = true;
            ScheduleBareTitleRetry(next.WindowHandle);
            return isUnresolvedUwpHost;
        }

        if (allowBareTitleHold && !nextIsBareTitle)
        {
            CancelPendingBareTitleRetry(next.WindowHandle);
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

        if (isUnresolvedUwpHost && allowUwpRetry)
        {
            ScheduleUwpResolveRetry(hwnd);
        }

        return isUnresolvedUwpHost;
    }

    private ActiveWindowInfo ReadWindowInfo(nint hwnd, out bool isUnresolvedUwpHost)
    {
        isUnresolvedUwpHost = false;

        if (!IsValidActiveWindow(hwnd))
        {
            return ActiveWindowInfo.Empty;
        }

        string className = ReadClassName(hwnd);
        string rawTitle = ReadWindowTitle(hwnd);

        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        uint effectivePid = pid;
        string exePath = ReadProcessImagePath(pid);
        string processName = GetProcessNameFromPath(exePath);

        if (pid != 0 && string.Equals(processName, ApplicationFrameHostProcessName, StringComparison.OrdinalIgnoreCase))
        {
            uint resolvedPid = ResolveUwpChildProcessId(hwnd, pid);
            string resolvedExePath = resolvedPid != 0 ? ReadProcessImagePath(resolvedPid) : string.Empty;
            if (resolvedPid != 0 && !string.IsNullOrEmpty(resolvedExePath))
            {
                effectivePid = resolvedPid;
                exePath = resolvedExePath;
                processName = GetProcessNameFromPath(resolvedExePath);
            }
            else
            {
                processName = string.Empty;
                exePath = string.Empty;
                isUnresolvedUwpHost = true;
            }
        }

        string aumid = isUnresolvedUwpHost ? string.Empty : ReadApplicationUserModelId(effectivePid);

        bool isBrowser = !string.IsNullOrEmpty(processName) && BrowserProcessNames.Contains(processName);
        bool isDesktopOrShell =
            !isBrowser &&
            (WindowTitleFormatter.IsShellOrDesktopClass(className) ||
             (string.Equals(className, CoreWindowClassName, StringComparison.OrdinalIgnoreCase) &&
              (string.IsNullOrWhiteSpace(rawTitle) || WindowTitleFormatter.IsShellProcessName(processName))) ||
             WindowTitleFormatter.IsShellProcessName(processName) ||
             (string.Equals(processName, ExplorerProcessName, StringComparison.OrdinalIgnoreCase) &&
              string.IsNullOrWhiteSpace(rawTitle)));

        return new ActiveWindowInfo(hwnd, rawTitle, processName, exePath, className, isDesktopOrShell, aumid);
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

    private static string ReadApplicationUserModelId(uint processId)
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
            const int initialBufferLength = 130;
            Span<ushort> initialBuffer = stackalloc ushort[initialBufferLength];
            uint length = initialBufferLength;
            int result = NativeMethods.GetApplicationUserModelId(
                processHandle,
                ref length,
                ref MemoryMarshal.GetReference(initialBuffer));

            if (result == NativeMethods.ERROR_SUCCESS)
            {
                if (length <= 1)
                {
                    return string.Empty;
                }

                int charCount = (int)Math.Min(length - 1, initialBuffer.Length);
                return new string(MemoryMarshal.Cast<ushort, char>(initialBuffer[..charCount]));
            }

            if (result != NativeMethods.ERROR_INSUFFICIENT_BUFFER || length <= 1)
            {
                return string.Empty;
            }

            ushort[] rented = ArrayPool<ushort>.Shared.Rent((int)length);
            try
            {
                uint retryLength = (uint)rented.Length;
                int retryResult = NativeMethods.GetApplicationUserModelId(
                    processHandle,
                    ref retryLength,
                    ref MemoryMarshal.GetReference(rented.AsSpan()));

                if (retryResult == NativeMethods.ERROR_SUCCESS && retryLength > 1)
                {
                    int charCount = (int)Math.Min(retryLength - 1, rented.Length);
                    return new string(MemoryMarshal.Cast<ushort, char>(rented.AsSpan(0, charCount)));
                }

                return string.Empty;
            }
            finally
            {
                ArrayPool<ushort>.Shared.Return(rented);
            }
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
