namespace Studio.ShellChecks;

internal sealed partial class Scenario
{
    // Exercise the live, isolated preview. No result is invoked, so no action dialog or input is possible.
    private void CheckChooser(PreviewUi ui)
    {
        ui.ExpectName("GuideButton", L("Quick guide", "Hướng dẫn nhanh"));
        ui.ExpectName("ModeJumpButton", L("Go to input mode", "Đến phần chọn chế độ"));
        ui.ExpectWaitLabels(language == "vi");
        ui.ExpectName("LanguageButton", L("Chuyển sang tiếng Việt", "Switch to English"));
        ui.Invoke("LanguageButton");
        ui.ExpectName("HotkeyButton", L("Đang xem trước", "Preview only"));
        ui.ExpectName("AddActionButton", L("Thêm thao tác", "Add action"));
        ui.ExpectWaitLabels(language != "vi");
        ui.Invoke("LanguageButton");
        ui.ExpectName("HotkeyButton", L("Preview only", "Đang xem trước"));
        ui.ExpectName("ProjectTitleText", project);
        ui.ExpectEnabled("UndoButton", false);

        ui.Invoke("AddActionButton");
        ui.ExpectEnabled("ActionSearchField", true);
        ui.ExpectEnabled("AddActionButton", false);
        ui.ExpectEnabled("LanguageButton", false);
        ui.ExpectEnabled("GuideButton", false);
        ui.ExpectEnabled("ModeJumpButton", false);
        ui.ExpectName("ActionMatchCount", L("15 actions", "15 thao tác"));
        ui.ExpectName("Choice_KeyHold", L("Hold key", "Giữ phím"));
        ui.Edit("ActionSearchField", "giu phim");
        ui.ExpectName("ActionMatchCount", L("1 action", "1 thao tác"));
        ui.ExpectName("Choice_KeyHold", L("Hold key", "Giữ phím"));
        ui.Invoke("ClearActionSearch");
        ui.ExpectValue("ActionSearchField", "");
        ui.ExpectName("ActionMatchCount", L("15 actions", "15 thao tác"));
        ui.Edit("ActionSearchField", "WAIT_COLOR");
        ui.ExpectName("ActionMatchCount", L("1 action", "1 thao tác"));
        ui.ExpectName("Choice_WaitForColor", L("Wait for color", "Chờ màu"));
        ui.Edit("ActionSearchField", "no-such-action-97");
        ui.ExpectName("ActionMatchCount", L("0 actions", "0 thao tác"));
        ui.Invoke("ResetActionFilter");
        ui.ExpectValue("ActionSearchField", "");
        ui.ExpectName("ActionMatchCount", L("15 actions", "15 thao tác"));
        ui.Invoke("DismissActionPicker");
        ui.ExpectEnabled("AddActionButton", true);
        ui.ExpectEnabled("GuideButton", true);
        ui.ExpectEnabled("ModeJumpButton", true);
        ui.ExpectWaitLabels(language == "vi");
        ui.ExpectName("ProjectTitleText", project);
        ui.ExpectEnabled("UndoButton", false);
        ui.ExpectRows(2);
        ui.ExpectValue("ScheduleField", "3");
        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", Fixture.Original);
        ui.Select("VisualTab");
        Pass("accessible row names, language switch, bilingual action lookup, no-result recovery and dismiss preserved the project");
    }
}
