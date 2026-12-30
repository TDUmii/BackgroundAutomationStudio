using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Practice;

public partial class PracticeRoomWindow : Window
{
    private readonly bool _vietnamese;
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(20) };
    private HwndSource? _source;
    private long _tick, _lastPointer;
    private bool _startedActive;
    private PracticeRoom Room => Board.Room;
    private string L(string english, string vietnamese) => _vietnamese ? vietnamese : english;

    public PracticeRoomWindow(bool vietnamese, string sessionId)
    {
        _vietnamese = vietnamese;
        Title = PracticeRoomProject.WindowTitle(sessionId, vietnamese);
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
        Heading.Text = L("Night Harbor", "Cảng Đêm");
        RestartText.Text = L("Reset", "Đặt lại");
        Restart.ToolTip = L("Reset the room (R)", "Đặt lại phòng tập (R)");
        AutomationProperties.SetName(Restart, (string)Restart.ToolTip);
        var work = SystemParameters.WorkArea;
        var scale = Math.Clamp(Math.Min((work.Width - 40) / PracticeRoom.Width,
            (work.Height - 72) / PracticeRoom.Height), .5, 1);
        Layout.Width = PracticeRoom.Width * scale;
        Layout.Height = PracticeRoom.Height * scale;
        _clock.Tick += Tick;
        Deactivated += (_, _) => StopGesture();
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopGesture(); };
        StateChanged += (_, _) => StopGesture();
        DpiChanged += (_, _) => StopGesture();
        LocationChanged += (_, _) => StopGesture();
        ResetRoom();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = (HwndSource)PresentationSource.FromVisual(this)!;
        // Only this window's WndProc. No global input interception or synthetic input.
        _source.AddHook(Receive);
    }

    protected override void OnClosed(EventArgs e)
    {
        _clock.Stop();
        _clock.Tick -= Tick;
        Room.Stop();
        if (_source is { IsDisposed: false } source) source.RemoveHook(Receive);
        _source = null;
        base.OnClosed(e);
    }

    public void ResetRoom()
    {
        _clock.Stop();
        Room.Reset();
        RefreshRoom();
    }

    private void Restart_Click(object sender, RoutedEventArgs args)
    {
        ResetRoom();
        if (IsActive) Board.Focus();
    }

    private void StopGesture()
    {
        if (!Room.Active && !(Room.Stage == PracticeStage.Route && Room.Checkpoint > 0)) return;
        _clock.Stop();
        Room.Stop();
        RefreshRoom();
    }

    private void Watch()
    {
        if (Room.Active && !_clock.IsEnabled)
        {
            _startedActive = NativeMethods.GetForegroundWindow() == _source!.Handle;
            _tick = _lastPointer = Stopwatch.GetTimestamp();
            _clock.Start();
        }
        else if (!Room.Active) _clock.Stop();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_source == null || !IsVisible || WindowState == WindowState.Minimized ||
            _startedActive != (NativeMethods.GetForegroundWindow() == _source.Handle))
        {
            StopGesture();
            return;
        }
        var now = Stopwatch.GetTimestamp();
        if ((Room.Dragging || Room.Pressed) && Stopwatch.GetElapsedTime(_lastPointer, now).TotalSeconds >= 3)
        {
            StopGesture();
            return;
        }
        if (!Room.Driving) return;
        Room.Advance(Stopwatch.GetElapsedTime(_tick, now).TotalMilliseconds);
        _tick = now;
        if (Room.Driving) Board.InvalidateVisual();
        else { _clock.Stop(); RefreshRoom(); }
    }

    private IntPtr Receive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_source == null || hwnd != _source.Handle) return IntPtr.Zero;
        // Mode 3 can post activation hints for games. A local room needs none of
        // them and must not let WPF reactivate it under the runner's no-activate shield.
        if ((message == NativeMethods.WmSetFocus ||
            (message is NativeMethods.WmActivate or NativeMethods.WmActivateApp or NativeMethods.WmNcActivate &&
             (wParam.ToInt64() & 0xffff) != 0)) && NativeMethods.GetForegroundWindow() != hwnd &&
            (NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64() & NativeMethods.WsExNoActivate) != 0)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (message == 0x02A3 && _startedActive && (Room.PointerDrive || Room.Dragging || Room.Pressed))
            StopGesture(); // An ordinary mouse press left the client without capture.
        if (message is NativeMethods.WmKillFocus or 0x001F or 0x0215 || // WM_CANCELMODE or WM_CAPTURECHANGED
            message is NativeMethods.WmActivate or NativeMethods.WmActivateApp && (wParam.ToInt64() & 0xffff) == 0)
        {
            StopGesture();
            return IntPtr.Zero;
        }
        if (!IsVisible || WindowState == WindowState.Minimized || !IsEnabled) return IntPtr.Zero;

        if (message is NativeMethods.WmKeyDown or NativeMethods.WmKeyUp)
        {
            var key = wParam.ToInt32();
            var down = message == NativeMethods.WmKeyDown;
            if (key is not (0x27 or 0x52 or 0x20 or 0x0D or 0x1B)) return IntPtr.Zero;
            if (key is 0x0D or 0x20 && Restart.IsKeyboardFocused) return IntPtr.Zero;
            handled = true;
            if (down && (lParam.ToInt64() & 0x40000000) != 0) return IntPtr.Zero;
            if (key == 0x27)
            {
                if (down) Room.StartDrive();
                else if (Room.Driving && !Room.PointerDrive) Room.Stop();
            }
            else if (down && key == 0x52) ResetRoom();
            else if (down && key == 0x1B) StopGesture();
            else if (down && key is 0x0D or 0x20)
            {
                if (Room.Stage == PracticeStage.Route) Room.KeyboardStep();
                else if (Room.Stage == PracticeStage.Beacon) Room.Light();
            }
            Watch();
            RefreshRoom();
            return IntPtr.Zero;
        }

        if (message is not (NativeMethods.WmLButtonDown or NativeMethods.WmLButtonUp or NativeMethods.WmMouseMove))
            return IntPtr.Zero;
        if (message == NativeMethods.WmMouseMove && !Room.Dragging && !Room.PointerDrive && !Room.Pressed) return IntPtr.Zero;
        var raw = lParam.ToInt64();
        if (!NativeMethods.GetClientRect(hwnd, out var rect) ||
            !PracticeRoom.TryPoint(unchecked((short)raw), unchecked((short)(raw >> 16)), rect.Width, rect.Height, out var point))
        {
            StopGesture();
            return IntPtr.Zero;
        }
        if (message == NativeMethods.WmLButtonDown && point.Y is < 69 or >= 355) return IntPtr.Zero;
        if (!Room.Active && message == NativeMethods.WmLButtonUp) return IntPtr.Zero;
        if (message == NativeMethods.WmMouseMove && (wParam.ToInt64() & NativeMethods.MkLButton) == 0)
        {
            StopGesture();
            return IntPtr.Zero;
        }
        _lastPointer = Stopwatch.GetTimestamp();
        handled = true;
        if (message == NativeMethods.WmLButtonDown) Room.Press(point);
        else if (message == NativeMethods.WmLButtonUp) Room.Release(point);
        else Room.Move(point);
        Watch();
        if (message == NativeMethods.WmMouseMove) Board.InvalidateVisual();
        else RefreshRoom();
        return IntPtr.Zero;
    }

    internal void RefreshRoom()
    {
        Board.InvalidateVisual();
        var complete = Room.Stage == PracticeStage.Complete;
        StepCount.Text = complete ? L("Complete", "Hoàn tất") :
            L($"Step {(int)Room.Stage + 1} of 3", $"Bước {(int)Room.Stage + 1} / 3");
        (Instruction.Text, Hint.Text) = Room.Stage switch
        {
            PracticeStage.Cable => (
                L("Hold the Right arrow until the signal turns green.", "Giữ phím mũi tên phải đến khi đèn chuyển xanh lá."),
                L("You can also press and hold the cable car.", "Bạn cũng có thể nhấn giữ chuột trên cabin.")),
            PracticeStage.Route => (
                Room.Retry ? L("Try again from the blue cell.", "Hãy kéo lại từ lõi màu xanh dương.")
                    : L("Drag the blue cell through points 1, 2 and 3.", "Kéo lõi xanh lần lượt qua các điểm 1, 2, 3."),
                L("Keep the button down until point 3, or press Space for each point.",
                    "Giữ chuột đến điểm 3 hoặc nhấn phím cách để đi từng điểm.")),
            PracticeStage.Beacon => (
                L("Click the amber beacon.", "Nhấp vào đèn hiệu màu cam."),
                L("You can also press Enter to light the harbor.", "Bạn cũng có thể nhấn Enter để thắp sáng cảng.")),
            _ => (L("The harbor is lit.", "Đèn cảng đã sáng."),
                L("All three steps are complete. Press R to try again.", "Bạn đã hoàn tất cả ba bước. Nhấn R để tập lại."))
        };
        AutomationProperties.SetName(Board, $"{StepCount.Text}. {Instruction.Text} {Hint.Text}");
        var bars = new[] { First, Second, Third };
        for (var i = 0; i < bars.Length; i++)
            bars[i].Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                i < (int)Room.Stage ? PracticeRoom.Green : i == (int)Room.Stage ? PracticeRoom.Ready : "#3D495E"));
    }
}
