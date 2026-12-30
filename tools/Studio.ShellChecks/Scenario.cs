using System.Diagnostics;
using System.Windows;

namespace Studio.ShellChecks;

internal static class Expectations
{
    internal static bool ValidSummary(string? text, string language, int count)
    {
        if (text == null) return false;
        return language == "vi"
            ? text.StartsWith($"{count} bước đang bật.", StringComparison.Ordinal) &&
              text.Contains("Chưa kiểm tra được tọa độ thực", StringComparison.Ordinal) &&
              text.EndsWith("Chưa gửi thao tác.", StringComparison.Ordinal)
            : text.StartsWith($"{count} enabled steps.", StringComparison.Ordinal) &&
              text.Contains("Live coordinates remain unchecked", StringComparison.Ordinal) &&
              text.EndsWith("No input sent.", StringComparison.Ordinal);
    }

    internal static void CheckLayout(Rect window, double scale, IReadOnlyDictionary<string, Rect> controls)
    {
        if (window.IsEmpty || !double.IsFinite(scale) || scale <= 0 || controls.Count == 0)
            throw new InvalidOperationException("Missing preview geometry.");
        foreach (var (name, bounds) in controls)
        {
            if (bounds.IsEmpty || !double.IsFinite(bounds.Width + bounds.Height + bounds.X + bounds.Y) ||
                bounds.Width < 20 * scale || bounds.Height < 14 * scale ||
                bounds.Left < window.Left - 2 || bounds.Right > window.Right + 2 ||
                bounds.Top < window.Top - 2 || bounds.Bottom > window.Bottom + 2)
                throw new InvalidOperationException($"Clipped or empty control {name} ({bounds}), window={window}.");
        }
        var entries = controls.ToArray();
        for (var i = 0; i < entries.Length; i++)
        for (var j = i + 1; j < entries.Length; j++)
        {
            var common = Rect.Intersect(entries[i].Value, entries[j].Value);
            if (common.Width > 3 * scale && common.Height > 3 * scale)
                throw new InvalidOperationException($"Controls {entries[i].Key} and {entries[j].Key} overlap by {common.Size}.");
        }
    }
}

internal sealed partial class Scenario(Process child, string project, string language, CancellationToken token)
{
    private string L(string en, string vi) => language == "vi" ? vi : en;
    private void Pass(string message) => Console.WriteLine($"PASS {language} {message}");

    internal void Run(bool cleanOnly, bool curve, bool find, bool chooser)
    {
        var ui = new PreviewUi(child, project, cleanOnly, token, curve, find, chooser);
        ui.ExpectName("HotkeyButton", L("Preview only", "Đang xem trước"));
        ui.ExpectName("ProjectTitleText", project);
        ui.ExpectName("TargetNameText", Fixture.Title);
        ui.ExpectName("SteamButton", L("Steam library", "Thư viện Steam"));
        ui.ExpectName("RunButton", L("Run workflow", "Chạy quy trình"));
        ui.ExpectName("RecordButton", L("Record", "Ghi"));
        ui.ExpectName("CheckButton", L("Check workflow", "Kiểm tra"));
        ui.ExpectName("AddActionButton", L("Add action", "Thêm thao tác"));
        ui.ExpectName("ScriptTab", L("Script", "Mã lệnh"));
        ui.ExpectName("LogTab", L("Run log", "Nhật ký chạy"));
        VerifyIdle();
        ui.ExpectRows(2);
        ui.ExpectEnabled("UndoButton", false);
        ui.ExpectEnabled("RedoButton", false);
        Pass("loaded clean Steam profile, two steps, editing available, external actions disabled");
        if (cleanOnly)
        {
            ui.ExpectName("ProjectTitleText", project);
            ui.Invoke("CloseButton");
            return;
        }

        var original = ui.Size;
        var scale = ui.Scale;
        Layout("initial");
        var compact = (Width: Math.Min(original.Width, (int)Math.Round(956 * scale)),
            Height: Math.Min(original.Height, (int)Math.Round(616 * scale)));
        if (compact != original)
        {
            ui.Resize(compact.Width, compact.Height);
            Layout("compact");
            ui.Resize(original.Width, original.Height);
            Layout("restored");
        }
        else Console.WriteLine($"NOTE {language} already at compact size, no smaller viewport tested");

        if (chooser)
        {
            var small = (Width: Math.Min(original.Width, (int)Math.Round(816 * scale)),
                Height: Math.Min(original.Height, (int)Math.Round(476 * scale)));
            if (small != original) ui.Resize(small.Width, small.Height);
            Layout("small");
            if (small != original) ui.Resize(original.Width, original.Height);
            CheckChooser(ui);
        }

        ui.Invoke("BlocksButton");
        ui.ExpectName("BlocksButton", L("Hide blocks", "Ẩn bảng khối"));
        ui.Invoke("BlocksButton");
        ui.ExpectName("BlocksButton", L("Show blocks", "Mở bảng khối"));
        CheckValid(2);
        ui.Select("LogTab");
        ui.Select("VisualTab");
        ui.ExpectName("ProjectTitleText", project);
        Pass("palette, Check, log and visual tabs preserved clean state");
        if (find) CheckCleanFind(ui);

        ui.ExpectValue("ScheduleField", "3");
        ui.Edit("ScheduleField", "0");
        ui.ExpectEnabled("CheckButton", false);
        ui.ExpectName("ProjectTitleText", project + " *");
        ui.Edit("ScheduleField", "4");
        VerifyIdle();
        Pass("invalid schedule blocked Check, correction restored it and kept the dirty marker");

        ui.Select("ScriptTab");
        ui.ExpectValue("ScriptBox", Fixture.Original);
        ui.Edit("ScriptBox", Fixture.Added);
        ui.ExpectEnabled("UndoButton", true);
        ui.Invoke("UndoButton");
        ui.ExpectValue("ScriptBox", Fixture.Original);
        ui.ExpectEnabled("RedoButton", true);
        ui.Invoke("RedoButton");
        ui.ExpectValue("ScriptBox", Fixture.Added);
        Pass("added a step in the script, undo and redo restored the exact workflow");

        ui.Edit("ScriptBox", Fixture.BadScript);
        ui.ExpectEnabled("CheckButton", false);
        ui.ExpectEnabled("AddActionButton", false);
        ui.ExpectEnabled("RestoreScriptButton", true);
        ui.Invoke("RestoreScriptButton");
        ui.ExpectValue("ScriptBox", Fixture.Added);
        VerifyIdle();
        Pass("invalid syntax blocked Check and restored the last valid script");

        // Both inputs parse. Only the latter is inside the 800x450 reference client.
        ui.Edit("ScriptBox", Fixture.BadPoint);
        ui.ExpectEnabled("CheckButton", true);
        ui.Invoke("CheckButton");
        ui.Until("a localized preflight error at step 3", () =>
            ui.Name("RunSummaryText")?.StartsWith(L("Step 3 - ", "Bước 3 - "), StringComparison.Ordinal) == true);
        ui.Edit("ScriptBox", Fixture.FixedPoint);
        CheckValid(3);
        ui.Select("VisualTab");
        ui.ExpectRows(3);
        ui.ExpectName("ProjectTitleText", project + " *");
        ui.ExpectName("TargetNameText", Fixture.Title);
        ui.ExpectValue("ScheduleField", "4");
        VerifyIdle();
        Pass("invalid edge rejected, final edge accepted, three rows and original Steam target retained");
        if (find)
        {
            CheckEditedFind(ui);
            VerifyIdle();
            CheckValid(3);
            Pass("find preserved selection, script, undo history, unsaved state and preview interlocks");
        }
        if (curve)
        {
            CheckCurve(ui);
            CheckValid(1);
            ui.ExpectRows(1);
            Pass("curve survived action save, undo, redo, cancel and offline preflight without sending input");
        }

        void VerifyIdle()
        {
            foreach (string id in new[] { "SteamButton", "SelectWindowButton", "RunButton", "RecordButton" })
                ui.ExpectEnabled(id, false);
            foreach (string id in new[] { "CheckButton", "AddActionButton", "CloseButton" })
                ui.ExpectEnabled(id, true);
        }

        void CheckValid(int steps)
        {
            ui.ExpectEnabled("CheckButton", true);
            ui.Invoke("CheckButton");
            ui.Until($"a localized {steps}-step Check result with no input and unverified live bounds", () =>
                Expectations.ValidSummary(ui.Name("RunSummaryText"), language, steps));
            VerifyIdle();
        }

        void Layout(string phase)
        {
            string[] names = ["SteamButton", "SelectWindowButton", "RunButton", "RecordButton", "CheckButton",
                "AddActionButton", "UndoButton", "RedoButton", "VisualTab", "ScriptTab", "LogTab", "CloseButton"];
            if (chooser) names = [.. names, "GuideButton", "ModeJumpButton", "LanguageButton", "SettingsButton"];
            var window = ui.WindowBounds;
            var boxes = names.ToDictionary(id => id, ui.ControlBounds);
            Expectations.CheckLayout(window, scale, boxes);
            Pass($"layout {phase} {window.Width:0}x{window.Height:0} scale={scale:0.##}, {boxes.Count} controls");
        }
    }
}
