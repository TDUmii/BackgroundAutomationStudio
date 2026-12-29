using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class WorkflowIntegrityTests
{
    [Fact]
    public void Resolve_PrefersRealIdThenFallsBackToDslNameNeverToTheFirstEntry()
    {
        var first = new AutomationFunction { Name = "One" };
        var second = new AutomationFunction { Name = "Two" };
        var catalog = new WorkflowFunctionCatalog([first, second]);
        Assert.Same(second, catalog.Resolve(new CallFunctionAction { FunctionName = "two" }));
        Assert.Same(first, catalog.Resolve(new CallFunctionAction { FunctionId = first.Id, FunctionName = "Two" }));
        Assert.Same(second, catalog.Resolve(new CallFunctionAction { FunctionId = Guid.NewGuid(), FunctionName = "Two" }));
        Assert.Null(catalog.Resolve(new CallFunctionAction { FunctionName = "Missing" }));
    }

    [Theory]
    [InlineData("first")]
    [InlineData("renamed")]
    [InlineData("Parent")]
    [InlineData("missing")]
    public void ApplyEdit_RejectsDirectAndNestedCyclesAndMissingCallsBeforeMutation(string calledName)
    {
        var old = new WaitAction { Milliseconds = 77 };
        var child = new AutomationFunction { Name = "First", Actions = [old] };
        var caller = new CallFunctionAction { FunctionName = child.Name };
        var parent = new AutomationFunction { Name = "Parent", Actions = [caller] };
        var top = new CallFunctionAction { FunctionId = child.Id, FunctionName = child.Name };
        var project = new AutomationProject { Actions = [top], Functions = [child, parent] };
        Assert.Throws<InvalidOperationException>(() => WorkflowFunctionCatalog.ApplyEdit(project, child, "Renamed",
            [new CallFunctionAction { FunctionName = calledName }]));
        Assert.Equal("First", child.Name);
        Assert.Same(old, Assert.Single(child.Actions));
        Assert.Equal("First", top.FunctionName);
        Assert.Equal("First", caller.FunctionName);
        Assert.Equal(Guid.Empty, caller.FunctionId);
    }

    [Fact]
    public void ApplyEdit_ValidatesNameAndAvoidsRebindingCallsWithDifferentValidIds()
    {
        var first = new AutomationFunction { Name = "First", Actions = [new WaitAction()] };
        var second = new AutomationFunction { Name = "Second", Actions = [new WaitAction()] };
        var call = new CallFunctionAction { FunctionId = second.Id, FunctionName = "First" };
        var project = new AutomationProject { Actions = [call], Functions = [first, second] };
        Assert.Throws<InvalidOperationException>(() => WorkflowFunctionCatalog.ApplyEdit(project, first, " Second ", [new WaitAction()]));
        Assert.Throws<InvalidOperationException>(() => WorkflowFunctionCatalog.ApplyEdit(project, first, " ", [new WaitAction()]));
        Assert.Throws<InvalidOperationException>(() => WorkflowFunctionCatalog.ApplyEdit(project, first, "Renamed", []));
        WorkflowFunctionCatalog.ApplyEdit(project, first, "Renamed", [new WaitAction()]);
        Assert.Equal(second.Id, call.FunctionId);
        Assert.Same(second.Actions[0], Assert.Single(WorkflowFunctionExpander.Expand(project.Actions, project.Functions)));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("disabled")]
    [InlineData("enabled")]
    public void Expansion_StopsExponentialAcyclicGraphsEvenWithoutOutput(string leaf)
    {
        var chain = Enumerable.Range(0, 28).Select(i => new AutomationFunction { Name = $"Level {i}" }).ToArray();
        for (var i = 1; i < chain.Length; i++)
        {
            chain[i - 1].Actions.Add(new CallFunctionAction { FunctionName = chain[i].Name });
            chain[i - 1].Actions.Add(new CallFunctionAction { FunctionName = chain[i].Name });
        }
        if (leaf != "empty") chain[^1].Actions.Add(new WaitAction { Enabled = leaf == "enabled" });
        var error = Assert.Throws<InvalidOperationException>(() => WorkflowFunctionExpander.Expand(
            [new CallFunctionAction { FunctionName = chain[0].Name }], chain));
        Assert.Contains("250", error.Message);
    }

    [Fact]
    public void FullHistory_UndoesRenameAndNestedEditsAsOneChangeWithoutReturningLiveObjects()
    {
        var inner = new AutomationFunction { Name = "First", Actions = [new WaitAction { Milliseconds = 33 }] };
        var outer = new AutomationFunction { Name = "Other", Actions = [new CallFunctionAction { FunctionName = inner.Name }] };
        var project = new AutomationProject
        {
            Actions = [new CallFunctionAction { FunctionName = inner.Name, AvailableFunctions = [inner, outer] }],
            Functions = [outer, inner]
        };
        var history = new WorkflowHistory();
        history.Reset(project);
        WorkflowFunctionCatalog.ApplyEdit(project, inner, "Second", [new TypeTextAction { Text = "hello" }]);
        Assert.True(history.Capture(project));
        Assert.False(history.Capture(project));
        Assert.True(history.TryUndoProject(out var original));
        Assert.Equal(inner.Id, original.Functions[1].Id);
        Assert.Equal("First", original.Functions[1].Name);
        Assert.Equal("First", Assert.IsType<CallFunctionAction>(original.Functions[0].Actions[0]).FunctionName);
        Assert.Equal(33, Assert.IsType<WaitAction>(original.Functions[1].Actions[0]).Milliseconds);
        Assert.Empty(Assert.IsType<CallFunctionAction>(original.Actions[0]).AvailableFunctions);
        original.Functions[1].Name = "External mutation";
        original.Actions[0].Enabled = false;
        Assert.True(history.TryRedoProject(out var changed));
        Assert.Equal("Second", changed.Functions[1].Name);
        Assert.Equal("hello", Assert.IsType<TypeTextAction>(Assert.Single(WorkflowFunctionExpander.Expand(changed.Actions, changed.Functions))).Text);
        Assert.True(history.TryUndoProject(out var fresh));
        Assert.Equal("First", fresh.Functions[1].Name);
        Assert.True(fresh.Actions[0].Enabled);
        Assert.True(history.Capture(new AutomationProject { Functions = [new AutomationFunction { Name = "New branch" }] }));
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void History_DetectsEveryPersistedEditablePropertyAndPreservesIds()
    {
        var types = typeof(AutomationAction).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(item => item.DerivedType);
        foreach (var type in types)
        foreach (var property in type.GetProperties().Where(property => property.CanWrite && !property.IsDefined(typeof(JsonIgnoreAttribute))))
        {
            var action = (AutomationAction)Activator.CreateInstance(type)!;
            var history = new WorkflowHistory();
            history.Reset([action]);
            var original = JsonSerializer.Serialize(action, ProjectService.JsonOptions);
            var oldValue = property.GetValue(action);
            object changed = oldValue switch
            {
                Guid => Guid.NewGuid(),
                int number => number + 1,
                bool flag => !flag,
                string => "CHANGED",
                byte[] => new byte[] { 1, 2 },
                _ => throw new InvalidOperationException($"Missing fixture for {type.Name}.{property.Name}")
            };
            property.SetValue(action, changed);
            Assert.True(history.Capture([action]), $"No history for {type.Name}.{property.Name}");
            Assert.True(history.TryUndo(out var undo));
            Assert.Equal(original, JsonSerializer.Serialize(Assert.Single(undo), ProjectService.JsonOptions));
            Assert.True(history.TryRedo(out var redo));
            Assert.Equal(JsonSerializer.Serialize(action, ProjectService.JsonOptions),
                JsonSerializer.Serialize(Assert.Single(redo), ProjectService.JsonOptions));
        }
    }

    [Fact]
    public void History_LargeTemplateIsSharedAcrossPointEditsAndMutableBytesStayIsolated()
    {
        var image = new ClickImageAction { TemplatePng = new byte[2 * 1024 * 1024] };
        var click = new ClickAction();
        var history = new WorkflowHistory();
        history.Reset([image, click]);
        for (var x = 1; x <= 100; x++)
        {
            click.ClientX = x;
            Assert.True(history.Capture([image, click]));
        }
        Assert.InRange(history.RetainedBytes, image.TemplatePng.Length, image.TemplatePng.Length + 100_000L);
        image.TemplatePng[0] = 78;
        Assert.True(history.Capture([image, click]));
        Assert.True(history.TryUndo(out var old));
        var oldImage = Assert.IsType<ClickImageAction>(old[0]);
        Assert.Equal(0, oldImage.TemplatePng[0]);
        oldImage.TemplatePng[0] = 42;
        Assert.True(history.TryRedo(out var changed));
        Assert.Equal(78, Assert.IsType<ClickImageAction>(changed[0]).TemplatePng[0]);
        Assert.True(history.TryUndo(out var original));
        Assert.Equal(0, Assert.IsType<ClickImageAction>(original[0]).TemplatePng[0]);
    }

    [Fact]
    public void History_BoundsBothEntriesAndRetainedPayloadAndDropsTheOldestFirst()
    {
        var history = new WorkflowHistory();
        var wait = new WaitAction { Milliseconds = 0 };
        history.Reset([wait]);
        for (var i = 1; i <= 150; i++) { wait.Milliseconds = i; history.Capture([wait]); }
        for (var i = 149; i >= 50; i--)
        {
            Assert.True(history.TryUndo(out var revision));
            Assert.Equal(i, Assert.IsType<WaitAction>(Assert.Single(revision)).Milliseconds);
        }
        Assert.False(history.CanUndo);
        var small = new WorkflowHistory(byteBudget: 4096);
        var text = new TypeTextAction();
        small.Reset([text]);
        for (var i = 1; i <= 20; i++)
        {
            text.Text = new string('a', 600) + i;
            small.Capture([text]);
            Assert.InRange(small.RetainedBytes, 1, 4096);
        }
        Assert.True(small.TryUndo(out var previous));
        Assert.EndsWith("19", Assert.IsType<TypeTextAction>(Assert.Single(previous)).Text);
        Assert.False(small.CanUndo);
        small.Reset([]);
        Assert.False(small.CanUndo);
        Assert.False(small.CanRedo);
        Assert.InRange(small.RetainedBytes, 0, 512);
    }

    [Fact]
    public void History_UnchangedLongPointerPathAndHighlightDoNotAllocateSnapshots()
    {
        var history = new WorkflowHistory();
        AutomationAction[] path = Enumerable.Range(0, 12_000)
            .Select(i => new MovePointerAction { ClientX = i % 960, ClientY = i % 540 }).ToArray();
        history.Reset(path);
        Assert.False(history.Capture(path));
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 15; i++)
        {
            path[i].IsCurrent = true;
            if (history.Capture(path)) throw new InvalidOperationException("Transient highlighting should not create a revision.");
        }
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 256 * 1024);
        Assert.False(history.CanUndo);
    }
}
