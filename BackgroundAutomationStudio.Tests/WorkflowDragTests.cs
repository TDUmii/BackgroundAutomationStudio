using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OleInterop = System.Runtime.InteropServices.ComTypes;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.ViewModels;
using static System.Windows.DragDropEffects;

namespace BackgroundAutomationStudio.Tests;

public sealed class WorkflowDragTests
{
    private const string Steps = "WAIT 10\nKEY W\nCLICK 20 30\nDRAG 12 45 90 100 500";

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(1, -1)]
    [InlineData(3, 2)]
    public Task SubclassMovesOccupyDestinationAndUndoInOneEdit(int from, int target) =>
        EditorTest.Run((vm, _, _) =>
        {
            vm.ScriptText = Steps;
            Assert.Empty(vm.ScriptErrors);
            var before = vm.Actions.Select(a => a.Id).ToList();
            var source = vm.Actions[from];
            vm.SelectedAction = vm.Actions[0];
            using var move = Start(vm, source);
            // WPF's implicit data format is concrete, not AutomationAction.
            Assert.Null(new DataObject(source).GetData(typeof(AutomationAction)));
            var data = Relay(move);
            Assert.Equal(Move, move.Accept(vm, data, Copy | Move));
            Assert.Equal(Move, move.Drop(vm, data, Move, target < 0 ? null : vm.Actions[target]));
            var expected = before.ToList();
            expected.RemoveAt(from);
            expected.Insert(target < 0 ? expected.Count : target, source.Id);
            Assert.Equal(expected, vm.Actions.Select(a => a.Id));
            Assert.Same(source, vm.SelectedAction);
            Assert.Same(source, vm.Actions[target < 0 ? expected.Count - 1 : target]);
            Assert.Equal(None, move.Drop(vm, data, Move, vm.Actions[0]));
            vm.UndoCommand.Execute(null);
            Assert.Equal(before, vm.Actions.Select(a => a.Id));
            vm.RedoCommand.Execute(null);
            Assert.Equal(expected, vm.Actions.Select(a => a.Id));
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData("Click", 0)]
    [InlineData("Wait", 2)]
    [InlineData("KeyPress", -1)]
    public Task PaletteInsertionSelectsNewRowAndOnlyNeedsOneUndo(string type, int index) =>
        EditorTest.Run((vm, _, _) =>
        {
            vm.ScriptText = Steps;
            var before = vm.Actions.Select(a => a.Id).ToArray();
            vm.SelectedAction = vm.Actions[1];
            using var copy = Start(vm, null, type);
            var data = Relay(copy);
            Assert.Equal(None, copy.Accept(vm, data, Move));
            Assert.Equal(Copy, copy.Drop(vm, data, Copy, index < 0 ? null : vm.Actions[index]));
            Assert.Equal(before.Length + 1, vm.Actions.Count);
            Assert.Same(vm.SelectedAction, vm.Actions[index < 0 ? before.Length : index]);
            Assert.Equal(type + "Action", vm.SelectedAction!.GetType().Name);
            var inserted = vm.SelectedAction.Id;
            Assert.Equal(before, vm.Actions.Where(a => a.Id != inserted).Select(a => a.Id));
            vm.UndoCommand.Execute(null);
            Assert.Equal(before, vm.Actions.Select(a => a.Id));
            vm.RedoCommand.Execute(null);
            Assert.Equal(inserted, vm.Actions[index < 0 ? before.Length : index].Id);
            return Task.CompletedTask;
        });

    [Fact]
    public Task PaletteCanAddFirstRowAndRejectCancelledOrReplayedDrags() => EditorTest.Run((vm, _, _) =>
    {
        using var cancelled = Start(vm, null, "Wait");
        using var fresh = Start(vm, null, "Click");
        var previous = Relay(cancelled);
        cancelled.Dispose();
        Assert.Equal(None, cancelled.Drop(vm, previous, Copy, null));
        Assert.Equal(None, fresh.Drop(vm, previous, Copy, null));
        Assert.Empty(vm.Actions);
        var data = Relay(fresh);
        Assert.Equal(Copy, fresh.Drop(vm, data, Copy, null));
        Assert.Equal(None, fresh.Drop(vm, data, Copy, null));
        Assert.IsType<ClickAction>(Assert.Single(vm.Actions));
        vm.UndoCommand.Execute(null);
        Assert.Empty(vm.Actions);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ForeignStringsFilesAndOtherRowsCannotTriggerAnEdit() => EditorTest.Run((vm, _, _) =>
    {
        vm.ScriptText = Steps;
        using var move = Start(vm, vm.Actions[0]);
        using var other = Start(vm, vm.Actions[1]);
        using var copy = Start(vm, null, "Wait");
        var before = vm.Actions.ToArray();
        var foreign = new[]
        {
            new DataObject("ActionType:Wait"),
            new DataObject(DataFormats.FileDrop, new[] { "project.json" }),
            new DataObject(typeof(AutomationAction), vm.Actions[1]),
            new DataObject(vm.Actions[1]), Relay(other)
        };
        foreach (var data in foreign)
        {
            Assert.Equal(None, move.Drop(vm, data, Copy | Move, null));
            Assert.Equal(None, copy.Drop(vm, data, Copy | Move, null));
        }
        Assert.Equal(None, move.Drop(vm, Relay(move), Copy, null));
        Assert.Equal(None, move.Drop(vm, Relay(move), Move, new WaitAction()));
        Assert.Equal(before, vm.Actions);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DroppingOnSelfOrAtEndFromLastRowIsNotAnEdit() => EditorTest.Run(async (vm, _, _) =>
    {
        vm.ScriptText = Steps;
        Assert.True(await vm.SaveAsync(false));
        var row = vm.SelectedAction = vm.Actions[^1];
        using var self = Start(vm, row);
        Assert.Equal(None, self.Drop(vm, self.Data, Move, row));
        using var end = Start(vm, row);
        Assert.Equal(None, end.Drop(vm, end.Data, Move, null));
        Assert.False(vm.IsModified);
        Assert.Same(row, vm.SelectedAction);
    });

    [Fact]
    public Task ADragCannotOutliveItsOriginalCollectionOrAnInterveningEdit() => EditorTest.Run((vm, _, _) =>
    {
        vm.ScriptText = Steps;
        var first = vm.Actions[0];
        using var move = Start(vm, first);
        using var palette = Start(vm, null, "Wait");
        vm.Actions.Move(1, 2);
        vm.Actions.Move(2, 1);
        Assert.Equal(None, move.Drop(vm, move.Data, Move, null));
        Assert.Equal(None, palette.Drop(vm, palette.Data, Copy, null));
        using var prior = Start(vm, first);
        using var block = Start(vm, null, "Click");
        vm.ScriptText = "WAIT 99";
        Assert.Null(WorkflowDrag.Start(vm, first, null));
        Assert.Equal(None, prior.Drop(vm, prior.Data, Move, null));
        Assert.Equal(None, block.Drop(vm, block.Data, Copy, null));
        using var current = Start(vm, null, "Wait");
        vm.ScriptText = "HOLD W+";
        Assert.False(vm.CanEditWorkflow);
        Assert.Null(WorkflowDrag.Start(vm, null, "Wait"));
        Assert.Equal(None, current.Drop(vm, current.Data, Copy, null));
        Assert.Single(vm.Actions);
        return Task.CompletedTask;
    });

    [Fact]
    public Task CheckboxPressIsNeverARowDrag() => EditorTest.Run((vm, _, _) =>
    {
        vm.ScriptText = Steps;
        var panel = new StackPanel();
        var label = new TextBlock { Text = "Action" };
        var check = new CheckBox();
        panel.Children.Add(label);
        panel.Children.Add(check);
        var row = new TestRow(vm.Actions[0], panel);
        Assert.Same(vm.Actions[0], MainWindow.WorkflowRowForDrag(label));
        Assert.Null(MainWindow.WorkflowRowForDrag(check));
        Assert.Null(MainWindow.WorkflowRowForDrag(new TextBlock()));
        GC.KeepAlive(row);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OpaqueTokenSurvivesTheWpfOleDataBridgeWithoutAnyWindow() => EditorTest.Run((vm, _, _) =>
    {
        vm.ScriptText = Steps;
        var row = vm.Actions[2];
        using var drag = Start(vm, row);
        var incoming = new DataObject(new OleWrapper(drag.Data));
        Assert.False(incoming.GetDataPresent(DataFormats.FileDrop, false));
        Assert.False(incoming.GetDataPresent(DataFormats.StringFormat, false));
        Assert.Equal(Move, drag.Accept(vm, incoming, Move));
        Assert.Equal(Move, drag.Drop(vm, incoming, Move, vm.Actions[0]));
        Assert.Same(row, vm.Actions[0]);
        return Task.CompletedTask;
    });

    private sealed class TestRow : ListBoxItem
    {
        internal TestRow(AutomationAction action, Visual child)
        {
            DataContext = action;
            AddVisualChild(child);
        }
    }

    // OLE-only wrapper prevents WPF from returning the original managed data store.
    // The test stays in process and never starts a drag, touches the clipboard or creates a window.
    private sealed class OleWrapper(OleInterop.IDataObject inner) : OleInterop.IDataObject
    {
        public void GetData(ref OleInterop.FORMATETC format, out OleInterop.STGMEDIUM medium) => inner.GetData(ref format, out medium);
        public int QueryGetData(ref OleInterop.FORMATETC format) => inner.QueryGetData(ref format);
        public OleInterop.IEnumFORMATETC EnumFormatEtc(OleInterop.DATADIR direction) => inner.EnumFormatEtc(direction);
        public int DAdvise(ref OleInterop.FORMATETC format, OleInterop.ADVF flags, OleInterop.IAdviseSink sink, out int connection) => throw new NotSupportedException();
        public void DUnadvise(int connection) => throw new NotSupportedException();
        public int EnumDAdvise(out OleInterop.IEnumSTATDATA? enumerator) => throw new NotSupportedException();
        public int GetCanonicalFormatEtc(ref OleInterop.FORMATETC input, out OleInterop.FORMATETC output) => throw new NotSupportedException();
        public void GetDataHere(ref OleInterop.FORMATETC format, ref OleInterop.STGMEDIUM medium) => throw new NotSupportedException();
        public void SetData(ref OleInterop.FORMATETC format, ref OleInterop.STGMEDIUM medium, bool release) => throw new NotSupportedException();
    }

    private static WorkflowDrag Start(MainViewModel vm, AutomationAction? row, string? block = null) =>
        Assert.IsType<WorkflowDrag>(WorkflowDrag.Start(vm, row, block));

    // Model an OLE wrapper that returns a different IDataObject and stream instance.
    private static DataObject Relay(WorkflowDrag drag)
    {
        var format = Assert.Single(drag.Data.GetFormats(false));
        var token = Assert.IsType<MemoryStream>(drag.Data.GetData(format, false));
        Assert.Equal(16, token.Length);
        var data = new DataObject();
        data.SetData(format, new MemoryStream(token.ToArray()), false);
        return data;
    }
}
