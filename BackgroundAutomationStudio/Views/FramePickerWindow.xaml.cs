using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static BackgroundAutomationStudio.Services.VisionImage;

namespace BackgroundAutomationStudio.Views;

public partial class FramePickerWindow : Window
{
    private readonly AutomationAction _action;
    private readonly WindowTarget _target;
    private readonly FramePickerMode _mode;
    private readonly Func<CancellationToken, Task<CapturedClientFrame>> _capture;
    private readonly CancellationTokenSource _lifetime = new();
    private CapturedClientFrame? _frame;
    private BitmapSource? _image;
    private FramePreview? _preview;
    private FrameViewport _viewport;
    private FrameSelection? _selection;
    private POINT? _anchor;
    private POINT _cursor;
    private bool _mouseDown;
    private bool _busy;
    private bool _closed;
    private static readonly int?[] SearchMargins = [null, 24, 96, 192];
    private int? SearchMargin => _mode is FramePickerMode.Template or FramePickerMode.Color &&
        SearchRadius.SelectedIndex is >= 0 and < 4 ? SearchMargins[SearchRadius.SelectedIndex] : null;
    internal bool AppliedSearchArea { get; private set; }
    private bool IsPreview => _mode == FramePickerMode.Preview;
    private bool TwoPoints => _mode is FramePickerMode.Drag or FramePickerMode.Template or FramePickerMode.Region;
    private static readonly Brush Ice = new SolidColorBrush(Color.FromRgb(158, 192, 255));

    internal FramePickerWindow(AutomationAction action, WindowTarget target, FramePickerMode mode, Func<CancellationToken, Task<CapturedClientFrame>> capture)
    {
        _action = action;
        _target = target;
        _mode = mode;
        _capture = capture;
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);
        Title = Heading.Text = mode switch
        {
            FramePickerMode.Point => L("Pick a point", "Chọn một điểm"),
            FramePickerMode.Drag => L("Set the drag path", "Chọn đường kéo"),
            FramePickerMode.Template => L("Crop an image template", "Cắt ảnh mẫu"),
            FramePickerMode.Color => L("Sample a color", "Lấy mẫu màu"),
            FramePickerMode.Region => L("Select the search region", "Chọn vùng quét"),
            _ => action is PointerAction ? L("Preview the point", "Xem trước điểm") : L("Test the match", "Kiểm tra kết quả")
        };
        Instructions.Text = IsPreview
            ? L("This checks one snapshot without sending any input. Refresh to check again.",
                "Chỉ kiểm tra một ảnh chụp, không gửi thao tác. Chụp lại để kiểm tra lần nữa.")
            : TwoPoints
                ? L("Drag across the snapshot, or move with the arrow keys and press Space at each end. Ctrl moves 10 pixels.",
                    "Kéo trên ảnh hoặc dùng các phím mũi tên và nhấn Space ở hai đầu. Giữ Ctrl để di chuyển 10 pixel.")
                : L("Click on the snapshot, or use the arrow keys and press Space. Ctrl moves 10 pixels.",
                    "Nhấp trên ảnh hoặc dùng các phím mũi tên rồi nhấn Space. Giữ Ctrl để di chuyển 10 pixel.");
        RefreshButton.Content = L("Refresh  F5", "Chụp lại  F5");
        AcceptButton.Content = mode switch
        {
            FramePickerMode.Color => L("Use color", "Dùng màu"),
            FramePickerMode.Template => L("Use template", "Dùng ảnh mẫu"),
            FramePickerMode.Point => L("Use point", "Dùng điểm"),
            FramePickerMode.Drag => L("Use path", "Dùng đường kéo"),
            _ => L("Use region", "Dùng vùng quét")
        };
        if (IsPreview)
        {
            AcceptButton.Visibility = Visibility.Collapsed;
            CancelButton.Content = L("Close", "Đóng");
            CancelButton.IsDefault = true;
        }
        if (mode is FramePickerMode.Template or FramePickerMode.Color)
        {
            SearchOptions.Visibility = Visibility.Visible;
            SearchCaption.Text = L("Search region", "Vùng quét");
            SearchRadius.Items.Add(L("Keep current region", "Giữ vùng hiện tại"));
            foreach (var margin in SearchMargins.Skip(1))
                SearchRadius.Items.Add(L($"Add {margin} px on each side", $"Thêm {margin} px mỗi cạnh"));
            SearchRadius.SelectedIndex = 0;
            SearchRadius.ToolTip = L("For a fixed button, limit matching to the dotted box. Leave moving cues a wider search area.",
                "Với nút cố định, chỉ quét trong khung nét đứt. Nếu mục tiêu di chuyển, hãy chọn vùng rộng hơn.");
            SearchSize.Text = L("Leave the current search region unchanged.", "Không thay đổi vùng quét đang dùng.");
        }
        AutomationProperties.SetName(Surface, Heading.Text);
        AutomationProperties.SetHelpText(Surface, Instructions.Text);
        Surface.Cursor = IsPreview ? Cursors.Arrow : Cursors.Cross;
        EmptyText.Text = L("Reading the target window...", "Đang đọc cửa sổ đích...");
        SampleLine.Visibility = Magnifier.Visibility = Visibility.Collapsed;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_frame is null) await RefreshFrameAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshFrameAsync();

    internal async Task RefreshFrameAsync()
    {
        if (_busy || _closed) return;
        var token = _lifetime.Token;
        SetBusy(true);
        ClearFrame();
        EmptyPanel.Visibility = Visibility.Visible;
        EmptyText.Text = L("Reading the target window...", "Đang đọc cửa sổ đích...");
        try
        {
            var frame = await _capture(token);
            token.ThrowIfCancellationRequested();
            var image = await Task.Run(() => FramePickerSession.DecodeFrame(frame), token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            FramePreview? preview = null;
            if (IsPreview)
            {
                EmptyText.Text = L("Checking this frame...", "Đang kiểm tra ảnh chụp...");
                var action = _action.Clone();
                preview = await Task.Run(() => FramePickerSession.Preview(action, _target, frame, token), token).WaitAsync(token);
                token.ThrowIfCancellationRequested();
            }
            PresentFrame(frame, image, preview);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_closed) return;
            EmptyText.Text = L("No usable snapshot. Check the target and refresh.", "Không có ảnh hợp lệ. Hãy kiểm tra cửa sổ đích và chụp lại.");
            ShowError(ex.Message);
        }
        finally
        {
            if (!_closed) { SetBusy(false); if (_image is not null) Surface.Focus(); else RefreshButton.Focus(); }
        }
    }

    internal void PresentFrame(CapturedClientFrame frame, BitmapSource image, FramePreview? preview = null, FrameSelection? selection = null)
    {
        _frame = frame;
        _image = image;
        _preview = preview;
        _selection = selection;
        _cursor = preview?.Point ?? selection?.End ?? new POINT(frame.Width / 2, frame.Height / 2);
        EmptyPanel.Visibility = ErrorPanel.Visibility = Visibility.Collapsed;
        SampleLine.Visibility = Magnifier.Visibility = Visibility.Visible;
        Snapshot.Source = ZoomBrush.ImageSource = image;
        SourceInfo.Text = $"{_target.ProcessName}   {frame.Width} × {frame.Height}   {frame.Method}";
        SourceInfo.ToolTip = SourceInfo.Text + (frame.FallbackReason is { } reason ? $"   {reason}" : string.Empty);
        Refit();
        UpdateReadout();
    }

    private void Refit()
    {
        if (_frame is null) return;
        _viewport = FrameViewport.Fit(Surface.ActualWidth, Surface.ActualHeight, _frame.Width, _frame.Height);
        if (_viewport.Width == 0) return;
        Canvas.SetLeft(Snapshot, _viewport.Bounds.Left);
        Canvas.SetTop(Snapshot, _viewport.Bounds.Top);
        Snapshot.Width = _viewport.Bounds.Width;
        Snapshot.Height = _viewport.Bounds.Height;
        Redraw();
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => Refit();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (!_busy) _ = RefreshFrameAsync();
        }
        else if (e.Key == Key.Escape && !SearchRadius.IsDropDownOpen)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Surface_KeyDown(object sender, KeyEventArgs e)
    {
        if (_busy || _frame is null || _mouseDown) return;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: _cursor.X = Math.Max(0, _cursor.X - step); break;
            case Key.Right: _cursor.X = Math.Min(_frame.Width - 1, _cursor.X + step); break;
            case Key.Up: _cursor.Y = Math.Max(0, _cursor.Y - step); break;
            case Key.Down: _cursor.Y = Math.Min(_frame.Height - 1, _cursor.Y + step); break;
            case Key.Home: _cursor = new POINT(0, 0); break;
            case Key.End: _cursor = new POINT(_frame.Width - 1, _frame.Height - 1); break;
            case Key.Space when !IsPreview:
                if (e.IsRepeat) break;
                if (TwoPoints && _anchor is null) { _anchor = _cursor; _selection = null; }
                else { _selection = new FrameSelection(_anchor ?? _cursor, _cursor); _anchor = null; }
                ErrorPanel.Visibility = Visibility.Collapsed;
                break;
            default: return;
        }
        e.Handled = true;
        UpdateReadout();
    }

    private void Surface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _frame is null || _viewport.Hit(e.GetPosition(Surface), false) is not { } point) return;
        Surface.Focus();
        if (IsPreview) return;
        if (!Surface.CaptureMouse()) return;
        _mouseDown = true;
        _anchor = _cursor = point;
        _selection = null;
        ErrorPanel.Visibility = Visibility.Collapsed;
        e.Handled = true;
        UpdateReadout();
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (_busy || _frame is null || _viewport.Hit(e.GetPosition(Surface), _mouseDown) is not { } point) return;
        if (_cursor.X == point.X && _cursor.Y == point.Y) return;
        _cursor = point;
        UpdateReadout();
    }

    private void Surface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mouseDown) return;
        if (_viewport.Hit(e.GetPosition(Surface), true) is { } point)
        {
            _cursor = point;
            _selection = new FrameSelection(TwoPoints ? _anchor ?? point : point, point);
        }
        _anchor = null;
        _mouseDown = false;
        Surface.ReleaseMouseCapture();
        e.Handled = true;
        UpdateReadout();
    }

    private void Surface_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_mouseDown) return;
        _mouseDown = false;
        _anchor = null;
        UpdateReadout();
    }

    private void UpdateReadout()
    {
        if (_image is null || _frame is null) return;
        var sample = FramePickerSession.Pixel(_image, _cursor);
        Swatch.Background = new SolidColorBrush(sample);
        SampleText.Text = $"#{sample.R:X2}{sample.G:X2}{sample.B:X2}   X {_cursor.X}   Y {_cursor.Y}";
        ZoomBrush.Viewbox = new Rect((_cursor.X - 5d) / _frame.Width, (_cursor.Y - 5d) / _frame.Height,
            11d / _frame.Width, 11d / _frame.Height);
        var selected = _selection ?? (_anchor is { } start ? new FrameSelection(start, _cursor) : (FrameSelection?)null);
        Readout.Foreground = (Brush)FindResource("TextPrimary");
        if (_preview is { } preview)
        {
            Readout.Text = preview.Message;
            if (!preview.Satisfied) Readout.Foreground = (Brush)FindResource("TextSecondary");
        }
        else if (selected is { } s)
        {
            var rect = s.Bounds;
            Readout.Text = _mode switch
            {
                FramePickerMode.Point => L("Selected", "Đã chọn") + $"   X {s.End.X}   Y {s.End.Y}",
                FramePickerMode.Drag => $"1   ({s.Start.X}, {s.Start.Y})     2   ({s.End.X}, {s.End.Y})",
                FramePickerMode.Color => L("Selected", "Đã chọn") + $"   {SelectedHex(s.End)}",
                _ => $"X {rect.X}   Y {rect.Y}     {rect.Width} × {rect.Height} px"
            };
        }
        else Readout.Text = TwoPoints ? L("Drag to select", "Kéo để chọn") : L("Choose a pixel", "Chọn một điểm ảnh");
        AcceptButton.IsEnabled = !_busy && _selection is not null;
        Redraw();
    }

    private string SelectedHex(POINT point)
    {
        var sample = FramePickerSession.Pixel(_image!, point);
        return $"#{sample.R:X2}{sample.G:X2}{sample.B:X2}";
    }

    private void SearchRadius_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_frame != null) Redraw();
    }

    private void ShowSearchArea(FrameSelection? selection)
    {
        if (SearchOptions.Visibility != Visibility.Visible || _frame == null) return;
        if (SearchMargin is not { } margin)
        {
            SearchSize.Text = L("Leave the current search region unchanged.", "Không thay đổi vùng quét đang dùng.");
            return;
        }
        if (!selection.HasValue || _target.ScaleToClient && !_target.HasReferenceSize)
        {
            SearchSize.Text = L("Select a cue to preview the region.", "Chọn mẫu để xem trước vùng quét.");
            return;
        }
        var box = FrameSearchArea.Around(selection.Value, margin, _frame.Width, _frame.Height, _target).Visible;
        DrawRect(box, dashed: true);
        var fraction = box.Width * (double)box.Height / (_frame.Width * (double)_frame.Height);
        var percent = fraction < .001 ? "<0.1%" : (fraction * 100).ToString("0.#") + "%";
        SearchSize.Text = L($"{box.Width} × {box.Height} px   ·   {percent} of the window",
            $"{box.Width} × {box.Height} px   ·   {percent} diện tích cửa sổ");
    }

    private void Redraw()
    {
        Overlay.Children.Clear();
        if (_viewport.Width == 0) return;
        if (_preview is { } preview)
        {
            if (preview.Region is { } search) DrawRect(search, dashed: true);
            if (preview.Match is { } match) DrawRect(match);
            if (preview.Point is { } actual) DrawPoint(actual);
            return;
        }
        var selected = _selection ?? (_anchor is { } start ? new FrameSelection(start, _cursor) : (FrameSelection?)null);
        ShowSearchArea(selected);
        if (selected is { } s)
        {
            if (_mode is FramePickerMode.Region or FramePickerMode.Template) DrawRect(s.Bounds);
            else if (_mode == FramePickerMode.Drag)
            {
                DrawLine(_viewport.Center(s.Start), _viewport.Center(s.End));
                DrawPoint(s.Start, "1");
                DrawPoint(s.End, "2");
            }
            else DrawPoint(s.End);
        }
        if (_selection is null && _anchor is null || Surface.IsKeyboardFocused && !_mouseDown && selected?.End.Equals(_cursor) != true)
            DrawPoint(_cursor, minor: true);
    }

    private void DrawRect(Int32Rect pixels, bool dashed = false)
    {
        var rect = _viewport.Map(pixels);
        foreach (var thickness in new[] { 4d, 2d })
        {
            var shape = new Rectangle
            {
                Width = Math.Max(4, rect.Width), Height = Math.Max(4, rect.Height),
                StrokeThickness = thickness, Stroke = thickness == 4 ? Brushes.Black : dashed ? Brushes.White : Ice
            };
            if (dashed) shape.StrokeDashArray = new DoubleCollection([8 / thickness, 5 / thickness]);
            Canvas.SetLeft(shape, rect.Left);
            Canvas.SetTop(shape, rect.Top);
            Overlay.Children.Add(shape);
        }
    }

    private void DrawLine(Point a, Point b, bool minor = false)
    {
        foreach (var thickness in new[] { 4d, 2d })
            Overlay.Children.Add(new Line
            {
                X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y,
                Stroke = thickness == 4 ? Brushes.Black : minor ? Brushes.White : Ice,
                StrokeThickness = minor ? thickness - 1 : thickness
            });
    }

    private void DrawPoint(POINT pixel, string? number = null, bool minor = false)
    {
        var at = _viewport.Center(pixel);
        var radius = minor ? 7 : 12;
        DrawLine(new Point(at.X - radius, at.Y), new Point(at.X + radius, at.Y), minor);
        DrawLine(new Point(at.X, at.Y - radius), new Point(at.X, at.Y + radius), minor);
        if (number is null) return;
        var label = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(4), Width = 20, Height = 20,
            Child = new TextBlock { Text = number, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold }
        };
        Canvas.SetLeft(label, Math.Clamp(at.X + 8, 0, Math.Max(0, Surface.ActualWidth - 20)));
        Canvas.SetTop(label, Math.Clamp(at.Y - 26, 0, Math.Max(0, Surface.ActualHeight - 20)));
        Overlay.Children.Add(label);
    }

    private async void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || IsPreview || _frame is not { } frame || _image is null || _selection is not { } chosen) return;
        var token = _lifetime.Token;
        SetBusy(true);
        try
        {
            var sample = _mode == FramePickerMode.Color ? FramePickerSession.Pixel(_image, chosen.End) : (Color?)null;
            byte[]? template = null;
            if (_mode == FramePickerMode.Template)
            {
                Readout.Text = L("Preparing the template...", "Đang tạo ảnh mẫu...");
                template = await Task.Run(() => FramePickerSession.CropTemplate(frame, _target, chosen), token).WaitAsync(token);
            }
            token.ThrowIfCancellationRequested();
            var margin = SearchMargin;
            FramePickerSession.Apply(_action, _target, frame.Width, frame.Height, _mode, chosen, template, sample, margin);
            AppliedSearchArea = margin.HasValue;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closed) ShowError(ex.Message); }
        finally { if (!_closed) { SetBusy(false); UpdateReadout(); } }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshButton.IsEnabled = Surface.IsEnabled = SearchRadius.IsEnabled = !busy;
        AcceptButton.IsEnabled = !busy && _selection is not null;
        if (busy) ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void ClearFrame()
    {
        _mouseDown = false;
        _selection = null;
        _anchor = null;
        _preview = null;
        _frame = null;
        _image = null;
        _viewport = default;
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        Snapshot.Source = ZoomBrush.ImageSource = null;
        Overlay.Children.Clear();
        Readout.Text = SourceInfo.Text = SearchSize.Text = string.Empty;
        SampleLine.Visibility = Magnifier.Visibility = Visibility.Collapsed;
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _lifetime.Cancel();
        ClearFrame();
        _lifetime.Dispose();
    }
}
