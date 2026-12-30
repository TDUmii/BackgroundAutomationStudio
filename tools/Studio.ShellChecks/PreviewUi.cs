using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace Studio.ShellChecks;

internal enum Operation { Invoke, Select, Edit, SelectStep, Expand, Scrub }

internal static class Scope
{
    internal static bool Owns(int launched, int native, int provider, string automationId) =>
        launched > 0 && native == launched && provider == launched && automationId == "StudioPreview";

    internal static bool Allows(Operation operation, string id, bool cleanOnly, bool curve = false, bool find = false, bool chooser = false) => (operation, id) switch
    {
        (Operation.Invoke, "CloseButton") => cleanOnly,
        (Operation.Invoke, "CheckButton" or "UndoButton" or "RedoButton" or "BlocksButton" or "RestoreScriptButton") => !cleanOnly,
        (Operation.Select, "VisualTab" or "ScriptTab" or "LogTab") => !cleanOnly,
        (Operation.Edit, "ScriptBox" or "ScheduleField") => !cleanOnly,
        (Operation.Edit, "FindBox") or (Operation.Invoke, "FindButton" or "FindNextButton" or "FindPreviousButton" or "CloseFindButton")
            => find && !cleanOnly,
        (Operation.Edit, "ActionSearchField") or
            (Operation.Invoke, "AddActionButton" or "DismissActionPicker" or "ClearActionSearch" or "ResetActionFilter" or "LanguageButton")
            => chooser && !cleanOnly,
        (Operation.SelectStep, "WorkflowList") or (Operation.Invoke, "EditStepButton") => curve && !cleanOnly,
        _ => false
    };

    // Even a command with the same ID (especially SaveButton) on the main window is forbidden.
    internal static bool AllowsEditor(Operation operation, string id, bool cleanOnly, bool curve) =>
        curve && !cleanOnly && (operation, id) switch
        {
            (Operation.Edit, "DragStartX" or "DragStartY" or "DragEndX" or "DragEndY" or "DragDuration"
                or "PointTime" or "PointX" or "PointY") => true,
            (Operation.Invoke, "SetPointButton" or "RemovePoint" or "SaveButton" or "CancelButton") => true,
            (Operation.Expand, "PointEditor") or (Operation.Scrub, "DragScrub") => true,
            _ => false
        };

    internal static bool OwnsEditor(int launched, IntPtr preview, IntPtr popup, IntPtr owner, int native,
        int provider, IntPtr providerWindow, string id, bool modal) =>
        launched > 0 && native == launched && provider == launched && preview != IntPtr.Zero &&
        popup != IntPtr.Zero && popup != preview && owner == preview && providerWindow == popup &&
        id == "ActionEditorDialog" && modal;
}

/// <summary>All automation starts at the retained child's HWND. No desktop tree or focus lookup.</summary>
internal sealed partial class PreviewUi
{
    private readonly Process _child;
    private readonly CancellationToken _token;
    private readonly bool _cleanOnly;
    private readonly bool _curve;
    private readonly bool _find;
    private readonly bool _chooser;
    private readonly string _project;
    private readonly IntPtr _hwnd;
    private readonly AutomationElement _root;
    private readonly PropertyCondition _owned;

    internal PreviewUi(Process child, string project, bool cleanOnly, CancellationToken token, bool curve, bool find, bool chooser)
    {
        _child = child;
        _project = project;
        _cleanOnly = cleanOnly;
        _curve = curve;
        _find = find;
        _chooser = chooser;
        _token = token;
        _owned = new PropertyCondition(AutomationElement.ProcessIdProperty, child.Id);
        var wait = Stopwatch.StartNew();
        while (true)
        {
            CheckRunning();
            child.Refresh();
            var handle = child.MainWindowHandle;
            if (handle != IntPtr.Zero && Owner(handle) == child.Id)
            {
                try
                {
                    var window = AutomationElement.FromHandle(handle);
                    var info = window.Current;
                    if (Scope.Owns(child.Id, Owner(handle), info.ProcessId, info.AutomationId) &&
                        info.ControlType == ControlType.Window && new IntPtr(info.NativeWindowHandle) == handle)
                    {
                        _hwnd = handle;
                        _root = window;
                        Guard();
                        return;
                    }
                }
                catch (ElementNotAvailableException) { /* The WPF peer is still initializing. */ }
            }
            if (wait.Elapsed > TimeSpan.FromSeconds(40))
                throw new TimeoutException("No StudioPreview root was exposed by the launched PID. No commands sent.");
            Pause();
        }
    }

    private void Pause()
    {
        _token.WaitHandle.WaitOne(65);
        _token.ThrowIfCancellationRequested();
    }

    private static int Owner(IntPtr handle)
    {
        Native.GetWindowThreadProcessId(handle, out var pid);
        return pid;
    }

    private void CheckRunning()
    {
        _token.ThrowIfCancellationRequested();
        if (_child.HasExited) throw new InvalidOperationException($"Studio exited unexpectedly with code {_child.ExitCode}.");
    }

    private void Guard()
    {
        CheckRunning();
        if (Owner(_hwnd) != _child.Id) throw new InvalidOperationException("The preview HWND changed owner.");
        var info = _root.Current;
        if (!Scope.Owns(_child.Id, Owner(_hwnd), info.ProcessId, info.AutomationId) ||
            new IntPtr(info.NativeWindowHandle) != _hwnd || !Native.IsWindowVisible(_hwnd))
            throw new InvalidOperationException("The preview was hidden or the UIA root changed.");
    }

    private AutomationElement? Find(string id)
    {
        Guard();
        var matches = _root.FindAll(TreeScope.Descendants,
            new AndCondition(_owned, new PropertyCondition(AutomationElement.AutomationIdProperty, id)));
        if (matches.Count == 0) return null;
        if (matches.Count != 1) throw new InvalidOperationException($"Ambiguous control ID {id}.");
        var element = matches[0];
        if (element.Current.ProcessId != _child.Id) throw new InvalidOperationException("UIA provider changed owner.");
        return element;
    }

    internal void Until(string expected, Func<bool> condition, string? diagnosticId = null)
    {
        var timer = Stopwatch.StartNew();
        var observations = 0;
        var unavailable = 0;
        do
        {
            Guard();
            observations++;
            try { if (condition()) return; }
            catch (ElementNotAvailableException) { unavailable++; } // A tab can replace its peer tree.
            Pause();
        }
        while (timer.Elapsed < TimeSpan.FromSeconds(8));
        var detail = string.Empty;
        if (diagnosticId != null)
        {
            var element = Find(diagnosticId);
            if (element == null) detail = " Peer not found.";
            else
            {
                var info = element.Current;
                detail = $" Peer={info.ControlType.ProgrammaticName}, enabled={info.IsEnabled}, offscreen={info.IsOffscreen}.";
                // Do not write observed text, project paths or user input into the log.
                if (info.ControlType == ControlType.Edit &&
                    element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern field)
                    detail += $" ValueLength={field.Current.Value.Length}, readOnly={field.Current.IsReadOnly}.";
            }
        }
        throw new TimeoutException($"Expected {expected}.{detail} Observations={observations}, " +
            $"unavailable={unavailable}, elapsed_ms={timer.ElapsedMilliseconds}.");
    }

    private AutomationElement Require(string id)
    {
        AutomationElement? result = null;
        Until(id, () => (result = Find(id)) != null);
        return result!;
    }

    internal void ExpectName(string id, string value)
    {
        Until($"{id} with name '{value}'", () => Find(id)?.Current.Name == value, id);
    }

    internal void ExpectEnabled(string id, bool value)
    {
        Until($"{id} enabled={value}", () => Find(id)?.Current.IsEnabled == value, id);
    }

    internal void ExpectValue(string id, string expected) =>
        Until($"{id} to match the fixture ({expected.Length} characters)", () =>
            Find(id) is { } item && item.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
            ((ValuePattern)value).Current.Value.ReplaceLineEndings("\n").TrimEnd('\n') == expected, id);

    internal void ExpectRows(int count)
    {
        Until($"{count} workflow rows", () => Find("WorkflowList") is { } list &&
            list.FindAll(TreeScope.Children, new AndCondition(_owned,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))).Count == count);
    }

    internal void ExpectWaitLabels(bool vietnamese)
    {
        GuardDocument();
        Until("both numbered wait rows and their accessible checkboxes", () =>
        {
            if (Find("WorkflowList") is not { } list) return false;
            var rows = list.FindAll(TreeScope.Children, new AndCondition(_owned,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));
            if (rows.Count != 2) return false;
            for (var i = 0; i < rows.Count; i++)
            {
                var label = vietnamese ? $"Bước {i + 1}, Chờ" : $"Step {i + 1}, Wait";
                var toggle = vietnamese ? $"Bật bước {i + 1}, Chờ" : $"Enable step {i + 1}, Wait";
                if (rows[i].Current.Name != label) return false;
                var check = rows[i].FindFirst(TreeScope.Descendants, new AndCondition(_owned,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox)));
                if (check?.Current.Name != toggle) return false;
            }
            return true;
        });
    }

    internal string? Name(string id) => Find(id)?.Current.Name;

    private T GetCommand<T>(Operation operation, string id, ControlType type, AutomationPattern pattern) where T : class
    {
        if (!Scope.Allows(operation, id, _cleanOnly, _curve, _find, _chooser)) throw new InvalidOperationException($"Blocked {operation} on {id}.");
        GuardDocument();
        var element = Require(id);
        var info = element.Current;
        if (info.ControlType != type || info.ProcessId != _child.Id || info.AutomationId != id ||
            !info.IsEnabled || !element.TryGetCurrentPattern(pattern, out var provider) || provider is not T command)
            throw new InvalidOperationException($"Expected enabled {type.ProgrammaticName} {id} supporting {pattern.ProgrammaticName}.");
        Guard();
        if (element.Current.ProcessId != _child.Id || !Native.IsWindowEnabled(_hwnd))
            throw new InvalidOperationException("The preview was blocked or its UIA provider changed owner.");
        return command;
    }

    private void GuardDocument()
    {
        var title = Name("ProjectTitleText");
        if ((title != _project && (_cleanOnly || title != _project + " *")) || Name("TargetNameText") != Fixture.Title)
            throw new InvalidOperationException("The original preview document is no longer selected.");
        foreach (var id in new[] { "RunButton", "RecordButton", "SteamButton", "SelectWindowButton" })
            if (Find(id)?.Current.IsEnabled != false)
                throw new InvalidOperationException($"Lost the preview interlock on {id}.");
    }

    internal void Invoke(string id) =>
        GetCommand<InvokePattern>(Operation.Invoke, id, ControlType.Button, InvokePattern.Pattern).Invoke();

    internal void Select(string id)
    {
        var tab = GetCommand<SelectionItemPattern>(Operation.Select, id, ControlType.TabItem, SelectionItemPattern.Pattern);
        tab.Select();
        Until($"{id} selected", () => tab.Current.IsSelected);
    }

    internal void Edit(string id, string text)
    {
        var field = GetCommand<ValuePattern>(Operation.Edit, id, ControlType.Edit, ValuePattern.Pattern);
        if (field.Current.IsReadOnly) throw new InvalidOperationException($"{id} is read-only.");
        field.SetValue(text.ReplaceLineEndings("\r\n"));
        ExpectValue(id, text);
    }

    internal Rect WindowBounds { get { Guard(); return _root.Current.BoundingRectangle; } }
    internal Rect ControlBounds(string id)
    {
        var info = Require(id).Current;
        if (info.IsOffscreen) throw new InvalidOperationException($"{id} is offscreen.");
        return info.BoundingRectangle;
    }

    internal (int Width, int Height) Size
    {
        get
        {
            Guard();
            if (!Native.GetWindowRect(_hwnd, out var box)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return (box.Right - box.Left, box.Bottom - box.Top);
        }
    }

    internal double Scale
    {
        get
        {
            Guard();
            var dpi = Native.GetDpiForWindow(_hwnd);
            if (dpi == 0) throw new InvalidOperationException("Cannot read preview DPI.");
            return dpi / 96d;
        }
    }

    internal void Resize(int width, int height)
    {
        if (_cleanOnly || width <= 0 || height <= 0) throw new InvalidOperationException("Invalid preview resize.");
        // The transform provider need not guarantee no activation. Use a no-activate size request
        // only on this exact native HWND, retaining its position, owner and Z order.
        const uint flags = 0x0002 | 0x0004 | 0x0010 | 0x0200 | 0x4000;
        GuardDocument();
        var previous = Size;
        var frame = WindowBounds;
        Guard();
        if (!Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, width, height, flags))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        Until($"preview size {width}x{height}", () =>
        {
            var size = Size;
            var visual = WindowBounds;
            return Math.Abs(size.Width - width) <= 2 && Math.Abs(size.Height - height) <= 2 &&
                Math.Abs((visual.Width - frame.Width) - (width - previous.Width)) <= 4 &&
                Math.Abs((visual.Height - frame.Height) - (height - previous.Height)) <= 4;
        });
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Box { internal int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool GetWindowRect(IntPtr hwnd, out Box box);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
