using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// System-wide low-level mouse hook (WH_MOUSE_LL) that reports left/right button presses with their
/// physical screen position. Must be created on a thread with a message loop (the UI thread).
/// </summary>
public sealed class ClickTracker : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr hMod, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    public const int SM_CXDOUBLECLK = 36, SM_CYDOUBLECLK = 37;

    private readonly LowLevelMouseProc _proc; // keep a reference – the GC must not collect the callback
    private IntPtr _hook;
    private readonly Stopwatch _clock;

    /// <summary>(screen x, screen y, right button?, clock time in seconds)</summary>
    public event Action<int, int, bool, double>? ButtonDown;

    /// <param name="clock">Common time base shared with the recorder.</param>
    public ClickTracker(Stopwatch clock)
    {
        _clock = clock;
        _proc = HookProc;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
    }

    public bool IsActive => _hook != IntPtr.Zero;

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                try { ButtonDown?.Invoke(info.X, info.Y, msg == WM_RBUTTONDOWN, _clock.Elapsed.TotalSeconds); }
                catch { /* never let an exception escape into the hook chain */ }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        ButtonDown = null;
    }
}
