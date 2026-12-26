using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ChatGPTGuideAssistant.WindowsDetection;

// Out-of-context hooks deliver notifications on the installing thread's message loop.
public sealed class WindowChangeMonitor : IDisposable
{
    private const uint ForegroundChanged = 0x0003;
    private const uint MinimizeStarted = 0x0016;
    private const uint MinimizeEnded = 0x0017;
    private const uint ObjectShown = 0x8002;
    private const uint ObjectHidden = 0x8003;
    private const uint ObjectNameChanged = 0x800C;
    private const uint RootWindow = 2;
    private const uint SkipOwnProcess = 0x0002;

    private readonly Action _windowChanged;
    private readonly WinEventCallback _callback;
    private readonly IntPtr[] _hooks;
    private bool _disposed;

    public WindowChangeMonitor(Action windowChanged)
    {
        _windowChanged = windowChanged;
        _callback = OnWinEvent;
        _hooks =
        [
            Hook(ForegroundChanged, ForegroundChanged),
            Hook(MinimizeStarted, MinimizeEnded),
            Hook(ObjectShown, ObjectHidden),
            Hook(ObjectNameChanged, ObjectNameChanged)
        ];
    }

    private IntPtr Hook(uint firstEvent, uint lastEvent) =>
        SetWinEventHook(firstEvent, lastEvent, IntPtr.Zero, _callback, 0, 0, SkipOwnProcess);

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId,
        uint eventThread, uint eventTime)
    {
        if (_disposed || window == IntPtr.Zero || objectId != 0 || childId != 0)
        {
            return;
        }

        if (eventType == ForegroundChanged ||
            GetAncestor(window, RootWindow) == window && IsTrackedProcess(window))
        {
            _windowChanged();
        }
    }

    private static bool IsTrackedProcess(IntPtr window)
    {
        if (GetWindowThreadProcessId(window, out var processId) == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var hook in _hooks)
        {
            if (hook != IntPtr.Zero)
            {
                UnhookWinEvent(hook);
            }
        }
    }

    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId,
        int childId, uint eventThread, uint eventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint firstEvent, uint lastEvent, IntPtr module,
        WinEventCallback callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
