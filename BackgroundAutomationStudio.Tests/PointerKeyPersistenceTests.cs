using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class PointerKeyPersistenceTests
{
    private static string Json(AutomationAction row) =>
        JsonSerializer.Serialize(row, ProjectService.JsonOptions);

    [Fact]
    public void MissingGestureFieldsPreserveLegacyProjectAndScript()
    {
        var bytes = Encoding.UTF8.GetBytes("""{"version":1,"actions":[{"$type":"drag","startX":2,"endY":9,"milliseconds":190},{"$type":"click","clientX":3,"clientY":7}]}""");
        var project = ProjectIntegrity.Read(bytes, default);
        foreach (var step in project.Actions.Cast<GamePointerAction>())
        {
            Assert.False(step.ContinueKeys);
            Assert.False(step.HasKeyGesture);
            Assert.Null(step.HeldKeys);
            var json = Json(step);
            Assert.DoesNotContain("heldKeys", json);
            Assert.DoesNotContain("continueKeys", json);
            Assert.DoesNotContain("keyChanges", json);
            Assert.DoesNotContain("hasKeyGesture", json);
        }
        Assert.DoesNotContain("#", new ScriptParser().Serialize(project.Actions));
    }

    [Fact]
    public void DragKeyChangesSurviveJsonDslCloneGeometryAndHistoryWithoutAliasing()
    {
        var original = new DragKeyChange[] { new(12, "W+D"), new(20, null), new(30, "RCTRL") };
        var drag = new DragAction
        {
            StartX = 20, StartY = 30, EndX = 90, EndY = 120, Milliseconds = 100, HeldKeys = "w",
            KeyChanges = original, ContinueKeys = true, Note = "Động tác", DelayBefore = 55, Enabled = false
        };
        var clone = Assert.IsType<DragAction>(drag.Clone());
        var history = new WorkflowHistory();
        history.Reset([drag]);
        original[0] = new(13, "X");
        Assert.Equal("W+D", drag.KeyChanges![0].Keys);
        Assert.NotSame(clone.KeyChanges, drag.KeyChanges);
        Assert.Equal(drag.KeyChanges, clone.KeyChanges);
        Assert.True(clone.ContinueKeys);
        var mapped = Assert.IsType<DragAction>(ClientGeometry.Adapt(drag, new WindowTarget
        {
            ScaleToClient = true, ReferenceClientWidth = 500, ReferenceClientHeight = 400
        }, 1000, 800));
        Assert.Equal(40, mapped.StartX);
        Assert.Equal(drag.KeyChanges, mapped.KeyChanges);
        Assert.Equal("W", mapped.HeldKeys);
        var parser = new ScriptParser();
        var script = parser.Serialize([drag]);
        Assert.Contains("# WITH_KEYS W", script);
        Assert.Contains("# DRAG_KEYS 20 NONE", script);
        Assert.Contains("# DISABLED DRAG", script);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid, script);
        Assert.Equal(script, parser.Serialize(parsed.Actions));
        var project = new AutomationProject { Actions = [drag] };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, ProjectService.JsonOptions);
        var reread = Assert.IsType<DragAction>(Assert.Single(ProjectIntegrity.Read(bytes, default).Actions));
        Assert.Equal(Json(drag), Json(reread));
        drag.KeyChanges = [new(15, "D")];
        Assert.True(history.Capture([drag]));
        drag.HeldKeys = "CTRL";
        Assert.True(history.Capture([drag]));
        drag.ContinueKeys = false;
        Assert.True(history.Capture([drag]));
        Assert.True(history.TryUndo(out var prior));
        Assert.True(Assert.IsType<DragAction>(Assert.Single(prior)).ContinueKeys);
        Assert.True(history.TryUndo(out prior));
        Assert.Equal("W", Assert.IsType<DragAction>(Assert.Single(prior)).HeldKeys);
        Assert.True(history.TryUndo(out prior));
        Assert.Equal(Json(reread), Json(Assert.Single(prior)));
    }

    [Theory]
    [InlineData("  # WITH_KEYS W\nWAIT 10", 1)]
    [InlineData("# WITH_KEYS W\n# WITH_KEYS D\nCLICK 1 1", 2)]
    [InlineData("# WITH_KEYS W+W\nRIGHT_CLICK 2 3", 1)]
    [InlineData("# WITH_KEYS LCTRL+CTRL\nMOVE 2 3", 1)]
    [InlineData("# WITH_KEYS\nMOVE 3 4", 1)]
    [InlineData("# WITH_KEYS W", 1)]
    [InlineData("# DRAG_KEYS 10 W\nCLICK 1 1", 1)]
    [InlineData("# DRAG_KEYS 0 A\nDRAG 1 2 3 4 50", 1)]
    [InlineData("# DRAG_KEYS -1 A\nDRAG 1 2 3 4 50", 1)]
    [InlineData("# DRAG_KEYS 51 A\nDRAG 1 2 3 4 50", 1)]
    [InlineData("# DRAG_KEYS 50 A\nDRAG 1 2 3 4 50", 1)]
    [InlineData("# DRAG_KEYS 2 A\n# DRAG_KEYS 2 D\nDRAG 1 2 3 4 50", 2)]
    [InlineData("# DRAG_KEYS 2 A\n# DRAG_KEYS 1 D\nDRAG 1 2 3 4 50", 2)]
    [InlineData("# DRAG_KEYS 2 NONE\nDRAG 1 2 3 4 50", 1)]
    [InlineData("# WITH_KEYS SHIFT+W\n# DRAG_KEYS 1 W+LSHIFT\nDRAG 1 2 3 4 99", 2)]
    [InlineData("# CONTINUE_KEYS\nCLICK 1 1", 1)]
    public void InvalidDirectivesReportTheCorrectLineInBothLanguages(string command, int line)
    {
        var parser = new ScriptParser();
        var en = Assert.Single(parser.Parse(command, "en").Errors);
        var vi = Assert.Single(parser.Parse(command, "vi").Errors);
        Assert.Equal(line, vi.Line);
        Assert.Equal((vi.Line, vi.Column), (en.Line, en.Column));
        Assert.NotEqual(en.Message, vi.Message);
    }

    [Fact]
    public void ParserNeverEchoesUntrustedPayloadOrCarriesPastAnInvalidStatement()
    {
        var script = "# WITH_KEYS " + new string('Q', 300_000) + "\nCLICK 1 1\n# WITH_KEYS W\nBAD\nMOVE 7 7";
        var parsed = new ScriptParser().Parse(script);
        Assert.Equal(2, parsed.Errors.Count);
        Assert.All(parsed.Errors, error => Assert.DoesNotContain("QQQQ", error.ToString()));
        Assert.All(parsed.Actions.Cast<GamePointerAction>(), action => Assert.False(action.HasKeyGesture));
    }

    [Fact]
    public void PreflightRejectsEveryMalformedSegmentBeforeAnEarlierValidActionCanBeSent()
    {
        foreach (var row in new GamePointerAction[]
        {
            new ClickAction { ContinueKeys = true },
            new ScrollAction { HeldKeys = "ALT+LALT" },
            new DragAction { KeyChanges = [null!] },
            new DragAction { KeyChanges = [new(0, "W")] },
            new DragAction { KeyChanges = [new(120, "W"), new(110, "D")] },
            new DragAction { HeldKeys = "LSHIFT", KeyChanges = [new(1, "SHIFT")] },
            new DragAction { HeldKeys = "W", KeyChanges = [new(1, "X+X")] },
            new DragAction { Milliseconds = 40, KeyChanges = [new(40, "W")] }
        })
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                WorkflowPreflight.Validate([new KeyPressAction(), row], null, null, default, PlaybackModes.GameForeground));
            Assert.Contains("2", error.Message);
            Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Validate(new AutomationProject { Actions = [row] }, default));
        }
        var valid = new ClickAction { HeldKeys = "CTRL" };
        WorkflowPreflight.Validate([valid], null, null, default, PlaybackModes.GameBackground);
        WorkflowPreflight.Validate([valid], null, null, default, PlaybackModes.GameForeground);
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([valid], null, null, default, PlaybackModes.Automatic));
        WorkflowPreflight.Validate([new ClickAction()], null, null, default, PlaybackModes.Automatic);
    }
}
