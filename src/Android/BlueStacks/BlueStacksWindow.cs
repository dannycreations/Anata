using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Anata.Core;

namespace Anata.Android;

internal static class BlueStacksWindow
{
    private const string ControlClass = "BlueStacksApp";

    private const int SwShowNoActivate = 4;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint SwpNoSendChanging = 0x0400;

    private const uint SwpResizeFlags =
        SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder | SwpNoSendChanging;
    private const uint SwpBackgroundFlags =
        SwpNoSize | SwpNoMove | SwpNoActivate | SwpNoOwnerZOrder;

    private const uint LsfwLock = 1;
    private const uint LsfwUnlock = 2;

    private static readonly IntPtr HwndBottom = new(1);

    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    private static readonly Lock ProcessCacheLock = new();

    private static readonly Dictionary<string, (int ProcessId, long LastQueryTick)> ProcessCache =
        new(StringComparer.OrdinalIgnoreCase);

    internal static void InvalidateProcessCache(string instance)
    {
        lock (ProcessCacheLock)
        {
            ProcessCache.Remove(instance.Trim());
        }
    }

    private delegate bool EnumProc(IntPtr handle, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    private readonly struct DpiScope : IDisposable
    {
        private readonly IntPtr _previous;

        private DpiScope(IntPtr previous) => _previous = previous;

        public static DpiScope EnterPerMonitorV2() =>
            new(SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2));

        public void Dispose()
        {
            if (_previous != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(_previous);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, char[] name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, char[] text, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr handle, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockSetForegroundWindow(uint lockCode);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr handle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags
    );

    internal static bool LockForeground() => LockSetForegroundWindow(LsfwLock);

    internal static void UnlockForeground() => LockSetForegroundWindow(LsfwUnlock);

    internal static void SendInstanceWindowsToBackground(string instance, int launchedProcessId)
    {
        var normalized = instance.Trim();
        var expectedTitle = normalized.Length > 0 ? $"BlueStacks5-{normalized}" : null;
        var cachedProcessId = 0;
        if (normalized.Length > 0)
        {
            lock (ProcessCacheLock)
            {
                if (ProcessCache.TryGetValue(normalized, out var cached))
                {
                    cachedProcessId = cached.ProcessId;
                }
            }
        }

        if (
            cachedProcessId > 0
            && cachedProcessId != launchedProcessId
            && !IsPlayerProcessAlive(cachedProcessId)
        )
        {
            cachedProcessId = 0;
        }

        var text = expectedTitle is not null ? new char[256] : [];
        List<IntPtr>? windowsToLower = null;
        EnumWindows(
            (window, _) =>
            {
                if (!IsWindowVisible(window) || IsIconic(window))
                {
                    return true;
                }

                var matches = false;
                if (launchedProcessId > 0 || cachedProcessId > 0)
                {
                    var threadId = GetWindowThreadProcessId(window, out var owner);
                    matches =
                        threadId != 0
                        && (
                            (launchedProcessId > 0 && owner == (uint)launchedProcessId)
                            || (cachedProcessId > 0 && owner == (uint)cachedProcessId)
                        );
                }

                if (!matches && expectedTitle is not null)
                {
                    var textLength = GetWindowText(window, text, text.Length);
                    matches = TitleMatchesExpected(text.AsSpan(0, textLength), expectedTitle);
                }

                if (matches)
                {
                    windowsToLower ??= [];
                    windowsToLower.Add(window);
                }

                return true;
            },
            IntPtr.Zero
        );

        if (windowsToLower is null)
        {
            return;
        }

        foreach (var window in windowsToLower)
        {
            SetWindowPos(window, HwndBottom, 0, 0, 0, 0, SwpBackgroundFlags);
        }
    }

    internal static bool TryGetClient(
        string instance,
        out int width,
        out int height,
        out IntPtr hostWindow
    )
    {
        width = 0;
        height = 0;
        hostWindow = IntPtr.Zero;

        if (string.IsNullOrWhiteSpace(instance))
        {
            return false;
        }

        instance = instance.Trim();
        using var dpiScope = DpiScope.EnterPerMonitorV2();

        var cachedProcessId = 0;
        long lastQueryTick = 0;
        bool hasCachedEntry;
        lock (ProcessCacheLock)
        {
            hasCachedEntry = ProcessCache.TryGetValue(instance, out var cached);
            if (hasCachedEntry)
            {
                cachedProcessId = cached.ProcessId;
                lastQueryTick = cached.LastQueryTick;
            }
        }

        var alive = cachedProcessId > 0 && IsPlayerProcessAlive(cachedProcessId);
        if (
            alive
            && TryFindHostWindow(
                processIds: null,
                singleProcessId: cachedProcessId,
                expectedTitle: null,
                out width,
                out height,
                out hostWindow,
                out _
            )
        )
        {
            return true;
        }

        if (hasCachedEntry && (alive || cachedProcessId == 0) && IsCacheFresh(lastQueryTick))
        {
            return TryFindHostWindowByTitle(instance, out width, out height, out hostWindow);
        }

        // Check every matching HD-Player.exe PID so a windowless launcher/helper process
        // cannot shadow the real windowed process for the same instance.
        var candidateIds = MatchingProcessIds("Name = 'HD-Player.exe'", instance);
        var now = Environment.TickCount64;
        if (
            candidateIds.Length > 0
            && TryFindHostWindow(
                candidateIds,
                singleProcessId: 0,
                expectedTitle: null,
                out width,
                out height,
                out hostWindow,
                out var matchedProcessId
            )
        )
        {
            lock (ProcessCacheLock)
            {
                ProcessCache[instance] = (matchedProcessId, now);
            }
            return true;
        }

        lock (ProcessCacheLock)
        {
            ProcessCache[instance] = (candidateIds.Length > 0 ? candidateIds[0] : 0, now);
        }

        return TryFindHostWindowByTitle(instance, out width, out height, out hostWindow);
    }

    private static bool IsCacheFresh(long lastQueryTick) =>
        Environment.TickCount64 - lastQueryTick < AppConstants.Delay3Ms;

    private static bool TryFindHostWindowByTitle(
        string instance,
        out int width,
        out int height,
        out IntPtr hostWindow
    ) =>
        TryFindHostWindow(
            processIds: null,
            singleProcessId: 0,
            $"BlueStacks5-{instance}",
            out width,
            out height,
            out hostWindow,
            out _
        );

    private static bool TryFindHostWindow(
        int[]? processIds,
        int singleProcessId,
        string? expectedTitle,
        out int width,
        out int height,
        out IntPtr hostWindow,
        out int matchedProcessId
    )
    {
        width = 0;
        height = 0;
        hostWindow = IntPtr.Zero;
        matchedProcessId = 0;

        var useProcessFilter = processIds is not null || singleProcessId > 0;
        var text = useProcessFilter ? [] : new char[256];
        char[]? className = null;
        var foundWidth = 0;
        var foundHeight = 0;
        var foundHost = IntPtr.Zero;
        var foundProcessId = 0;

        EnumWindows(
            (window, _) =>
            {
                uint owner = 0;
                if (useProcessFilter)
                {
                    var threadId = GetWindowThreadProcessId(window, out owner);
                    var ownerMatches = processIds is not null
                        ? ContainsProcessId(processIds, owner)
                        : owner == (uint)singleProcessId;
                    if (threadId == 0 || !ownerMatches)
                    {
                        return true;
                    }
                }
                else
                {
                    var textLength = GetWindowText(window, text, text.Length);
                    if (!TitleMatchesExpected(text.AsSpan(0, textLength), expectedTitle!))
                    {
                        return true;
                    }
                }

                className ??= new char[256];
                var matched = false;
                EnumChildWindows(
                    window,
                    (child, _) =>
                    {
                        var nameLength = GetClassName(child, className, className.Length);
                        if (
                            !className
                                .AsSpan(0, nameLength)
                                .Equals(ControlClass, StringComparison.Ordinal)
                        )
                        {
                            return true;
                        }

                        if (!GetClientRect(child, out var rect))
                        {
                            return true;
                        }

                        matched = true;
                        foundWidth =
                            rect.Width == AppConstants.ScreenWidth - 1
                                ? AppConstants.ScreenWidth
                                : rect.Width;
                        foundHeight = rect.Height;
                        return false;
                    },
                    IntPtr.Zero
                );

                if (!matched)
                {
                    return true;
                }

                foundHost = window;
                foundProcessId = (int)owner;
                return false;
            },
            IntPtr.Zero
        );

        if (foundHost == IntPtr.Zero)
        {
            return false;
        }

        width = foundWidth;
        height = foundHeight;
        hostWindow = foundHost;
        matchedProcessId = foundProcessId;
        return true;
    }

    private static bool ContainsProcessId(int[] processIds, uint owner)
    {
        for (var i = 0; i < processIds.Length; i++)
        {
            if ((uint)processIds[i] == owner)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TitleMatchesExpected(
        ReadOnlySpan<char> windowTitle,
        string expectedTitle
    ) =>
        windowTitle.StartsWith(expectedTitle, StringComparison.OrdinalIgnoreCase)
        && (
            windowTitle.Length == expectedTitle.Length
            || char.IsWhiteSpace(windowTitle[expectedTitle.Length])
        );

    internal static bool TryGetSize(IntPtr hostWindow, bool client, out int width, out int height)
    {
        if (hostWindow == IntPtr.Zero)
        {
            width = 0;
            height = 0;
            return false;
        }

        using var dpiScope = DpiScope.EnterPerMonitorV2();
        return TryGetSizeCore(hostWindow, client, out width, out height);
    }

    private static bool TryGetSizeCore(
        IntPtr hostWindow,
        bool client,
        out int width,
        out int height
    )
    {
        var read = client
            ? GetClientRect(hostWindow, out var rect)
            : GetWindowRect(hostWindow, out rect);
        if (!read)
        {
            width = 0;
            height = 0;
            return false;
        }

        width = rect.Width;
        height = rect.Height;
        return true;
    }

    internal static void RestoreWindow(IntPtr hostWindow)
    {
        if (hostWindow == IntPtr.Zero || !IsIconic(hostWindow))
        {
            return;
        }

        ShowWindow(hostWindow, SwShowNoActivate);
        if (IsWindowVisible(hostWindow) && !IsIconic(hostWindow))
        {
            SetWindowPos(hostWindow, HwndBottom, 0, 0, 0, 0, SwpBackgroundFlags);
        }
    }

    internal static bool ResizeWindow(IntPtr hostWindow, int width, int height)
    {
        if (hostWindow == IntPtr.Zero)
        {
            return false;
        }

        using var dpiScope = DpiScope.EnterPerMonitorV2();
        RestoreWindow(hostWindow);

        bool ResizeTo(int resizeWidth, int resizeHeight) =>
            SetWindowPos(hostWindow, IntPtr.Zero, 0, 0, resizeWidth, resizeHeight, SwpResizeFlags);

        var applied = ResizeTo(width, height);
        if (
            !applied
            || !TryGetSizeCore(hostWindow, client: false, out var actualWidth, out var actualHeight)
        )
        {
            return applied;
        }

        if (actualWidth != width || actualHeight != height)
        {
            ResizeTo(width, height - 1);
            applied = ResizeTo(width, height);
        }

        return applied;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsPlayerProcessAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return string.Equals(
                process.ProcessName,
                "HD-Player",
                StringComparison.OrdinalIgnoreCase
            );
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static int[] FindInstanceProcessIds(string instance) =>
        string.IsNullOrWhiteSpace(instance)
            ? []
            : MatchingProcessIds(
                "Name = 'HD-Player.exe' OR Name = 'HD-Frontend.exe' "
                    + "OR Name = 'HD-Plus-Service.exe' OR Name = 'HD-Service.exe'",
                instance.Trim()
            );

    [SupportedOSPlatform("windows")]
    private static int[] MatchingProcessIds(string whereClause, string instance)
    {
        List<int> processIds = [];
        using ManagementObjectSearcher searcher = new(
            $"SELECT ProcessId, CommandLine FROM Win32_Process WHERE {whereClause}"
        );
        using var collection = searcher.Get();
        foreach (ManagementObject process in collection)
        {
            using (process)
            {
                var commandLine = process["CommandLine"]?.ToString();
                if (commandLine is not null && CommandLineMatchesInstance(commandLine, instance))
                {
                    processIds.Add(
                        Convert.ToInt32(process["ProcessId"], CultureInfo.InvariantCulture)
                    );
                }
            }
        }
        return [.. processIds];
    }

    private static bool CommandLineMatchesInstance(string commandLine, string instance)
    {
        const string Flag = "--instance";
        var searchFrom = 0;
        while (searchFrom < commandLine.Length)
        {
            var flagIndex = commandLine.IndexOf(
                Flag,
                searchFrom,
                StringComparison.OrdinalIgnoreCase
            );
            if (flagIndex < 0)
            {
                return false;
            }

            searchFrom = flagIndex + Flag.Length;
            if (flagIndex > 0 && !char.IsWhiteSpace(commandLine[flagIndex - 1]))
            {
                continue;
            }

            var index = searchFrom;
            if (index >= commandLine.Length)
            {
                return false;
            }

            if (commandLine[index] == '=')
            {
                index++;
            }
            else if (char.IsWhiteSpace(commandLine[index]))
            {
                while (index < commandLine.Length && char.IsWhiteSpace(commandLine[index]))
                {
                    index++;
                }
            }
            else
            {
                continue;
            }

            if (index >= commandLine.Length)
            {
                return false;
            }

            var quoted = commandLine[index] == '"';
            if (quoted)
            {
                index++;
            }

            if (!commandLine.AsSpan(index).StartsWith(instance, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var after = index + instance.Length;
            if (quoted)
            {
                if (
                    after < commandLine.Length
                    && commandLine[after] == '"'
                    && (
                        after + 1 == commandLine.Length || char.IsWhiteSpace(commandLine[after + 1])
                    )
                )
                {
                    return true;
                }
            }
            else if (after == commandLine.Length || char.IsWhiteSpace(commandLine[after]))
            {
                return true;
            }
        }

        return false;
    }
}
