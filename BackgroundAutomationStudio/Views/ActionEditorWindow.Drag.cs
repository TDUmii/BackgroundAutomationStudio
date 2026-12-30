using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;
using static BackgroundAutomationStudio.Services.VisionImage;
using StudioDrag = BackgroundAutomationStudio.Models.DragAction;

namespace BackgroundAutomationStudio.Views;

public partial class ActionEditorWindow
{
    private DragPathDraft? _path;
    private StudioDrag? _preview;
    private bool _updatingPoint;
    private bool _pointEdited;
    private bool _refreshPending;

    private void InitializeDragPreview(StudioDrag drag)
    {
        _path = new DragPathDraft(drag);
        DragPreviewPanel.Visibility = Visibility.Visible;
        ClearPoints.Content = L("Straight line", "Nối thẳng");
        RestorePoints.Content = L("Restore path", "Khôi phục đường");
        PointTime.TextChanged += OnPointEdited;
        PointX.TextChanged += OnPointEdited;
        PointY.TextChanged += OnPointEdited;
        RefreshDragPreview(drag.Milliseconds / 2);
    }

    private void OnPointEdited(object sender, TextChangedEventArgs args)
    {
        if (_updatingPoint) return;
        _pointEdited = true;
        UpdatePointCommands();
    }

    private void DragField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_path == null || _refreshPending || _closed) return;
        _refreshPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _refreshPending = false;
            if (!_closed) RefreshDragPreview();
        }, System.Windows.Threading.DispatcherPriority.DataBind);
    }

    private void RefreshDragPreview(int? at = null)
    {
        if (_path == null || Action is not StudioDrag drag) return;
        var preview = new StudioDrag
        {
            StartX = drag.StartX, StartY = drag.StartY, EndX = drag.EndX, EndY = drag.EndY,
            Milliseconds = drag.Milliseconds
        };
        try
        {
            foreach (var field in FindVisualChildren<TextBox>(EditorBody))
            {
                var name = field.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path?.Path;
                if (name is not ("StartX" or "StartY" or "EndX" or "EndY" or "Milliseconds")) continue;
                if (!Number(field, out var value) || (name == "Milliseconds" && value == 0))
                    throw new InvalidOperationException(L("Check the endpoints and duration.", "Kiểm tra hai đầu và thời lượng kéo."));
                switch (name)
                {
                    case "StartX": preview.StartX = value; break;
                    case "StartY": preview.StartY = value; break;
                    case "EndX": preview.EndX = value; break;
                    case "EndY": preview.EndY = value; break;
                    case "Milliseconds": preview.Milliseconds = value; break;
                }
            }
            _path.Apply(preview);
            _preview = preview;
            DragPreviewIssue.Visibility = Visibility.Collapsed;
            DragScrub.IsEnabled = true;
            DragScrub.LargeChange = Math.Max(1, preview.Milliseconds / 20);
            DragScrub.Maximum = preview.Milliseconds;
            if (at != null) DragScrub.Value = Math.Clamp(at.Value, 0, preview.Milliseconds);
            DrawAt((int)DragScrub.Value, updatePoint: !_pointEdited);
        }
        catch (InvalidOperationException error)
        {
            _preview = null;
            DragChart.Show(null, 0);
            DragScrub.IsEnabled = false;
            DragPreviewReadout.Text = "";
            DragPreviewIssue.Text = error.Message;
            DragPreviewIssue.Visibility = Visibility.Visible;
        }
        DragPreviewCaption.Text = _path.Count == 0 ? L("Straight line", "Đường thẳng")
            : L($"{_path.Count:N0} intermediate {(_path.Count == 1 ? "point" : "points")}", $"{_path.Count:N0} điểm giữa");
        UpdatePointCommands();
    }

    private void UpdatePointCommands()
    {
        if (_path == null) return;
        RemovePoint.IsEnabled = Number(PointTime, out var time) && _path.Contains(time);
        ClearPoints.IsEnabled = _path.Count > 0;
        RestorePoints.IsEnabled = _path.CanRestore || _pointEdited;
    }

    private static bool Number(TextBox text, out int value) =>
        int.TryParse(text.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private void DrawAt(int time, bool updatePoint)
    {
        if (_preview == null) return;
        var (x, y) = DragPath.PositionAt(_preview, time);
        DragChart.Show(_preview, time);
        DragPreviewReadout.Text = $"{time:N0} ms   X {x}  Y {y}";
        if (!updatePoint) return;
        _updatingPoint = true;
        try
        {
            PointTime.Text = time.ToString(CultureInfo.InvariantCulture);
            PointX.Text = x.ToString(CultureInfo.InvariantCulture);
            PointY.Text = y.ToString(CultureInfo.InvariantCulture);
            _pointEdited = false;
        }
        finally { _updatingPoint = false; }
        UpdatePointCommands();
    }

    private void DragScrub_Changed(object sender, RoutedPropertyChangedEventArgs<double> args) =>
        DrawAt((int)args.NewValue, updatePoint: true);

    private void DragNeighbor_Click(object sender, RoutedEventArgs e)
    {
        if (_path == null || _preview == null) return;
        DragScrub.Value = _path.Neighbor((int)DragScrub.Value, _preview.Milliseconds, sender is Button { Tag: "Next" });
    }

    private void SetDragPoint_Click(object sender, RoutedEventArgs e)
    {
        if (_path == null) return;
        ClearError();
        if (!Number(PointTime, out var time) || !Number(PointX, out var x) || !Number(PointY, out var y))
        {
            ShowError(L("Use whole numbers for time, X and Y.", "Nhập số nguyên không âm cho thời gian, X và Y."));
            return;
        }
        if (_preview == null) { ShowError(DragPreviewIssue.Text); return; }
        try
        {
            _path.Set(time, x, y, _preview.Milliseconds);
            _pointEdited = false;
            RefreshDragPreview(time);
        }
        catch (InvalidOperationException error) { ShowError(error.Message); }
    }

    private void EditDragPoints_Click(object sender, RoutedEventArgs e)
    {
        if (_path == null || sender is not Button button) return;
        ClearError();
        switch (button.Tag)
        {
            case "Restore": _path.Restore(); break;
            case "Clear": _path.Clear(); break;
            case "Remove" when Number(PointTime, out var time): _path.Remove(time); break;
            default: return;
        }
        _pointEdited = false;
        RefreshDragPreview();
    }

    private bool CommitDragPath(StudioDrag drag)
    {
        if (_path == null) return true;
        if (_pointEdited)
        {
            PointEditor.IsExpanded = true;
            PointTime.BringIntoView();
            PointTime.Focus();
            return ShowError(L("Set this point first, or move the slider to discard your draft point.",
                "Chọn Đặt điểm để lưu mốc, hoặc di chuyển thanh tua để bỏ thay đổi của mốc này."));
        }
        try
        {
            _path.Apply(drag);
            DragPath.Validate(drag, default);
            return true;
        }
        catch (InvalidOperationException error)
        {
            DragPreviewPanel.BringIntoView();
            return ShowError(error.Message);
        }
    }
}
