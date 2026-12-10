using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// System-wide keyboard hook (WH_KEYBOARD_LL) that reports keyboard SHORTCUTS for the key overlay.
/// For privacy, ordinary typing is never recorded: only combinations with Ctrl, Alt or Win and – optionally – single
/// special keys such as Enter, Esc, Tab or the F keys. Must be created on a thread with a message loop (UI thread).
/// </summary>
public sealed class KeyTracker : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint VkCode, ScanCode, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);

    private readonly LowLevelKeyboardProc _proc;
    private IntPtr _hook;
    private readonly Stopwatch _clock;
    private readonly HashSet<uint> _down = new();
    private readonly bool _specialKeys;

    /// <summary>(text such as "Ctrl + Shift + S", clock time in seconds)</summary>
    public event Action<string, double>? Shortcut;

    public KeyTracker(Stopwatch clock, bool specialKeys)
    {
        _clock = clock;
        _specialKeys = specialKeys;
        _proc = HookProc;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
    }

    private bool Ctrl => _down.Contains(0xA2) || _down.Contains(0xA3) || _down.Contains(0x11);
    private bool Alt => _down.Contains(0xA4) || _down.Contains(0xA5) || _down.Contains(0x12);
    private bool Shift => _down.Contains(0xA0) || _down.Contains(0xA1) || _down.Contains(0x10);
    private bool Win => _down.Contains(0x5B) || _down.Contains(0x5C);

    private static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C;

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int msg = wParam.ToInt32();
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                uint vk = info.VkCode;
                if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
                {
                    bool repeat = !_down.Add(vk); // auto-repeat while held
                    if (!repeat && !IsModifier(vk))
                    {
                        string? text = Describe(vk);
                        if (text != null) Shortcut?.Invoke(text, _clock.Elapsed.TotalSeconds);
                    }
                }
                else if (msg is WM_KEYUP or WM_SYSKEYUP) _down.Remove(vk);
            }
            catch { /* never let an exception escape into the hook chain */ }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>The text of a shortcut, or null if the key is ordinary typing (never recorded).</summary>
    private string? Describe(uint vk)
    {
        bool withModifier = Ctrl || Alt || Win;
        bool special = IsSpecial(vk);
        if (!withModifier && !(special && _specialKeys)) return null;
        // Shift + letter / digit alone is typing
        var parts = new List<string>();
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(KeyName(vk));
        return string.Join(" + ", parts);
    }

    private static bool IsSpecial(uint vk) =>
        vk is 0x0D or 0x1B or 0x09 or 0x2E or 0x2C || (vk >= 0x70 && vk <= 0x87); // Enter, Esc, Tab, Del, PrtSc, F1–F24

    private static string KeyName(uint vk)
    {
        switch (vk)
        {
            case 0x0D: return "Enter";
            case 0x1B: return "Esc";
            case 0x09: return "Tab";
            case 0x20: return "Space";
            case 0x08: return "Backspace";
            case 0x2E: return "Del";
            case 0x2D: return "Ins";
            case 0x24: return "Home";
            case 0x23: return "End";
            case 0x21: return "PgUp";
            case 0x22: return "PgDn";
            case 0x25: return "←";
            case 0x26: return "↑";
            case 0x27: return "→";
            case 0x28: return "↓";
            case 0x2C: return "PrtSc";
            case 0x5D: return "Menu";
        }
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
        if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
        if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
        uint ch = MapVirtualKey(vk, 2); // MAPVK_VK_TO_CHAR
        if (ch != 0) return char.ToUpperInvariant((char)(ch & 0x7FFF)).ToString();
        return $"Key {vk}";
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        Shortcut = null;
    }
}

/// <summary>
/// Samples the mouse cursor (position and shape) about 60 times a second, so it can be drawn by the editor instead of
/// being burnt into the video: bigger, smoothed, hidden when idle. Cursor images are captured once per shape.
/// </summary>
public sealed class CursorTracker : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO pci);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    private const int CURSOR_SHOWING = 1, DI_NORMAL = 3, Canvas = 128;

    private readonly Stopwatch _clock;
    private readonly Int32Rect _region;
    private readonly Thread _thread;
    private volatile bool _stop;
    private readonly object _lock = new();
    private readonly List<double[]> _samples = new();
    private readonly Dictionary<IntPtr, int> _shapeIds = new();
    private readonly List<CursorShape> _shapes = new();
    private (int X, int Y, int Shape) _last = (int.MinValue, 0, -2);

    public CursorTracker(Stopwatch clock, Int32Rect region)
    {
        _clock = clock;
        _region = region;
        _thread = new Thread(Run) { IsBackground = true, Name = "Cursor sampling", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        while (!_stop)
        {
            try { Sample(); } catch { /* keep sampling */ }
            Thread.Sleep(15);
        }
    }

    private void Sample()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci)) return;
        int shape = (ci.flags & CURSOR_SHOWING) != 0 && ci.hCursor != IntPtr.Zero ? ShapeId(ci.hCursor) : -1;
        int x = ci.ptScreenPos.X - _region.X, y = ci.ptScreenPos.Y - _region.Y;
        if (x == _last.X && y == _last.Y && shape == _last.Shape) return; // only changes are stored
        _last = (x, y, shape);
        double t = _clock.Elapsed.TotalSeconds;
        lock (_lock) _samples.Add([Math.Round(t, 4), x, y, shape]);
    }

    private int ShapeId(IntPtr hCursor)
    {
        if (_shapeIds.TryGetValue(hCursor, out var id)) return id;
        id = _shapes.Count;
        _shapeIds[hCursor] = id;
        var shape = Capture(hCursor, id);
        lock (_lock) _shapes.Add(shape);
        return id;
    }

    /// <summary>
    /// Draws the cursor on black and on white and derives colour and transparency from both
    /// (works for colour cursors with alpha as well as for classic monochrome ones).
    /// </summary>
    private static CursorShape Capture(IntPtr hCursor, int id)
    {
        int hx = 0, hy = 0;
        if (GetIconInfo(hCursor, out var ii))
        {
            hx = ii.xHotspot; hy = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        byte[] onBlack = Render(hCursor, 0x00), onWhite = Render(hCursor, 0xFF);
        var bgra = new byte[Canvas * Canvas * 4];
        int maxX = 0, maxY = 0;
        for (int i = 0; i < Canvas * Canvas; i++)
        {
            int o = i * 4;
            int a = 255 - ((onWhite[o] - onBlack[o]) + (onWhite[o + 1] - onBlack[o + 1]) + (onWhite[o + 2] - onBlack[o + 2])) / 3;
            a = Math.Clamp(a, 0, 255);
            if (a == 0) continue;
            for (int c = 0; c < 3; c++) bgra[o + c] = (byte)Math.Clamp(onBlack[o + c] * 255 / a, 0, 255);
            bgra[o + 3] = (byte)a;
            maxX = Math.Max(maxX, i % Canvas);
            maxY = Math.Max(maxY, i / Canvas);
        }
        int w = Math.Max(1, maxX + 1), h = Math.Max(1, maxY + 1);
        var cropped = new byte[w * h * 4];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(bgra, y * Canvas * 4, cropped, y * w * 4, w * 4);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, cropped, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return new CursorShape { Id = id, HotX = hx, HotY = hy, Width = w, Height = h, Png = Convert.ToBase64String(ms.ToArray()) };
    }

    private static byte[] Render(IntPtr hCursor, byte background)
    {
        var result = new byte[Canvas * Canvas * 4];
        var bmi = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = Canvas, biHeight = -Canvas, biPlanes = 1, biBitCount = 32,
        };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr dib = CreateDIBSection(dc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero) { DeleteDC(dc); return result; }
        IntPtr old = SelectObject(dc, dib);
        var fill = new byte[Canvas * Canvas * 4];
        Array.Fill(fill, background);
        Marshal.Copy(fill, 0, bits, fill.Length);
        DrawIconEx(dc, 0, 0, hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        Marshal.Copy(bits, result, 0, result.Length);
        SelectObject(dc, old);
        DeleteObject(dib);
        DeleteDC(dc);
        return result;
    }

    /// <summary>Stops sampling and returns the track with times relative to <paramref name="fileStart"/> (clock time of the first frame).</summary>
    public CursorTrack Finish(double fileStart)
    {
        _stop = true;
        _thread.Join(500);
        var track = new CursorTrack();
        lock (_lock)
        {
            track.Shapes = _shapes.ToList();
            foreach (var s in _samples)
            {
                double t = Math.Round(s[0] - fileStart, 4);
                if (t < -1) continue;
                track.Samples.Add([Math.Max(0, t), s[1], s[2], s[3]]);
            }
            _samples.Clear();
        }
        return track;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(500);
    }
}
