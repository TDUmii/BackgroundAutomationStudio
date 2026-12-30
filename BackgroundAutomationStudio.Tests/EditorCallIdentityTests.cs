using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class EditorCallIdentityTests
{
    private static AutomationFunction Define(MainViewModel editor, string name, int wait)
    {
        editor.NewFunctionCommand.Execute(null);
        editor.FunctionNameDraft = name;
        editor.FunctionScriptDraft = $"WAIT {wait}";
        editor.SaveFunctionCommand.Execute(null);
        Assert.Empty(editor.FunctionErrors);
        return Assert.IsType<AutomationFunction>(editor.SelectedFunction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CopyRenameAndReuseNameKeepsDisplayScriptAndPlaybackInAgreement(bool nameOnly) =>
        EditorTest.Run(async (vm, dialogs, _) =>
        {
            var original = Define(vm, "Open", 11);
            vm.ScriptText = "CALL \"Open\"";
            var source = Assert.IsType<CallFunctionAction>(Assert.Single(vm.Actions));
            if (!nameOnly) source.FunctionId = original.Id;
            source.AvailableFunctions = vm.Functions;
            vm.SelectedAction = source;
            vm.CopyCommand.Execute(null);
            vm.FunctionNameDraft = "Launch";
            vm.SaveFunctionCommand.Execute(null);
            Define(vm, "Open", 22);
            vm.PasteCommand.Execute(null);

            Assert.Equal(2, vm.Actions.Count);
            var pasted = Assert.IsType<CallFunctionAction>(vm.Actions[1]);
            Assert.Empty(pasted.AvailableFunctions);
            Assert.Equal(original.Id, pasted.FunctionId);
            Assert.Equal("Launch", pasted.FunctionName);
            Assert.Equal(pasted.FunctionName, pasted.Summary);
            Assert.DoesNotContain("\"Open\"", vm.ScriptText);
            vm.ScriptText += "\nWAIT 33";
            Assert.Empty(vm.ScriptErrors);
            Assert.True(await vm.SaveAsync(false));
            await vm.OpenAsync();
            Assert.Empty(dialogs.Errors);
            Assert.Equal(new[] { 11, 11, 33 }, WorkflowFunctionExpander.Expand(vm.Actions, vm.Functions)
                .Select(step => Assert.IsType<WaitAction>(step).Milliseconds));
        });

    [Fact]
    public Task CutDoesNotFollowAReplacementFunctionAndUndoRestoresTheOriginalIdentity() =>
        EditorTest.Run((vm, _, _) =>
        {
            var original = Define(vm, "Open", 11);
            vm.ScriptText = "CALL \"Open\"";
            vm.SelectedAction = Assert.Single(vm.Actions);
            vm.CutCommand.Execute(null);
            Assert.Empty(vm.Actions);
            vm.DeleteFunctionCommand.Execute(null);
            Assert.Empty(vm.Functions);
            var replacement = Define(vm, "Open", 22);
            Assert.NotEqual(original.Id, replacement.Id);
            vm.PasteCommand.Execute(null);
            Assert.Empty(vm.Actions);
            // Restore the original definition. Refusing the paste must not alter history.
            for (var n = 0; n < 3; n++) vm.UndoCommand.Execute(null);
            Assert.Equal(original.Id, Assert.Single(vm.Functions).Id);
            Assert.Empty(vm.Actions);
            vm.PasteCommand.Execute(null);
            Assert.Equal(original.Id, Assert.IsType<CallFunctionAction>(Assert.Single(vm.Actions)).FunctionId);
            return Task.CompletedTask;
        });

    [Fact]
    public Task CutOfUnresolvedCallKeepsTheRowAndDoesNotPasteAnOlderClipboardEntry() =>
        EditorTest.Run((vm, _, _) =>
        {
            vm.ScriptText = "WAIT 1\nCALL \"Missing\"";
            vm.SelectedAction = vm.Actions[0];
            vm.CopyCommand.Execute(null);
            vm.SelectedAction = vm.Actions[1];
            vm.CutCommand.Execute(null);
            Assert.Equal(2, vm.Actions.Count);
            Assert.Same(vm.Actions[1], vm.SelectedAction);
            Assert.False(vm.PasteCommand.CanExecute(null));
            return Task.CompletedTask;
        });

    [Fact]
    public void ImportMakesStaleAndMissingLabelsMatchTheDefinitionChosenByPlayback()
    {
        var id = Guid.NewGuid();
        var input = $$"""
            {
              "functions":[
                {"id":"{{id}}","name":"First","actions":[{"$type":"wait","milliseconds":10}]},
                {"name":"Second","actions":[{"$type":"wait","milliseconds":20}]},
                {"name":"Nested","actions":[{"$type":"callFunction","functionId":"{{id}}"}]}],
              "actions":[
                {"$type":"callFunction","functionId":"{{id}}","functionName":"Second"},
                {"$type":"callFunction","functionName":"Nested"},
                {"$type":"callFunction","functionId":"{{id}}","functionName":"Second","enabled":false},
                {"$type":"callFunction","functionName":"Missing","enabled":false}]
            }
            """;
        var project = ProjectIntegrity.Read(Encoding.UTF8.GetBytes(input), default);
        var parser = new ScriptParser();
        var script = parser.Serialize(project.Actions);
        Assert.DoesNotContain("Second", script);
        Assert.Equal("First", Assert.IsType<CallFunctionAction>(project.Functions[2].Actions[0]).FunctionName);
        Assert.Equal("Missing", Assert.IsType<CallFunctionAction>(project.Actions[3]).FunctionName);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid);
        Assert.Equal(new[] { 10, 10 }, WorkflowFunctionExpander.Expand(parsed.Actions, project.Functions)
            .Select(step => Assert.IsType<WaitAction>(step).Milliseconds));
    }
}
