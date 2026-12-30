using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;
using Xunit.Abstractions;

namespace BackgroundAutomationStudio.Tests;

public sealed class WorkflowFindTests(ITestOutputHelper log)
{
    private static int[] Find(string term, params AutomationAction[] rows) => WorkflowFind.Search(term, rows, []).Rows;

    [Theory]
    [InlineData("GIU PHIM", 0)]
    [InlineData("giữ phím", 0)]
    [InlineData("HOLD KEY", 0)]
    [InlineData("nhap dup", 1)]
    [InlineData("NHẤP ĐÚP", 1)]
    [InlineData("double click", 1)]
    [InlineData("ĐIỂM ĐỢI", 2)]
    [InlineData("diem doi", 2)]
    [InlineData("Điem đoi", 2)]
    [InlineData("cho mau", 3)]
    [InlineData("Wait For Color", 3)]
    [InlineData("click matched image", 4)]
    [InlineData("cuon chuot", 5)]
    [InlineData("mouse scroll", 5)]
    [InlineData("goi ham", 6)]
    [InlineData("  bat dau  ", 6)]
    public void BothLanguagesAccentsAndDecomposedNotesWorkRegardlessOfUiLanguage(string term, int index)
    {
        AutomationAction[] rows =
        [
            new KeyHoldAction(), new DoubleClickAction(),
            new WaitAction { Note = "Điểm Đợi".Normalize(NormalizationForm.FormD), Enabled = false },
            new WaitForColorAction(), new ClickImageAction(), new ScrollAction(),
            new CallFunctionAction { FunctionName = "Bắt đầu" }
        ];
        Assert.Equal([index], Find(term, rows));
    }

    [Fact]
    public void IncludesKeyPressChordHeldButtonsAndTimedKeyChangesOncePerRow()
    {
        AutomationAction[] rows =
        [
            new KeyPressAction { KeyName = "F12" }, new KeyHoldAction { KeyName = "CTRL+UP" },
            new MovePointerAction { HeldKeys = "LEFT+SHIFT" },
            new DragAction { HeldKeys = "LEFT", KeyChanges = [new(13, "CTRL+UP"), new(17, null), new(30, "CTRL+UP")] }
        ];
        Assert.Equal([0], Find("f12", rows));
        Assert.Equal([1, 3], Find("ctrl+up", rows));
        Assert.Equal([2, 3], Find("LEFT", rows));
    }

    [Fact]
    public void FindsVisualWaitChordsWithoutDroppingColorMatches()
    {
        AutomationAction[] rows =
        [
            new WaitForImageAction { HoldKeys = "SHIFT+RIGHT" },
            new WaitForColorAction { HoldKeys = "SHIFT+RIGHT", ColorHex = "#0080AA" }
        ];
        Assert.Equal([0, 1], Find("shift+right", rows));
        Assert.Equal([1], Find("#0080aa", rows));
    }

    [Fact]
    public void ACallCanUseAnIdOnlyWithoutIndexingTheFunctionBody()
    {
        var definition = new AutomationFunction { Name = "Đưa qua cửa" };
        definition.Actions.Add(new WaitAction { Note = "hidden-in-function" });
        var call = new CallFunctionAction { FunctionId = definition.Id };
        Assert.Equal([0], WorkflowFind.Search("dua qua cua", [call], [definition]).Rows);
        Assert.Empty(WorkflowFind.Search("hidden-in-function", [call], [definition]).Rows);
    }

    [Fact]
    public void PrivateTextPathsAndTemplateBytesAreNeverSearchableButNotesRemainAvailable()
    {
        AutomationAction[] rows =
        [
            new TypeTextAction { Text = "Only-in-private-payload", Note = "typed annotation" },
            new WaitForImageAction { TemplateName = @"D:\private-folder\example-secret.png",
                TemplatePng = Encoding.UTF8.GetBytes("encoded-payload"), Note = "image annotation" }
        ];
        foreach (var text in new[] { "Only-in-private", "payload", "private-folder", "example-secret", "encoded-payload",
                     Convert.ToBase64String(Encoding.UTF8.GetBytes("encoded-payload")) })
            Assert.Empty(Find(text, rows));
        Assert.Equal([0, 1], Find("annotation", rows));
        Assert.Equal([0], Find("nhap van ban", rows));
        Assert.Equal([1], Find("cho hinh anh", rows));
    }

    [Theory]
    [InlineData("#0")]
    [InlineData("#01")]
    [InlineData("#-2")]
    [InlineData("#+2")]
    [InlineData("#")]
    [InlineData("# 1")]
    [InlineData("##1")]
    [InlineData("#2x")]
    [InlineData("#1.0")]
    [InlineData("#2")]
    [InlineData("#2147483648")]
    [InlineData("#１")]
    public void InvalidOrOutOfRangeRowsNeverClampOrFallBackToNotes(string text)
    {
        var result = WorkflowFind.Search(text, [new WaitAction { Note = text }], []);
        Assert.True(result.InvalidRow);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void JumpsAreOneBasedAndHexMayContainOnlyDigits()
    {
        AutomationAction[] rows = [new ClickColorAction { ColorHex = "#123456" },
            new WaitForColorAction { ColorHex = "#000000" }, new WaitForColorAction { ColorHex = "#AAbBcC" }];
        Assert.Equal([0], Find(" #1 ", rows));
        Assert.Equal([2], Find("#3", rows));
        Assert.Equal([0], Find("#123456", rows));
        Assert.Equal([1], Find("#000000", rows));
        Assert.Equal([2], Find("#aaBBcc", rows));
        Assert.Equal([2], Find("aabbcc", rows));
        Assert.Empty(Find("", rows));
        Assert.Empty(Find("\u0301", rows));
    }

    [Fact]
    public void IncompleteUnicodeInputNeverThrowsOrSelectsTheWholeList()
    {
        var wait = new WaitAction { Note = "Đang chờ" };
        Assert.Empty(Find("\ud83d", wait));
        Assert.Empty(Find("\u0000", wait));
        wait.Note = "unfinished \ud83d";
        Assert.Equal([0], Find("unfinished", wait));
        wait.Note = new string('x', 900) + " Điểm kết thúc";
        Assert.Equal([0], Find("diem ket thuc", wait));
    }

    [Fact]
    public void NextAndPreviousWrapFromHitsGapsAndUnselectedRows()
    {
        var hits = new WorkflowFind.Result([1, 4, 7]);
        Assert.Equal(1, hits.Move(-1, 1));
        Assert.Equal(7, hits.Move(-1, -1));
        Assert.Equal(4, hits.Move(2, 1));
        Assert.Equal(1, hits.Move(2, -1));
        Assert.Equal(7, hits.Move(1, -1));
        Assert.Equal(1, hits.Move(7, 1));
        Assert.Equal(7, hits.Move(2, 2));
        Assert.Equal(4, hits.Move(8, -2));
        Assert.Equal(1, hits.Move(7, 4));
        Assert.Equal(-1, new WorkflowFind.Result([]).Move(2, -1));
    }

    [Fact]
    public void LargeWorkflowIsCancellableAndUsesOnlyRowIndexesForResults()
    {
        var rows = Enumerable.Range(0, 200_000).Select(i =>
            new WaitAction { Note = i == 199_998 ? "Về đích" : $"Đợi thay đổi màn hình {i}" }).ToArray();
        rows[0].Note = "Mở cửa";
        var sw = Stopwatch.StartNew();
        Assert.Equal([199_998], Find("ve dich", rows));
        var elapsed = sw.ElapsedMilliseconds;
        var all = Find("cho", rows);
        log.WriteLine($"200,000 rows · Vietnamese notes {elapsed} ms · all rows {sw.ElapsedMilliseconds - elapsed} ms");
        Assert.Equal(rows.Length, all.Length);
        Assert.Equal([123_455], Find("#123456", rows));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => WorkflowFind.Search("cho", rows, [], stop.Token));
    }

    [Fact]
    public void CancelsDuringARealScanWithoutReadingTheRemainder()
    {
        using var stop = new CancellationTokenSource();
        var tracked = new TrackedRows(stop);
        Assert.Throws<OperationCanceledException>(() => WorkflowFind.Search("not-present", tracked, [], stop.Token));
        Assert.InRange(tracked.Read, 300, 555);
    }

    private sealed class TrackedRows(CancellationTokenSource stop) : IReadOnlyList<AutomationAction>
    {
        private readonly WaitAction _wait = new();
        public int Read { get; private set; }
        public int Count => 200_000;
        public AutomationAction this[int index]
        {
            get
            {
                if (++Read == 300) stop.Cancel();
                return _wait;
            }
        }
        public IEnumerator<AutomationAction> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public Task EnterDuringRapidTypingMovesOnlyOnTheNewestQueryWithoutDirtyingTheDocument() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.ScriptText = "KEY F12\nWAIT 10\nKEY F12\nHOLD CTRL+D 200";
            Assert.True(await vm.SaveAsync(false));
            var before = JsonSerializer.Serialize(vm.Project, ProjectService.JsonOptions);
            var rows = vm.Actions.ToArray();
            var selections = new List<AutomationAction>();
            vm.FindResultSelected += (_, selected) => selections.Add(selected);
            vm.FindText = "#4";
            vm.FindNextCommand.Execute(null);
            vm.FindText = "F1";
            vm.FindText = "F12";
            vm.FindNextCommand.Execute(null);
            await Finish(vm);
            Assert.Same(rows[0], Assert.Single(selections));
            Assert.Same(rows[0], vm.SelectedAction);
            Assert.Contains("1/2", vm.FindStatus);
            vm.FindPreviousCommand.Execute(null);
            Assert.Same(rows[2], vm.SelectedAction);
            Assert.Contains("2/2", vm.FindStatus);
            vm.FindNextCommand.Execute(null);
            Assert.Same(rows[0], vm.SelectedAction);
            vm.FindText = "#4";
            await Finish(vm);
            Assert.Same(rows[0], vm.SelectedAction);
            vm.FindNextCommand.Execute(null);
            Assert.Same(rows[3], vm.SelectedAction);
            Assert.Equal(rows, vm.Actions);
            Assert.False(vm.IsModified);
            Assert.Equal(before, JsonSerializer.Serialize(vm.Project, ProjectService.JsonOptions));
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            vm.ClearFind();
        });

    [Fact]
    public Task InlineEditsMovesScriptReplacementAndUndoInvalidateOldRowNumbers() => EditorTest.Run(async (vm, _, _) =>
    {
        vm.ScriptText = "WAIT 10\nKEY F12\nWAIT 20";
        vm.FindText = "F12";
        await Finish(vm);
        var first = Assert.IsType<KeyPressAction>(vm.Actions[1]);
        first.KeyName = "F11";
        await Finish(vm);
        Assert.False(vm.FindNextCommand.CanExecute(null));
        first.Note = "F12";
        vm.Actions.Move(1, 2);
        vm.FindNextCommand.Execute(null);
        await Finish(vm);
        Assert.Same(first, vm.SelectedAction);
        Assert.Contains("#3", vm.FindStatus);
        vm.ScriptText = "KEY F12\nWAIT 300";
        vm.FindNextCommand.Execute(null);
        await Finish(vm);
        Assert.Same(vm.Actions[0], vm.SelectedAction);
        Assert.NotSame(first, vm.SelectedAction);
        vm.UndoCommand.Execute(null);
        vm.FindNextCommand.Execute(null);
        await Finish(vm);
        Assert.Same(vm.Actions[2], vm.SelectedAction);
        vm.ClearFind();
    });

    [Fact]
    public Task ClosingFindOrOpeningAnotherProjectCancelsNavigationAndClearsTheQuery() => EditorTest.Run(async (vm, _, _) =>
    {
        vm.ScriptText = "KEY F12\nWAIT 20";
        Assert.True(await vm.SaveAsync(false));
        var selected = vm.SelectedAction;
        vm.FindText = "F12";
        vm.FindNextCommand.Execute(null);
        vm.ClearFind();
        await Task.Delay(160);
        Assert.Same(selected, vm.SelectedAction);
        Assert.False(vm.IsFinding);
        Assert.Empty(vm.FindStatus);
        Assert.False(vm.FindNextCommand.CanExecute(null));
        vm.FindText = "#2";
        vm.FindPreviousCommand.Execute(null);
        await vm.OpenAsync();
        await Task.Delay(160);
        Assert.Empty(vm.FindText);
        Assert.Null(vm.SelectedAction);
        Assert.False(vm.IsModified);
    });

    [Fact]
    public Task PendingEnterCannotOverridePlaybackOrAnExplicitUserSelection() => EditorTest.Run(async (vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "fixture.exe" });
        vm.ScriptText = "KEY F12\nWAIT 30\nWAIT 60";
        vm.SelectedAction = vm.Actions[1];
        vm.FindText = "F12";
        vm.FindNextCommand.Execute(null);
        var observedBusy = false;
        vm.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName != nameof(vm.IsIdle) || vm.IsIdle) return;
            observedBusy = true;
            Assert.False(vm.FindNextCommand.CanExecute(null));
            vm.FindPreviousCommand.Execute(null);
        };
        vm.RunCommand.Execute(null);
        Assert.True(observedBusy);
        await Finish(vm);
        Assert.Same(vm.Actions[1], vm.SelectedAction);
        vm.FindText = "#1";
        vm.FindNextCommand.Execute(null);
        vm.SelectedAction = vm.Actions[2];
        await Finish(vm);
        Assert.Same(vm.Actions[2], vm.SelectedAction);
        vm.FindText = "#999";
        await Finish(vm);
        Assert.Contains("#1", vm.FindStatus);
        Assert.False(vm.FindPreviousCommand.CanExecute(null));
        Assert.Single(runner.Runs);
        vm.ClearFind();
    });

    [Fact]
    public Task RepeatedEnterBeforeResultsArriveCountsMovesAndWraps() => EditorTest.Run(async (vm, _, _) =>
    {
        vm.ScriptText = "WAIT 10\nWAIT 20\nWAIT 30";
        vm.FindText = "chờ";
        for (var i = 0; i < 5; i++) vm.FindNextCommand.Execute(null);
        await Finish(vm);
        Assert.Same(vm.Actions[1], vm.SelectedAction);
        vm.FindText = "wait";
        vm.FindPreviousCommand.Execute(null);
        vm.FindPreviousCommand.Execute(null);
        await Finish(vm);
        Assert.Same(vm.Actions[2], vm.SelectedAction);
        vm.ClearFind();
    });

    private static async Task Finish(MainViewModel vm)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (vm.IsFinding) await Task.Delay(10, deadline.Token);
    }
}
