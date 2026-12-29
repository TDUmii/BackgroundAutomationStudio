using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ProjectIntegrityTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("bas-project-");
    private readonly ProjectService _service = new();
    private string FileName => Path.Combine(_folder.FullName, "project.json");
    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"notAProject\":true}")]
    [InlineData("{\"actions\":[null]}")]
    [InlineData("{\"actions\":[{\"$type\":\"missing\"}]}")]
    [InlineData("{\"actions\":[{}]}")]
    [InlineData("{\"actions\":[{\"$type\":\"wait\",\"milliseconds\":\"bad\"}]}")]
    [InlineData("{\"functions\":[null]}")]
    [InlineData("{\"functions\":[{\"name\":\"F\",\"actions\":[null]}]}")]
    [InlineData("{\"functions\":[{\"name\":\"F\"},{\"name\":\" f \"}]}")]
    [InlineData("{\"version\":1,\"Version\":2,\"actions\":[]}")]
    [InlineData("{\"actions\":[],\"actions\":[]}")]
    [InlineData("{\"actions\":[{\"$type\":\"waitForImage\",\"templatePng\":\"!\"}]}")]
    public async Task InvalidFile_IsRejectedBeforeTheEditorCanSwapProjects(string json)
    {
        await File.WriteAllTextAsync(FileName, json);
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.LoadAsync(FileName));
    }

    [Fact]
    public async Task LegacyJson_AllowsUtf8BomPascalCaseAndNormalizesMissingFields()
    {
        await File.WriteAllTextAsync(FileName, """
            {
              "Version":1, "Name":null, "Target":{"windowTitle":"Game","windowTitleContains":null},
              "Actions":null, "Functions":[{"Name":null,"Actions":null}], "StopAtTime":"01:45:20"
            }
            """, new UTF8Encoding(true));
        var loaded = await _service.LoadAsync(FileName);
        Assert.Equal("Untitled Project", loaded.Name);
        Assert.Equal("Game", loaded.Target!.WindowTitleContains);
        Assert.Empty(loaded.Actions);
        Assert.Equal("Function 1", Assert.Single(loaded.Functions).Name);
        Assert.Empty(loaded.Functions[0].Actions);
        Assert.Equal("23:00", loaded.StopAtTime);
    }

    [Fact]
    public async Task DuplicateIds_AreRecoveredByNameInsteadOfCallingTheWrongFunction()
    {
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(FileName, $$"""
            {
              "version":1,
              "functions":[
                {"id":"{{id}}","name":"A","actions":[{"$type":"wait","id":"{{id}}","milliseconds":10}]},
                {"id":"{{id}}","name":"B","actions":[{"$type":"wait","id":"{{id}}","milliseconds":20}]}
              ],
              "actions":[{"$type":"callFunction","functionId":"{{id}}","functionName":"B"}]
            }
            """);
        var project = await _service.LoadAsync(FileName);
        Assert.NotEqual(project.Functions[0].Id, project.Functions[1].Id);
        Assert.NotEqual(project.Functions[0].Actions[0].Id, project.Functions[1].Actions[0].Id);
        var expansion = WorkflowFunctionExpander.Expand(project.Actions, project.Functions);
        Assert.Equal(20, Assert.IsType<WaitAction>(Assert.Single(expansion)).Milliseconds);
    }

    [Fact]
    public async Task DuplicateIds_WithoutResolvableNameFailClosed()
    {
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(FileName, $$"""
            {
              "functions":[{"id":"{{id}}","name":"A"},{"id":"{{id}}","name":"B"}],
              "actions":[{"$type":"callFunction","functionId":"{{id}}"}]
            }
            """);
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.LoadAsync(FileName));
    }

    [Fact]
    public async Task Load_RejectsOversizedAndPathologicallyDenseFiles()
    {
        using (var file = File.Create(FileName)) file.SetLength(ProjectIntegrity.MaximumFileBytes + 1);
        var tooBig = await Assert.ThrowsAsync<InvalidDataException>(() => _service.LoadAsync(FileName));
        Assert.Contains("64 MiB", tooBig.Message);
        var dense = "{\"actions\":[" + string.Concat(Enumerable.Repeat("{},", 225_000)) + "{}]}";
        await File.WriteAllTextAsync(FileName, dense);
        var tooDense = await Assert.ThrowsAsync<InvalidDataException>(() => _service.LoadAsync(FileName));
        Assert.Contains("200", tooDense.Message);
    }

    [Fact]
    public async Task Save_RejectsMissingStepsAndExcessiveTemplatesWithoutReplacingExistingFile()
    {
        await File.WriteAllTextAsync(FileName, "intact");
        var project = new AutomationProject { Actions = [null!] };
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.SaveAsync(project, FileName));
        var bytes = new byte[1024 * 1024];
        project.Actions = new(Enumerable.Range(0, 55).Select(_ => new WaitForImageAction { TemplatePng = bytes }));
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.SaveAsync(project, FileName));
        Assert.Equal("intact", await File.ReadAllTextAsync(FileName));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public async Task Save_FailedReplacementAndCancellationRemoveTemporaryFiles()
    {
        await File.WriteAllTextAsync(FileName, "intact");
        using (File.Open(FileName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var locked = await Record.ExceptionAsync(() => _service.SaveAsync(new(), FileName));
            Assert.True(locked is IOException or UnauthorizedAccessException);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.SaveAsync(new(), FileName, new CancellationToken(true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.LoadAsync(FileName, new CancellationToken(true)));
        Assert.Equal("intact", await File.ReadAllTextAsync(FileName));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public async Task Save_SnapshotsBeforeAsyncWriteAndDoesNotCaptureLaterMutations()
    {
        var first = new TypeTextAction { Text = new string('x', 256 * 1024) };
        var second = new KeyPressAction { KeyName = "W" };
        var project = new AutomationProject { Name = "Original", Actions = [first, second] };
        var pending = _service.SaveAsync(project, FileName);
        project.Name = "Later";
        second.KeyName = "D";
        project.Actions.Clear();
        await pending;
        var saved = await _service.LoadAsync(FileName);
        Assert.Equal("Original", saved.Name);
        Assert.Equal("W", Assert.IsType<KeyPressAction>(saved.Actions[1]).KeyName);
    }

    [Fact]
    public async Task Save_DoesNotCreateAFileThatCannotBeReopened()
    {
        var project = new AutomationProject { Functions = [new() { Name = "One" }, new() { Name = " ONE " }] };
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.SaveAsync(project, FileName));
        Assert.Empty(_folder.GetFiles());
    }

    [Fact]
    public async Task Save_RenameAndReopen_PreserveNestedCallerAndDisabledWorkflow()
    {
        var child = new AutomationFunction { Name = "Child", Actions = [new WaitAction()] };
        var parent = new AutomationFunction { Name = "Parent", Actions = [new CallFunctionAction { FunctionName = child.Name }] };
        var project = new AutomationProject
        {
            Functions = [parent, child],
            Actions = [new CallFunctionAction { FunctionName = parent.Name }, new CallFunctionAction { FunctionName = child.Name, Enabled = false }]
        };
        WorkflowFunctionCatalog.ApplyEdit(project, child, "Mới", [new KeyPressAction { KeyName = "E" }]);
        await _service.SaveAsync(project, FileName);
        var restored = await _service.LoadAsync(FileName);
        Assert.Equal("Mới", Assert.IsType<CallFunctionAction>(restored.Actions[1]).FunctionName);
        Assert.False(restored.Actions[1].Enabled);
        Assert.Equal("E", Assert.IsType<KeyPressAction>(Assert.Single(WorkflowFunctionExpander.Expand(restored.Actions, restored.Functions))).KeyName);
    }
}
