using System.IO;
using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ConfirmationPersistenceTests
{
    private static AutomationProject Read(string row) => ProjectIntegrity.Read(
        Encoding.UTF8.GetBytes($$"""{"actions":[{{row}}]}"""), default);

    [Theory]
    [InlineData("waitForColor")]
    [InlineData("waitForImage")]
    [InlineData("clickColor")]
    [InlineData("clickImage")]
    public void ExistingScansKeepDefaultBehaviorAndDoNotAcquireNewWireFields(string kind)
    {
        foreach (var extra in new[] { "", ",\"confirmations\":1" })
        {
            var project = Read($$"""{"$type":"{{kind}}"{{extra}}}""");
            var scan = Assert.IsAssignableFrom<VisualScanAction>(Assert.Single(project.Actions));
            Assert.Equal(1, scan.Confirmations);
            var text = JsonSerializer.Serialize(project, ProjectService.JsonOptions);
            Assert.DoesNotContain("confirmations", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("# CONFIRM", new ScriptParser().Serialize(project.Actions));
        }
    }

    [Theory]
    [InlineData("waitForColor")]
    [InlineData("waitForImage")]
    [InlineData("clickColor")]
    [InlineData("clickImage")]
    public void ExplicitCountsSurviveJsonWithDifferentCasingAndFieldOrder(string kind)
    {
        var project = Read($$"""
            {"$type":"{{kind}}","pollIntervalMilliseconds":50,"ConFiRmAtIoNs":5,"TimeoutMilliseconds":201}
            """);
        var scan = Assert.IsAssignableFrom<VisualScanAction>(Assert.Single(project.Actions));
        Assert.Equal(5, scan.Confirmations);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, ProjectService.JsonOptions);
        Assert.Contains("\"confirmations\": 5", Encoding.UTF8.GetString(bytes));
        var reopened = ProjectIntegrity.Read(bytes, default);
        Assert.Equal(5, Assert.IsAssignableFrom<VisualScanAction>(Assert.Single(reopened.Actions)).Confirmations);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("6")]
    [InlineData("2147483648")]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("1.25")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("\"2\"")]
    public void RawConfirmationCountIsNotCoercedOrClamped(string count)
    {
        var row = $$"""
            {"$type":"clickImage","confirmations":{{count}},"timeoutMilliseconds":5000,"pollIntervalMilliseconds":100}
            """;
        Assert.Throws<InvalidDataException>(() => Read(row));
    }

    [Theory]
    [InlineData("""{"$type":"keyPress","confirmations":1}""")]
    [InlineData("""{"$type":"wait","confirmations":2,"timeoutMilliseconds":5000,"pollIntervalMilliseconds":100}""")]
    [InlineData("""{"$type":"clickColor","confirmations":2}""")]
    [InlineData("""{"$type":"clickImage","confirmations":2,"timeoutMilliseconds":5000}""")]
    [InlineData("""{"$type":"waitForImage","confirmations":2,"pollIntervalMilliseconds":100}""")]
    [InlineData("""{"$type":"waitForColor","confirmations":3,"timeoutMilliseconds":200,"pollIntervalMilliseconds":100}""")]
    [InlineData("""{"$type":"waitForColor","confirmations":2,"timeoutMilliseconds":0,"pollIntervalMilliseconds":50}""")]
    [InlineData("""{"$type":"clickImage","confirmations":2,"timeoutMilliseconds":3600001,"pollIntervalMilliseconds":100}""")]
    [InlineData("""{"$type":"clickColor","confirmations":2,"timeoutMilliseconds":5000,"pollIntervalMilliseconds":49}""")]
    [InlineData("""{"$type":"waitForImage","confirmations":2,"timeoutMilliseconds":30000,"pollIntervalMilliseconds":10001}""")]
    [InlineData("""{"$type":"waitForColor","confirmations":2,"timeoutMilliseconds":5000,"pollIntervalMilliseconds":100,"holdKeys":"W"}""")]
    [InlineData("""{"$type":"waitForImage","holdKeys":"W","timeoutMilliseconds":5000,"pollIntervalMilliseconds":100,"confirmations":3}""")]
    [InlineData("""{"$type":"clickImage","confirmations":2,"timeoutMilliseconds":5000,"pollIntervalMilliseconds":100,"Confirmations":1}""")]
    public void RawScanMetadataIsRequiredPerActionEvenInsideAnUnusedFunction(string row)
    {
        Assert.Throws<InvalidDataException>(() => Read(row));
        var project = $$"""
            {"actions":[{"$type":"waitForColor","confirmations":2,"timeoutMilliseconds":1000,"pollIntervalMilliseconds":100}],
              "functions":[{"name":"Unused","actions":[
                {"$type":"clickColor","confirmations":2,"timeoutMilliseconds":1000,"pollIntervalMilliseconds":100},
                {{row}}]}]}
            """;
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(Encoding.UTF8.GetBytes(project), default));
    }

    [Fact]
    public void DisabledRowsCannotHideInvalidConfirmationTiming()
    {
        const string row = """
            {"$type":"clickColor","enabled":false,"confirmations":2,"timeoutMilliseconds":50,"pollIntervalMilliseconds":50}
            """;
        Assert.Throws<InvalidDataException>(() => Read(row));
    }

    [Theory]
    [InlineData(0, 5000, null)]
    [InlineData(6, 5000, null)]
    [InlineData(3, 200, null)]
    [InlineData(2, 5000, "W")]
    public Task InvalidScansCannotReplaceTheOriginalFileOrDisappearDuringScriptSerialization(
        int count, int timeout, string? keys) => EditorTest.Run(async (vm, dialogs, _) =>
    {
        vm.ScriptText = "WAIT 1";
        Assert.True(await vm.SaveAsync(false));
        var original = await File.ReadAllBytesAsync(dialogs.Path);
        var scan = new WaitForImageAction
        {
            Enabled = false, Confirmations = count, PollIntervalMilliseconds = 100,
            TimeoutMilliseconds = timeout, HoldKeys = keys, TemplatePng = [1, 2, 3]
        };
        var project = new AutomationProject { Functions = [new AutomationFunction { Actions = [scan] }] };
        Assert.Throws<InvalidOperationException>(() => new ScriptParser().Serialize([scan]));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ProjectService().SaveAsync(project, dialogs.Path));
        Assert.Equal(original, await File.ReadAllBytesAsync(dialogs.Path));
    });

    [Fact]
    public Task EditorRoundTripsNestedCallsAndDisabledScansWithoutDroppingConfirmationMetadata() =>
        EditorTest.Run(async (vm, dialogs, _) =>
        {
            vm.NewFunctionCommand.Execute(null);
            vm.FunctionNameDraft = "Signal";
            vm.FunctionScriptDraft = "# CONFIRM 4\nWAIT_IMAGE 95 2500 100 DISAPPEAR 0 0 0 0 \"Mẫu\" AQID";
            vm.SaveFunctionCommand.Execute(null);
            vm.NewFunctionCommand.Execute(null);
            vm.FunctionNameDraft = "Route";
            vm.FunctionScriptDraft = "CALL \"Signal\"";
            vm.SaveFunctionCommand.Execute(null);
            Assert.Empty(vm.FunctionErrors);
            vm.ScriptText = "# CONFIRM 2\n# DISABLED CLICK_COLOR #FFB53E 8 300 6000 120 LEFT 0 0 589 259 58 58\nCALL \"Route\"";
            Assert.Empty(vm.ScriptErrors);
            Assert.True(await vm.SaveAsync(false));
            await vm.OpenAsync();
            Assert.Empty(dialogs.Errors);
            Assert.Contains("# CONFIRM 2", vm.ScriptText);
            Assert.False(vm.Actions[0].Enabled);
            vm.SelectedFunction = vm.Functions[0];
            Assert.Contains("# CONFIRM 4", vm.FunctionScriptDraft);
            vm.ScriptText += "\nWAIT 20";
            var expanded = WorkflowFunctionExpander.Expand(vm.Actions, vm.Functions);
            Assert.Equal(4, Assert.IsType<WaitForImageAction>(expanded[0]).Confirmations);
            Assert.Equal(2, Assert.IsType<ClickColorAction>(vm.Actions[0]).Confirmations);
            Assert.True(await vm.SaveAsync(false));
        });
}
