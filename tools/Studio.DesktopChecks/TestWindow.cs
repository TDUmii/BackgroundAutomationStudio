using System.ComponentModel;
using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Native;

namespace Studio.DesktopChecks;

/// <summary>
/// A real Win32 game-like message recipient. Painting in physical pixels makes the expected
/// client geometry independent of Windows text scaling, themes, fonts and monitor DPI.
/// </summary>
internal sealed class TestWindow : IDisposable
{
    public const int Width = 520, Height = 300;
    public const int PatchX = 116, PatchY = 150;
    public const int TileX = 272, TileY = 104, TileWidth = 116, TileHeight = 92;
    public const string PatchColor = "#15CD8A";
    public const string CoverColor = "#602142";
    private readonly string _class = "StudioFixture_" + Guid.NewGuid().ToString("N");
    private readonly IntPtr _module = NativeMethods.GetModuleHandle(null);
    private readonly WindowProc _callback;
    private readonly CancellationTokenSource _stop;
    private readonly List<Receipt> _events;
    private readonly bool _cover;
    private readonly uint _thread;
    private bool _disposed;
    private VisualCue? _cue;

    public IntPtr Handle { get; }
    public int Activations { get; private set; }
    // Enabled only around a fixed curve. No tracking of ordinary cursor movement,
    // return-to-origin samples or anything outside these owned window procedures.
    public bool TraceDragMoves { get; set; }
    public bool Foreground => NativeMethods.GetForegroundWindow() == Handle;
    public bool Owned => Handle != IntPtr.Zero && NativeMethods.GetWindowThreadProcessId(Handle, out var pid) == _thread &&
        pid == Environment.ProcessId && GetProp(Handle, _class) == new IntPtr(1);
    public bool Ready => Owned && NativeMethods.IsWindowVisible(Handle) && !NativeMethods.IsIconic(Handle);

    public TestWindow(bool cover, List<Receipt> events, CancellationTokenSource stop)
    {
        _events = events;
        _stop = stop;
        _cover = cover;
        _callback = Receive;
        var windowClass = new WindowClass
        {
            Instance = _module, ClassName = _class, Procedure = Marshal.GetFunctionPointerForDelegate(_callback),
            Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512))
        };
        if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
        try
        {
            var margin = cover ? 40 : 0;
            var width = Width + 2 * margin;
            var height = Height + 2 * margin;
            var screenWidth = NativeMethods.GetSystemMetrics(0);
            var screenHeight = NativeMethods.GetSystemMetrics(1);
            if (width > screenWidth || height > screenHeight) throw new InvalidOperationException("Primary monitor must provide at least 600 x 380 pixels.");
            Handle = CreateWindowEx(0x00000008, _class, cover ? "Studio focus guard" : "Studio private input target",
                0x80000000, (screenWidth - width) / 2, (screenHeight - height) / 2, width, height,
                IntPtr.Zero, IntPtr.Zero, _module, IntPtr.Zero);
            if (Handle == IntPtr.Zero || !SetProp(Handle, _class, new IntPtr(1))) throw new Win32Exception();
            _thread = NativeMethods.GetWindowThreadProcessId(Handle, out _);
            NativeMethods.ShowWindow(Handle, 1);
            UpdateWindow(Handle);
        }
        catch
        {
            if (Handle != IntPtr.Zero) DestroyWindow(Handle);
            UnregisterClass(_class, _module);
            throw;
        }
    }

    public void Activate()
    {
        _stop.Token.ThrowIfCancellationRequested();
        Evidence.Require(Ready, "An owned fixture disappeared before activation.");
        if (!Foreground && !NativeMethods.SetForegroundWindow(Handle))
            throw new InvalidOperationException("Windows refused to activate the private test window. Run from the active desktop.");
    }

    public void ShowCue(VisualCue? cue)
    {
        Evidence.Require(!_cover && Owned, "Only the private receiver can display a visual key cue.");
        _cue = cue;
        RedrawCue();
    }

    private void RedrawCue()
    {
        if (!InvalidateRect(Handle, IntPtr.Zero, false) || !UpdateWindow(Handle))
            throw new Win32Exception();
    }

    public void ShrinkCoveredReceiver()
    {
        // Only used as the final covered interruption. Do not move or activate
        // any window. The fixture is destroyed after the release is verified.
        const uint noMoveNoOrderNoActivate = 0x0002 | 0x0004 | 0x0010 | 0x0200;
        Evidence.Require(!_cover && Owned && !Foreground && _cue is { Phase: 1 },
            "The private covered receiver was not holding the visual chord.");
        if (!SetWindowPos(Handle, IntPtr.Zero, 0, 0, Width - 7, Height, noMoveNoOrderNoActivate))
            throw new Win32Exception();
    }

    private IntPtr Receive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (message)
            {
                case 0x000F: // WM_PAINT
                    var dc = BeginPaint(hwnd, out var paint);
                    try
                    {
                        Draw(dc, _cover, _cue?.Visible ?? true);
                        _cue?.Painted();
                    }
                    finally { EndPaint(hwnd, ref paint); }
                    return IntPtr.Zero;
                case 0x0317: // WM_PRINT
                case 0x0318: // WM_PRINTCLIENT
                    _cue?.RecordPrint();
                    Draw(wParam, _cover, _cue?.Visible ?? true);
                    return IntPtr.Zero;
                case 0x0014: // WM_ERASEBKGND
                    return new IntPtr(1);
                case 0x0010: // WM_CLOSE
                    _stop.Cancel();
                    return IntPtr.Zero;
                case NativeMethods.WmActivate when (wParam.ToInt64() & 0xffff) != 0:
                    // Distinguish a real transition from Engine 3's posted compatibility hints.
                    if (NativeMethods.GetForegroundWindow() != hwnd) return IntPtr.Zero;
                    Activations++;
                    break;
                case NativeMethods.WmKeyDown:
                case NativeMethods.WmKeyUp:
                case NativeMethods.WmSysKeyDown:
                case NativeMethods.WmSysKeyUp:
                case NativeMethods.WmChar:
                case NativeMethods.WmMouseMove when TraceDragMoves && (wParam.ToInt64() & NativeMethods.MkLButton) != 0:
                case NativeMethods.WmLButtonDown:
                case NativeMethods.WmLButtonUp:
                    if (message == NativeMethods.WmKeyDown && wParam.ToInt32() == 0x1B) _stop.Cancel();
                    if (_events.Count > 256) _stop.Cancel();
                    else
                    {
                        var edge = new Receipt(_cover, message, wParam.ToInt32(), lParam.ToInt64(), Environment.TickCount64);
                        _events.Add(edge);
                        if (_cue?.Receive(edge) == true) RedrawCue();
                    }
                    return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, message, wParam, lParam);
        }
        catch (Exception)
        {
            // Do not unwind a managed exception through the native message dispatch boundary.
            _stop.Cancel();
            return IntPtr.Zero;
        }
    }

    private static void Draw(IntPtr dc, bool cover, bool show)
    {
        static uint Color(int rgb) => (uint)(((rgb & 0xff) << 16) | (rgb & 0xff00) | ((rgb >> 16) & 0xff));
        void Fill(int x, int y, int width, int height, int rgb)
        {
            var rect = new RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
            var brush = CreateSolidBrush(Color(rgb));
            try { FillRect(dc, ref rect, brush); }
            finally { DeleteObject(brush); }
        }
        void Label(int x, int y, string text) => TextOut(dc, x, y, text, text.Length);

        Fill(0, 0, Width + 80, Height + 80, cover ? 0x602142 : 0x12283C);
        SetBkMode(dc, 1);
        SetTextColor(dc, Color(0xFFFFFF));
        Label(24, 24, cover ? "Studio desktop checks  /  Foreground guard" : "Studio desktop checks  /  Private input target");
        Label(24, 52, "Leave the keyboard and mouse idle. Press Esc to stop.");
        if (cover || !show) return;
        Fill(64, 115, 104, 70, 0x15CD8A);
        Fill(TileX, TileY, TileWidth, TileHeight, 0x267FA8);
        Fill(282, 113, 74, 64, 0xF7BD36);
        Fill(299, 128, 60, 20, 0x273046);
        Fill(347, 143, 28, 39, 0xCA315B);
        Fill(357, 153, 9, 12, 0xFFFFFF);
        Label(64, 218, "Color"); Label(TileX, 218, "Image match");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Owned) { RemoveProp(Handle, _class); DestroyWindow(Handle); }
        UnregisterClass(_class, _module);
        GC.KeepAlive(_callback);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public IntPtr Procedure;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background, Menu;
        public string ClassName;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Paint
    {
        public IntPtr Hdc;
        public int Erase;
        public RECT Bounds;
        public int Restore, Update;
        public Guid Reserved1, Reserved2;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string name, IntPtr module);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint styleEx, string className, string title, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetProp(IntPtr hwnd, string key, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursor);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out Paint paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref Paint paint);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref RECT rect, IntPtr brush);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool TextOut(IntPtr dc, int x, int y, string text, int length);
}
