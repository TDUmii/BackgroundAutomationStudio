using System.IO;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ProjectRevisionTests
{
    [Fact]
    public async Task ATrackedWriteReturnsTheExactNextRevisionAndRejectsOldWriters()
    {
        var root = Directory.CreateTempSubdirectory("studio-revision-");
        try
        {
            var path = Path.Combine(root.FullName, "session.json");
            var service = new ProjectService();
            var project = new AutomationProject { Actions = [new WaitAction { Milliseconds = 10 }] };
            var initial = await service.SaveTrackedAsync(project, path, null);
            Assert.Equal(initial, (await service.LoadTrackedAsync(path)).Revision);
            project.Actions[0] = new WaitAction { Milliseconds = 11 };
            var next = await service.SaveTrackedAsync(project, path, initial);
            Assert.NotEqual(initial, next);
            Assert.Equal(next, (await service.LoadTrackedAsync(path)).Revision);
            await Assert.ThrowsAnyAsync<IOException>(() => service.SaveTrackedAsync(new(), path, initial));
            Assert.Equal(next, (await service.LoadTrackedAsync(path)).Revision);
            Assert.Empty(Directory.GetFiles(root.FullName, "*.tmp"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task TwoWritersCannotBothPublishAgainstTheSameRevision()
    {
        var root = Directory.CreateTempSubdirectory("studio-two-writers-");
        try
        {
            var path = Path.Combine(root.FullName, "session.json");
            var service = new ProjectService();
            var initial = await service.SaveTrackedAsync(new(), path, null);
            var writers = Enumerable.Range(1, 8).Select(async index =>
            {
                try
                {
                    var project = new AutomationProject { Name = "Edit " + index };
                    var revision = await service.SaveTrackedAsync(project, path, initial);
                    return (project.Name, Revision: revision);
                }
                catch (IOException) { return (Name: "", Revision: ""); }
            });
            var completed = await Task.WhenAll(writers);
            var winner = Assert.Single(completed.Where(result => result.Revision.Length > 0));
            var saved = await service.LoadTrackedAsync(path);
            Assert.Equal(winner.Name, saved.Project.Name);
            Assert.Equal(winner.Revision, saved.Revision);
            Assert.Empty(Directory.GetFiles(root.FullName, "*.tmp"));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnExternalEditCannotBeLostEvenIfLengthAndTimestampAreUnchanged(bool reopen) =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.ScriptText = "WAIT 100";
            Assert.True(await vm.SaveAsync(false));
            if (reopen) await vm.OpenAsync(dialogs.Path);
            var document = vm.Project;
            var time = File.GetLastWriteTimeUtc(dialogs.Path);
            var original = await File.ReadAllTextAsync(dialogs.Path);
            var updated = original.Replace("\"milliseconds\": 100", "\"milliseconds\": 400");
            Assert.NotEqual(original, updated);
            Assert.Equal(original.Length, updated.Length);
            await File.WriteAllTextAsync(dialogs.Path, updated, new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(dialogs.Path, time);
            vm.ScriptText = "WAIT 200";
            Assert.False(await vm.SaveAsync(false));
            Assert.Same(document, vm.Project);
            Assert.Single(dialogs.Errors);
            Assert.True(vm.IsModified);
            Assert.True(vm.IsIdle);
            Assert.Equal("WAIT 200", vm.ScriptText);
            Assert.Empty(runner.Runs);
            Assert.Equal(updated, await File.ReadAllTextAsync(dialogs.Path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(dialogs.Path)!, "*.tmp"));
            // Save As writes a new document and becomes the new revision baseline.
            var source = dialogs.Path;
            dialogs.Path = Path.Combine(Path.GetDirectoryName(source)!, "other.json");
            Assert.True(await vm.SaveAsync(true));
            vm.ScriptText = "WAIT 300";
            Assert.True(await vm.SaveAsync(false));
            var saved = await new ProjectService().LoadAsync(dialogs.Path);
            Assert.Equal(300, Assert.IsType<WaitAction>(Assert.Single(saved.Actions)).Milliseconds);
            Assert.Equal(updated, await File.ReadAllTextAsync(source));
        });

    [Fact]
    public Task RemovedSourceIsNotSilentlyRecreatedByAnOldEditor() =>
        EditorTest.Run(async (vm, dialogs, _) =>
        {
            vm.ScriptText = "WAIT 100";
            Assert.True(await vm.SaveAsync(false));
            File.Delete(dialogs.Path);
            vm.ScriptText = "WAIT 201";
            Assert.False(await vm.SaveAsync(false));
            Assert.False(File.Exists(dialogs.Path));
            Assert.True(vm.IsModified);
            Assert.Single(dialogs.Errors);
            // An explicit Save As to the selected path is allowed.
            Assert.True(await vm.SaveAsync(true));
            Assert.True(File.Exists(dialogs.Path));
            Assert.False(vm.IsModified);
        });

    [Fact]
    public Task AnUnchangedDocumentCanBeSavedAgainAfterAnExternalTouchOrAReadError() =>
        EditorTest.Run(async (vm, dialogs, _) =>
        {
            vm.ScriptText = "WAIT 5";
            Assert.True(await vm.SaveAsync(false));
            File.SetLastWriteTimeUtc(dialogs.Path, DateTime.UtcNow.AddHours(-3));
            vm.ScriptText = "WAIT 6";
            using (File.Open(dialogs.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.False(await vm.SaveAsync(false));
                Assert.True(vm.IsModified);
            }
            Assert.True(await vm.SaveAsync(false));
            Assert.False(vm.IsModified);
            Assert.Single(dialogs.Errors);
            var saved = await new ProjectService().LoadAsync(dialogs.Path);
            Assert.Equal(6, Assert.IsType<WaitAction>(Assert.Single(saved.Actions)).Milliseconds);
        });

    [Fact]
    public Task PreviewCanSaveACopyButNeverToItsOriginalDocument() =>
        EditorTest.Run(async (vm, dialogs, _) =>
        {
            var original = dialogs.Path;
            await File.WriteAllTextAsync(original, """{"Actions":[{"$type":"wait","Milliseconds":150}]}""");
            var bytes = await File.ReadAllBytesAsync(original);
            await vm.OpenAsync(original);
            vm.ScriptText = "WAIT 200";
            Assert.False(await vm.SaveAsync(false));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
            Assert.True(vm.IsModified);
            dialogs.Path = Path.ChangeExtension(original, "copy.json");
            Assert.True(await vm.SaveAsync(true));
            vm.ScriptText = "WAIT 300";
            Assert.True(await vm.SaveAsync(false));
            dialogs.Path = original;
            Assert.False(await vm.SaveAsync(true));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
            Assert.Equal(2, dialogs.Errors.Count);
        }, settings: SettingsService.Preview("en"));
}
