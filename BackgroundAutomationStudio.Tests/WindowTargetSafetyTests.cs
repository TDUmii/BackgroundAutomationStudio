using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using Window = BackgroundAutomationStudio.Services.WindowManager.DesktopWindow;

namespace BackgroundAutomationStudio.Tests;

public sealed class WindowTargetSafetyTests
{
    private static readonly Window Game = new(19, 411, 23, "Game.exe", "GameClass", "A - Game Launcher");
    private static WindowTarget Profile(bool picked = false) => new()
    {
        ProcessName = Game.ProcessName, WindowClassName = Game.ClassName, WindowTitle = Game.Title,
        WindowTitleContains = "Game Launcher", ProcessId = picked ? Game.ProcessId : 0,
        LastKnownHwnd = picked ? Game.Handle.ToInt64() : 0, WindowThreadId = picked ? Game.ThreadId : 0
    };

    private static IntPtr Resolve(WindowTarget target, params Window[] windows)
    {
        var byHandle = windows.ToDictionary(window => window.Handle);
        return WindowManager.ResolveDesktop(target, handle => byHandle.TryGetValue(handle, out var window) ? window : null,
            visit => windows.All(item => visit(item.Handle)));
    }

    [Fact]
    public Task DraftSaveAndUndoPreserveLiveBindingButReopeningStartsUnbound() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        var target = Profile(picked: true);
        target.ReferenceClientWidth = 1280;
        target.ReferenceClientHeight = 720;
        target.ScaleToClient = true;
        vm.SetTarget(target);
        vm.ScriptText = "KEY W";
        vm.ScriptText = "KEY W\nWAIT 100";
        vm.UndoCommand.Execute(null);
        Assert.Single(vm.Actions);
        vm.RedoCommand.Execute(null);
        Assert.Equal(2, vm.Actions.Count);
        vm.NewFunctionCommand.Execute(null);
        vm.FunctionNameDraft = "Dash";
        vm.FunctionScriptDraft = "HOLD D 250";
        Assert.True(await vm.SaveAsync(false));
        Assert.False(vm.IsModified);
        Assert.Same(target, vm.Project.Target);
        Assert.Equal((19L, 411, 23u), (target.LastKnownHwnd, target.ProcessId, target.WindowThreadId));

        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(dialogs.Path));
        var stored = json.RootElement.GetProperty("target");
        foreach (var field in new[] { "lastKnownHwnd", "processId", "windowThreadId", "resolutionHint" })
            Assert.False(stored.TryGetProperty(field, out _));
        await vm.OpenAsync();
        Assert.Empty(dialogs.Errors);
        var reopened = Assert.IsType<WindowTarget>(vm.Project.Target);
        Assert.Equal((0L, 0, 0u), (reopened.LastKnownHwnd, reopened.ProcessId, reopened.WindowThreadId));
        Assert.Equal((1280, 720, true), (reopened.ReferenceClientWidth, reopened.ReferenceClientHeight, reopened.ScaleToClient));
        Assert.Equal("Dash", Assert.Single(vm.Functions).Name);
        Assert.Equal(2, vm.Actions.Count);
        Assert.Empty(runner.Runs);
        Assert.Equal(Game.Handle, Resolve(reopened, Game));
    });

    [Fact]
    public void ImportedTitleHintCannotAuthorizeAnUnrelatedCaptionAfterBinding()
    {
        var target = Profile();
        target.WindowTitleContains = "Private";
        Assert.Equal(Game.Handle, Resolve(target, Game));
        Assert.Equal(IntPtr.Zero, Resolve(target, Game with { Title = "Private" }));
    }

    [Fact]
    public void AManuallyPickedTitlelessWindowCanStillBeUsedButNotAutoSelected()
    {
        var target = Profile(picked: true);
        target.WindowTitle = target.WindowTitleContains = "";
        Assert.Equal(Game.Handle, Resolve(target, Game with { Title = "" }));
        target.LastKnownHwnd = 0;
        target.ProcessId = 0;
        target.WindowThreadId = 0;
        Assert.Equal(IntPtr.Zero, Resolve(target, Game with { Title = "" }));
    }

    [Fact]
    public void ImportedProjectCannotPinTheFirstOfTwoIdenticalWindows()
    {
        var bytes = Encoding.UTF8.GetBytes("""
            {"version":1,"target":{"processName":"Game.exe","processId":411,"windowClassName":"GameClass",
            "windowTitle":"A - Game Launcher","windowTitleContains":"Launcher","lastKnownHwnd":19,
            "windowThreadId":23,"resolutionHint":"from file","recordedWidth":720}}
            """);
        var target = ProjectIntegrity.Read(bytes, default).Target!;
        Assert.Equal((0L, 0, 0u), (target.LastKnownHwnd, target.ProcessId, target.WindowThreadId));
        Assert.Null(target.ResolutionHint);
        Assert.Equal(720, target.RecordedWidth);
        Assert.Equal(IntPtr.Zero, Resolve(target, Game, Game with { Handle = 31 }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IdenticalTitlesAreAmbiguousInEitherZOrder(bool reverse)
    {
        var target = Profile();
        var other = Game with { Handle = 31, ProcessId = 155, ThreadId = 377 };
        Assert.Equal(IntPtr.Zero, reverse ? Resolve(target, other, Game) : Resolve(target, Game, other));
        Assert.Equal((0L, 0, 0u), (target.LastKnownHwnd, target.ProcessId, target.WindowThreadId));
        Assert.False(string.IsNullOrWhiteSpace(target.ResolutionHint));
        Assert.Equal(Game.Handle, Resolve(target, Game));
        Assert.Null(target.ResolutionHint);
    }

    [Fact]
    public void FragmentAloneNeverRebindsAnotherDocument()
    {
        var target = Profile();
        var other = Game with { Title = "Private - Game Launcher" };
        Assert.Equal(IntPtr.Zero, Resolve(target, other));
        target.WindowTitle = "";
        Assert.Equal(IntPtr.Zero, Resolve(target, other with { Title = "" }));
        Assert.Equal(IntPtr.Zero, Resolve(target, other));
    }

    [Fact]
    public void UniqueExactMatchPinsOwnerAndAllowsLiveTitleChanges()
    {
        var target = Profile();
        var other = Game with { Handle = 23, Title = "Another - Game Launcher" };
        Assert.Equal(Game.Handle, Resolve(target, other, Game, Game with { Handle = 13, Visible = false }));
        Assert.Equal((19L, 411, 23u), (target.LastKnownHwnd, target.ProcessId, target.WindowThreadId));
        Assert.Equal(Game.Handle, Resolve(target, Game with { Title = "A (60 FPS) - Game Launcher" }));
        Assert.Equal(IntPtr.Zero, Resolve(target, Game with { Title = "Unrelated" }));
    }

    [Theory]
    [InlineData("new-pid")]
    [InlineData("new-thread")]
    [InlineData("hidden")]
    [InlineData("child")]
    [InlineData("new-process-name")]
    [InlineData("new-class")]
    [InlineData("retired-handle")]
    public void LiveBindingDoesNotMigrateToAnotherMatchingWindow(string reason)
    {
        var target = Profile(picked: true);
        var stale = reason switch
        {
            "new-pid" => Game with { ProcessId = 414 },
            "new-thread" => Game with { ThreadId = 27 },
            "hidden" => Game with { Visible = false },
            "child" => Game with { Root = false },
            "new-process-name" => Game with { ProcessName = "Other.exe" },
            "new-class" => Game with { ClassName = "OtherClass" },
            _ => Game with { Handle = 33 }
        };
        Assert.Equal(IntPtr.Zero, Resolve(target, stale, Game with { Handle = 44 }));
        Assert.Equal((19L, 411, 23u), (target.LastKnownHwnd, target.ProcessId, target.WindowThreadId));
        Assert.False(string.IsNullOrWhiteSpace(target.ResolutionHint));
        Assert.Equal(Game.Handle, Resolve(target, Game));
        Assert.Null(target.ResolutionHint);
    }

    [Fact]
    public void RejectStudioItselfButAllowPracticeRoomInAnotherProcess()
    {
        var target = Profile();
        target.ProcessName = "BackgroundAutomationStudio.exe";
        var studio = Game with { ProcessId = Environment.ProcessId, ProcessName = target.ProcessName };
        Assert.Equal(IntPtr.Zero, Resolve(target, studio));
        var practice = studio with { Handle = 51, ProcessId = Environment.ProcessId + 1 };
        Assert.Equal(practice.Handle, Resolve(target, studio, practice));
        Assert.Equal(practice.ProcessId, target.ProcessId);
    }

    [Fact]
    public void IncompleteEnumerationOrNewOwnerBeforeCommitNeverBecomesASelection()
    {
        var target = Profile();
        Assert.Equal(IntPtr.Zero, WindowManager.ResolveDesktop(target, _ => Game, visit => { visit(Game.Handle); return false; }));
        var count = 0;
        Assert.Equal(IntPtr.Zero, WindowManager.ResolveDesktop(target, _ => ++count == 1 ? Game : Game with { ProcessId = 1 },
            visit => visit(Game.Handle)));
        Assert.Equal(0L, target.LastKnownHwnd);
    }
}
