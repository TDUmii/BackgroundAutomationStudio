using System.Reflection;
using System.Text.Json.Serialization;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ActionCatalogTests
{
    [Fact]
    public void AllPersistableActionsHaveOneNamedEditorEntryAndEachSelectionGetsAFreshIdentity()
    {
        var persisted = typeof(AutomationAction).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(a => a.DerivedType).OrderBy(t => t.Name).ToList();
        var types = ActionCatalog.All.Select(item => item.Create().GetType()).OrderBy(t => t.Name).ToList();
        Assert.Equal(persisted, types);
        Assert.Equal(types.Count, ActionCatalog.All.Select(item => item.Key).Distinct().Count());
        foreach (var choice in ActionCatalog.All)
        {
            Assert.Equal(choice.Key + "Action", choice.Create().GetType().Name);
            Assert.Same(choice, ActionCatalog.Find(choice.Key));
            Assert.NotEqual(choice.Create().Id, choice.Create().Id);
            Assert.NotEmpty(choice.English);
            Assert.NotEmpty(choice.Vietnamese);
            Assert.Contains(choice.Name, choice.AccessibleName);
            Assert.DoesNotContain("ActionGroup", choice.Category);
            Assert.Contains(choice, ActionCatalog.Search(choice.Name));
        }
    }

    [Theory]
    [InlineData("  GIỮ   phím ", "KeyHold")]
    [InlineData("giu phim", "KeyHold")]
    [InlineData("NHẤP ĐÚP", "DoubleClick")]
    [InlineData("nhap dup", "DoubleClick")]
    [InlineData("dI chUyeN con tRo", "MovePointer")]
    [InlineData("chuột phải", "RightClick")]
    [InlineData("giữ chuột", "Drag")]
    [InlineData("wait_color", "WaitForColor")]
    [InlineData("CLICK_IMAGE", "ClickImage")]
    [InlineData("cho mau", "WaitForColor")]
    [InlineData("nhap mau", "ClickColor")]
    [InlineData("cho hinh anh", "WaitForImage")]
    [InlineData("nha\u0323\u0302p va\u0306n ba\u0309n", "TypeText")]
    [InlineData("GOI HAM", "CallFunction")]
    [InlineData("wait", "Wait")]
    [InlineData("KeyPress", "KeyPress")]
    [InlineData("W+D", "KeyHold")]
    public void BilingualActionNamesAndScriptKeywordsAreSearchable(string text, string expected)
    {
        var results = ActionCatalog.Search(text);
        Assert.NotEmpty(results);
        Assert.Equal(expected, results[0].Key);
    }

    [Fact]
    public void FilterAndQueryIntersectAndEmptySearchRestoresStableOrder()
    {
        Assert.Equal(ActionCatalog.All.OrderBy(i => i.Key), ActionCatalog.Search("  ").OrderBy(i => i.Key));
        Assert.Equal(ActionCatalog.Search(null), ActionCatalog.Search("  "));
        Assert.Equal(4, ActionCatalog.Search("").Take(5).Select(i => i.Group).Distinct().Count());
        Assert.Equal(2, ActionCatalog.Search("mau").Count);
        Assert.Equal(6, ActionCatalog.Search("", ActionGroup.Pointer).Count);
        Assert.Equal(3, ActionCatalog.Search("", ActionGroup.Keyboard).Count);
        Assert.Equal(4, ActionCatalog.Search("", ActionGroup.Vision).Count);
        Assert.Equal(2, ActionCatalog.Search("", ActionGroup.Flow).Count);
        Assert.Equal("ClickColor", Assert.Single(ActionCatalog.Search("mau nhap", ActionGroup.Vision)).Key);
        Assert.Empty(ActionCatalog.Search("color", ActionGroup.Keyboard));
        Assert.Empty(ActionCatalog.Search("not an action"));
        Assert.Empty(ActionCatalog.Search("\uD800"));
        Assert.Empty(ActionCatalog.Search("", (ActionGroup)224));
    }

    [Fact]
    public Task UnknownPaletteAndInvalidDraftCannotAppendAnUnintendedWait() =>
        EditorTest.Run((vm, dialogs, runner) =>
        {
            vm.AddActionCommand.Execute("UNKNOWN");
            Assert.Null(WorkflowDrag.Start(vm, null, "UNKNOWN"));
            Assert.Empty(vm.Actions);
            vm.ScriptText = "CLICK bad-point";
            Assert.NotEmpty(vm.ScriptErrors);
            vm.AddActionCommand.Execute("Click");
            Assert.Empty(vm.Actions);
            Assert.Equal("CLICK bad-point", vm.ScriptText);
            vm.RestoreScriptCommand.Execute(null);
            vm.AddActionCommand.Execute(ActionCatalog.Search("giu phim")[0].Key);
            Assert.IsType<KeyHoldAction>(Assert.Single(vm.Actions));
            vm.UndoCommand.Execute(null);
            Assert.Empty(vm.Actions);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            return Task.CompletedTask;
        });
}
