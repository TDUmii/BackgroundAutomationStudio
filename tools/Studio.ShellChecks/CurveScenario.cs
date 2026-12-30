namespace Studio.ShellChecks;

internal static class CurveFixture
{
    internal static string Note(string project) => "Curve-" + project;

    internal static string Initial(string project) => $"# NOTE {Note(project)}\nDRAG 20 40 220 140 400";

    // Deliberately independent of Studio's interpolation and serialization code.
    internal static string Saved(string project) =>
        $"# DRAG_POINT 200 140 220\n# DRAG_POINT 600 280 100\n# NOTE {Note(project)}\nDRAG 40 60 360 300 800";

    internal static bool MatchesReadout(string? text, int time, int x, int y) =>
        text != null && string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)) ==
            FormattableString.Invariant($"{time} ms X {x} Y {y}");
}

internal sealed partial class Scenario
{
    private void CheckCurve(PreviewUi ui)
    {
        var initial = CurveFixture.Initial(project);
        var saved = CurveFixture.Saved(project);
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", Fixture.FixedPoint);
        ui.Edit("ScriptBox", initial);
        ui.ExpectEnabled("CheckButton", true);
        ui.Select("VisualTab");
        var editor = ui.OpenCurveEditor();
        editor.Expand();
        ExpectEndpoints(20, 40, 220, 140, 400);
        editor.ExpectPosition(400, 200, 120, 90);
        ExpectCount(0);

        // UIA ValuePattern updates the text without a focus change. Both the live
        // preview and the subsequently serialized action must reflect every field.
        editor.Edit("DragStartX", 40);
        editor.Edit("DragStartY", 60);
        editor.Edit("DragEndX", 360);
        editor.Edit("DragEndY", 300);
        editor.Edit("DragDuration", 800);
        editor.Scrub(800, 0, 40, 60);
        editor.Scrub(800, 800, 360, 300);
        editor.Scrub(800, 400, 200, 180);
        Pass("explicit drag endpoint and duration bindings updated the slider and current X/Y before Save");

        Set(600, 280, 100, 1);
        Set(200, 90, 190, 2);
        Set(200, 140, 220, 2);
        Set(400, 300, 280, 3);
        editor.Invoke("RemovePoint");
        ExpectCount(2);
        editor.ExpectEnabled("RemovePoint", false);
        editor.ExpectPosition(800, 400, 210, 160);
        editor.Scrub(800, 200, 140, 220);
        editor.ExpectEnabled("RemovePoint", true);
        editor.Scrub(800, 600, 280, 100);
        Pass("added points out of order, replaced an existing time, removed a temporary point and rechecked interpolation");

        editor.Edit("PointTime", 800);
        editor.Invoke("SetPointButton");
        editor.ExpectText("ValidationText", L("Choose a time between button down and button up.",
            "Chọn mốc sau khi nhấn và trước khi thả chuột."));
        ExpectCount(2);
        editor.Scrub(800, 400, 210, 160); // Discard the invalid draft without invoking Save or focusing anything.
        editor.Edit("DragDuration", 600);
        editor.ExpectEnabled("DragScrub", false);
        editor.ExpectText("DragPreviewIssue", L("The last point is at 600 ms. Increase the duration or move that point earlier.",
            "Điểm cuối nằm ở 600 ms. Hãy tăng thời lượng hoặc dời điểm đó về trước."));
        editor.Edit("DragDuration", 800);
        editor.ExpectEnabled("DragScrub", true);
        editor.ExpectPosition(800, 400, 210, 160);
        ExpectCount(2);
        ExpectEndpoints(40, 60, 360, 300, 800);
        Pass("rejected a point at button-up, disabled an invalid duration and recovered both valid points");

        editor.Invoke("SaveButton");
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", saved);
        ui.Invoke("UndoButton");
        ui.ExpectValue("ScriptBox", initial);
        ui.Invoke("RedoButton");
        ui.ExpectValue("ScriptBox", saved);
        Pass("action Save serialized exactly two DRAG_POINT lines at 200 then 600 ms and one edited DRAG");

        ui.Select("VisualTab");
        editor = ui.OpenCurveEditor();
        editor.Expand();
        ExpectEndpoints(40, 60, 360, 300, 800);
        ExpectCount(2);
        editor.ExpectPosition(800, 400, 210, 160);
        editor.Edit("DragStartX", 125);
        Set(400, 130, 210, 3);
        editor.Invoke("CancelButton");
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", saved);
        ui.Select("VisualTab");
        ui.ExpectName("ProjectTitleText", project + " *");
        ui.ExpectName("TargetNameText", Fixture.Title);
        ui.ExpectValue("ScheduleField", "4");

        void ExpectEndpoints(int x1, int y1, int x2, int y2, int duration)
        {
            editor.ExpectValue("DragStartX", x1);
            editor.ExpectValue("DragStartY", y1);
            editor.ExpectValue("DragEndX", x2);
            editor.ExpectValue("DragEndY", y2);
            editor.ExpectValue("DragDuration", duration);
        }

        void ExpectCount(int count) => editor.ExpectText("DragPreviewCaption", count == 0
            ? L("Straight line", "Đường thẳng")
            : L($"{count} intermediate {(count == 1 ? "point" : "points")}", $"{count} điểm giữa"));

        void Set(int time, int x, int y, int count)
        {
            editor.Edit("PointTime", time);
            editor.Edit("PointX", x);
            editor.Edit("PointY", y);
            editor.Invoke("SetPointButton");
            ExpectCount(count);
            editor.ExpectPosition(800, time, x, y);
            editor.ExpectEnabled("RemovePoint", true);
        }
    }
}
