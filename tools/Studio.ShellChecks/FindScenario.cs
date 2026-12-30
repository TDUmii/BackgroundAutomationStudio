using System.Windows.Automation;

namespace Studio.ShellChecks;

internal static class FindFixture
{
    internal static string Note(string project) => "Đích cuối " + project;
    internal static string Marked(string project) =>
        Fixture.FixedPoint.Replace("\nCLICK ", $"\n# NOTE {Note(project)}\nCLICK ", StringComparison.Ordinal);

    internal static bool MatchesHit(string? text, int position, int total, int row) =>
        text != null && string.Concat(text.Where(ch => !char.IsWhiteSpace(ch))) ==
            FormattableString.Invariant($"{position}/{total}·#{row}");

    internal static bool SelectedExactly(IReadOnlyList<bool> selected, int count, int row)
    {
        if (selected.Count != count || row < 1 || row > count) return false;
        for (var i = 0; i < count; i++)
            if (selected[i] != (i == row - 1)) return false;
        return true;
    }
}

internal sealed partial class PreviewUi
{
    internal void ExpectFindBar(bool visible)
    {
        Until(visible ? "the Find box visible" : "the Find box hidden", () =>
        {
            if (Find("FindBox") is not { } box) return !visible;
            var info = box.Current;
            return visible == (!info.IsOffscreen && !info.BoundingRectangle.IsEmpty &&
                info.BoundingRectangle.Width > 0 && info.BoundingRectangle.Height > 0);
        }, "FindBox");
    }

    // Read SelectionItemPattern only. The finder itself must select the correct row.
    internal void ExpectFindRow(int count, int row, string? marker = null)
    {
        if (!_find || _cleanOnly) throw new InvalidOperationException("Find checks were not requested.");
        GuardDocument();
        Until($"only workflow row {row}/{count} selected" + (marker == null ? "" : " with its fixture note"), () =>
        {
            var list = Find("WorkflowList");
            if (list == null || list.Current.ControlType != ControlType.List) return false;
            var rows = list.FindAll(TreeScope.Children, new AndCondition(_owned,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));
            if (rows.Count != count) return false;
            var selected = new bool[count];
            for (var i = 0; i < count; i++)
            {
                if (rows[i].Current.ProcessId != _child.Id)
                    throw new InvalidOperationException("A workflow row changed owner.");
                if (!rows[i].TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)) return false;
                selected[i] = ((SelectionItemPattern)pattern).Current.IsSelected;
            }
            if (!FindFixture.SelectedExactly(selected, count, row)) return false;
            var matched = rows[row - 1];
            if (matched.Current.IsOffscreen || matched.Current.BoundingRectangle.IsEmpty) return false;
            return marker == null || matched.FindAll(TreeScope.Descendants, new AndCondition(_owned,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NoteText"),
                new PropertyCondition(AutomationElement.NameProperty, marker))).Count == 1;
        }, "WorkflowList");
    }
}

internal sealed partial class Scenario
{
    private static void OpenFind(PreviewUi ui)
    {
        ui.ExpectFindBar(false);
        ui.ExpectEnabled("FindButton", true);
        ui.Invoke("FindButton");
        ui.ExpectFindBar(true);
        ui.ExpectValue("FindBox", "");
        ui.ExpectEnabled("FindNextButton", false);
        ui.ExpectEnabled("FindPreviousButton", false);
        ui.ExpectEnabled("CloseFindButton", true);
    }

    private static void CloseFind(PreviewUi ui)
    {
        ui.Invoke("CloseFindButton");
        ui.ExpectFindBar(false);
    }

    private static void MoveFind(PreviewUi ui, int count, int row, int position = 1, int total = 1,
        bool previous = false, string? marker = null)
    {
        var button = previous ? "FindPreviousButton" : "FindNextButton";
        ui.ExpectEnabled(button, true);
        ui.Invoke(button);
        ui.Until($"Find result {position}/{total} on row {row}", () =>
            FindFixture.MatchesHit(ui.Name("FindStatusText"), position, total, row), "FindStatusText");
        ui.ExpectFindRow(count, row, marker);
    }

    private void CheckCleanFind(PreviewUi ui)
    {
        OpenFind(ui);
        ui.Edit("FindBox", "#2");
        MoveFind(ui, 2, 2);
        string[] fields = ["FindBox", "FindNextButton", "FindPreviousButton", "CloseFindButton"];
        Expectations.CheckLayout(ui.WindowBounds, ui.Scale, fields.ToDictionary(id => id, ui.ControlBounds));
        ui.Edit("FindBox", "cho"); // Both visible rows are WAIT, in either UI language.
        MoveFind(ui, 2, 1, 1, 2);
        MoveFind(ui, 2, 2, 2, 2, previous: true);
        Pass("find #2 selected the second row and both directions wrapped across two WAIT rows");

        ui.Edit("FindBox", "absent-" + project);
        ui.ExpectName("FindStatusText", L("No matches", "Không tìm thấy"));
        ui.ExpectEnabled("FindNextButton", false);
        ui.ExpectEnabled("FindPreviousButton", false);
        ui.ExpectFindRow(2, 2);
        CloseFind(ui);
        OpenFind(ui);
        ui.ExpectFindRow(2, 2);
        CloseFind(ui);
        ui.ExpectEnabled("UndoButton", false);
        ui.ExpectEnabled("RedoButton", false);
        ui.ExpectName("ProjectTitleText", project);
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", Fixture.Original);
        ui.Select("VisualTab");
        ui.ExpectRows(2);
        ui.ExpectValue("ScheduleField", "3");
        Pass("find miss retained selection, reopening cleared the query, clean document and empty history preserved");
    }

    private void CheckEditedFind(PreviewUi ui)
    {
        var script = FindFixture.Marked(project);
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", Fixture.FixedPoint);
        ui.Edit("ScriptBox", script);
        ui.ExpectEnabled("CheckButton", true);
        ui.Select("VisualTab");
        ui.ExpectRows(3);
        ui.ExpectName("ProjectTitleText", project + " *");
        OpenFind(ui);
        ui.Edit("FindBox", "dich cuoi");
        MoveFind(ui, 3, 3, marker: FindFixture.Note(project));
        ui.Edit("FindBox", "#2");
        MoveFind(ui, 3, 2);
        ui.Edit("FindBox", "#0");
        ui.ExpectName("FindStatusText", L("Use #1–#3", "Nhập #1–#3"));
        ui.ExpectEnabled("FindNextButton", false);
        ui.ExpectEnabled("FindPreviousButton", false);
        ui.ExpectFindRow(3, 2);
        CloseFind(ui);
        Pass("find matched an accented Vietnamese note using plain letters and rejected #0 without changing selection");

        // One Undo must remove exactly our marker, even after repeated navigation.
        // Leave the same three-row fixture expected by the optional curve scenario.
        ui.ExpectName("ProjectTitleText", project + " *");
        ui.ExpectEnabled("UndoButton", true);
        ui.ExpectEnabled("RedoButton", false);
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", script);
        ui.Invoke("UndoButton");
        ui.ExpectValue("ScriptBox", Fixture.FixedPoint);
        ui.Invoke("RedoButton");
        ui.ExpectValue("ScriptBox", script);
        ui.Invoke("UndoButton");
        ui.ExpectValue("ScriptBox", Fixture.FixedPoint);
        ui.Select("VisualTab");
        ui.ExpectRows(3);
        ui.ExpectName("ProjectTitleText", project + " *");
        ui.ExpectName("TargetNameText", Fixture.Title);
        ui.ExpectValue("ScheduleField", "4");
    }
}
