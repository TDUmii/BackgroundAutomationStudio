using System.Globalization;
using System.Windows.Automation;

namespace Studio.ShellChecks;

internal sealed partial class PreviewUi
{
    private const uint GwOwner = 4, GwEnabledPopup = 6;

    // Resolve the one synthetic row by its per-process marker. Never select a row
    // in an arbitrary workflow, even if the main preview still looks familiar.
    private SelectionItemPattern CurveRow()
    {
        if (!Scope.Allows(Operation.SelectStep, "WorkflowList", _cleanOnly, _curve))
            throw new InvalidOperationException("Curve checks were not requested.");
        GuardDocument();
        if (Name("ProjectTitleText") != _project + " *" ||
            Find("ScheduleField")?.GetCurrentPattern(ValuePattern.Pattern) is not ValuePattern schedule ||
            schedule.Current.Value != "4")
            throw new InvalidOperationException("The preview document changed during the curve check.");
        var list = Require("WorkflowList");
        var rows = list.FindAll(TreeScope.Children, new AndCondition(_owned,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));
        if (list.Current.ControlType != ControlType.List || rows.Count != 1 ||
            rows[0].Current.ProcessId != _child.Id ||
            rows[0].GetCurrentPattern(SelectionItemPattern.Pattern) is not SelectionItemPattern selection)
            throw new InvalidOperationException("Expected exactly one selectable preview row.");
        var markers = rows[0].FindAll(TreeScope.Descendants, new AndCondition(_owned,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "NoteText"),
            new PropertyCondition(AutomationElement.NameProperty, CurveFixture.Note(_project))));
        if (markers.Count != 1) throw new InvalidOperationException("The curve fixture marker changed.");
        return selection;
    }

    internal CurveEditor OpenCurveEditor()
    {
        ExpectRows(1);
        ExpectName("NoteText", CurveFixture.Note(_project));
        var row = CurveRow();
        RequireUnblockedOwner();
        if (!row.Current.IsSelected) row.Select();
        Until("the sole curve row selected", () => row.Current.IsSelected);
        ExpectEnabled("EditStepButton", true);

        // Some Invoke providers return only when ShowDialog completes. Keep the
        // trigger on a separate MTA worker and bound both workers by the same token.
        var armed = 0;
        var opening = Task.Run(() =>
        {
            var edit = GetCommand<InvokePattern>(Operation.Invoke, "EditStepButton", ControlType.Button, InvokePattern.Pattern);
            if (!CurveRow().Current.IsSelected) throw new InvalidOperationException("Selection changed before editing.");
            RequireUnblockedOwner();
            Volatile.Write(ref armed, 1);
            edit.Invoke();
        }, _token);
        CurveEditor? editor = null;
        Until("the preview's owned ActionEditorDialog", () =>
        {
            if (opening.IsCompleted) opening.GetAwaiter().GetResult();
            if (Volatile.Read(ref armed) == 0) return false;
            var popup = Native.GetWindow(_hwnd, GwEnabledPopup);
            if (popup == IntPtr.Zero || popup == _hwnd) return false;
            CheckPopupOwner(popup);
            if (Native.IsWindowEnabled(_hwnd) || !Native.IsWindowVisible(popup) || !Native.IsWindowEnabled(popup))
                return false;
            var root = AutomationElement.FromHandle(popup);
            if (root == null) return false;
            editor = new CurveEditor(this, popup, root, opening);
            editor.Guard();
            return true;
        });
        return editor!;

        void RequireUnblockedOwner()
        {
            Guard();
            var existing = Native.GetWindow(_hwnd, GwEnabledPopup);
            if (!Native.IsWindowEnabled(_hwnd) || existing != IntPtr.Zero && existing != _hwnd)
                throw new InvalidOperationException("An unexpected popup blocked the preview before editing.");
        }
    }

    // Verify native provenance before constructing a UIA peer. Never enumerate
    // desktop windows or consult the current foreground window.
    private void CheckPopupOwner(IntPtr popup)
    {
        Guard();
        if (!_curve || _cleanOnly || popup == IntPtr.Zero || popup == _hwnd ||
            Owner(popup) != _child.Id || Native.GetWindow(popup, GwOwner) != _hwnd ||
            Native.GetWindow(_hwnd, GwEnabledPopup) != popup)
            throw new InvalidOperationException("Unexpected popup. No dialog command was sent.");
    }

    internal sealed class CurveEditor(PreviewUi preview, IntPtr hwnd, AutomationElement root, Task opening)
    {
        internal void Guard()
        {
            if (opening.IsCompleted) opening.GetAwaiter().GetResult();
            preview.CheckPopupOwner(hwnd);
            if (Native.IsWindowEnabled(preview._hwnd) || !Native.IsWindowVisible(hwnd) || !Native.IsWindowEnabled(hwnd))
                throw new InvalidOperationException("The expected modal editor is no longer available.");
            var info = root.Current;
            if (info.ControlType != ControlType.Window ||
                !root.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern) || pattern is not WindowPattern window ||
                !Scope.OwnsEditor(preview._child.Id, preview._hwnd, hwnd, Native.GetWindow(hwnd, GwOwner), Owner(hwnd),
                    info.ProcessId, new IntPtr(info.NativeWindowHandle), info.AutomationId, window.Current.IsModal))
                throw new InvalidOperationException("Unexpected modal peer. Refusing to edit or dismiss it.");
        }

        private AutomationElement? Find(string id)
        {
            Guard();
            var matches = root.FindAll(TreeScope.Descendants, new AndCondition(preview._owned,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id)));
            if (matches.Count == 0) return null;
            if (matches.Count != 1 || matches[0].Current.ProcessId != preview._child.Id)
                throw new InvalidOperationException($"Ambiguous curve editor control {id}.");
            return matches[0];
        }

        private T Command<T>(Operation operation, string id, ControlType type, AutomationPattern pattern) where T : class
        {
            if (!Scope.AllowsEditor(operation, id, preview._cleanOnly, preview._curve))
                throw new InvalidOperationException($"Blocked editor {operation} on {id}.");
            if (!preview.CurveRow().Current.IsSelected) throw new InvalidOperationException("The selected curve changed.");
            AutomationElement? control = null;
            preview.Until($"curve editor control {id} enabled", () => (control = Find(id))?.Current.IsEnabled == true);
            var info = control!.Current;
            if (info.AutomationId != id || info.ControlType != type || info.ProcessId != preview._child.Id ||
                !control.TryGetCurrentPattern(pattern, out var provider) || provider is not T command)
                throw new InvalidOperationException($"Expected editor {id} with {pattern.ProgrammaticName}.");
            Guard();
            if (control.Current.ProcessId != preview._child.Id || !control.Current.IsEnabled)
                throw new InvalidOperationException($"The editor control {id} changed before dispatch.");
            return command;
        }

        internal void ExpectText(string id, string expected) =>
            preview.Until($"{id} text '{expected}'", () => Find(id)?.Current.Name == expected);

        internal void ExpectEnabled(string id, bool expected) =>
            preview.Until($"{id} enabled={expected}", () => Find(id)?.Current.IsEnabled == expected);

        internal void ExpectValue(string id, int expected) =>
            preview.Until($"{id} value {expected}", () =>
                Find(id)?.GetCurrentPattern(ValuePattern.Pattern) is ValuePattern value &&
                value.Current.Value == expected.ToString(CultureInfo.InvariantCulture));

        internal void Edit(string id, int value)
        {
            var field = Command<ValuePattern>(Operation.Edit, id, ControlType.Edit, ValuePattern.Pattern);
            if (field.Current.IsReadOnly) throw new InvalidOperationException($"{id} is read-only.");
            field.SetValue(value.ToString(CultureInfo.InvariantCulture));
            ExpectValue(id, value);
        }

        internal void Expand()
        {
            var expander = Command<ExpandCollapsePattern>(Operation.Expand, "PointEditor", ControlType.Group, ExpandCollapsePattern.Pattern);
            if (expander.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expander.Expand();
            preview.Until("the point editor expanded", () => expander.Current.ExpandCollapseState == ExpandCollapseState.Expanded);
        }

        internal void ExpectPosition(int duration, int time, int x, int y)
        {
            preview.Until($"drag position at {time}/{duration} ms, X={x} Y={y}", () =>
                Find("DragScrub")?.GetCurrentPattern(RangeValuePattern.Pattern) is RangeValuePattern slider &&
                slider.Current.Minimum == 0 && slider.Current.Maximum == duration && slider.Current.Value == time &&
                CurveFixture.MatchesReadout(Find("DragPreviewReadout")?.Current.Name, time, x, y));
            ExpectValue("PointTime", time);
            ExpectValue("PointX", x);
            ExpectValue("PointY", y);
        }

        internal void Scrub(int duration, int time, int x, int y)
        {
            var slider = Command<RangeValuePattern>(Operation.Scrub, "DragScrub", ControlType.Slider, RangeValuePattern.Pattern);
            preview.Until($"slider duration {duration} ms", () => slider.Current.Maximum == duration);
            if (slider.Current.IsReadOnly || slider.Current.Minimum != 0 || time < 0 || time > duration)
                throw new InvalidOperationException("Unexpected curve slider range.");
            Guard();
            slider.SetValue(time);
            ExpectPosition(duration, time, x, y);
        }

        internal void Invoke(string id)
        {
            var command = Command<InvokePattern>(Operation.Invoke, id, ControlType.Button, InvokePattern.Pattern);
            command.Invoke();
            if (id is not ("SaveButton" or "CancelButton")) return;
            preview.Until($"the action editor closed after {id}", () =>
            {
                var popup = Native.GetWindow(preview._hwnd, GwEnabledPopup);
                if (popup == hwnd) return false;
                if (popup != IntPtr.Zero && popup != preview._hwnd)
                    throw new InvalidOperationException("Unexpected replacement dialog. No action taken.");
                return Native.IsWindowEnabled(preview._hwnd) && opening.IsCompleted;
            });
            opening.GetAwaiter().GetResult();
            preview.GuardDocument();
        }
    }
}
