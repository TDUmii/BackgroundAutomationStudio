using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualKeyWaitPersistenceTests
{
    private const string Color = "WAIT_COLOR #4488AA 4 15 5000 150 APPEAR 1 2 10 20";
    private const string Image = "WAIT_IMAGE 90 2500 125 DISAPPEAR 9 7 11 10";
    private static ScriptParseResult Parse(string code, string lang = "en") => new ScriptParser().Parse(code, lang);

    [Fact]
    public void LegacyCommandsAndJsonDoNotOptIntoInput()
    {
        var code = Color + Environment.NewLine + Image + " \"HOLD W\" AQID";
        var parsed = Parse(code);
        Assert.True(parsed.IsValid);
        Assert.Equal(code, new ScriptParser().Serialize(parsed.Actions));
        foreach (var row in parsed.Actions)
        {
            var wait = Assert.IsAssignableFrom<IVisualKeyWait>(row);
            Assert.Null(wait.HoldKeys);
            wait.HoldKeys = "  ";
            Assert.Null(wait.HoldKeys);
            Assert.DoesNotContain("holdKeys", JsonSerializer.Serialize(row, ProjectService.JsonOptions));
            VisualKeyWait.Validate(row, PlaybackModes.Automatic);
        }
        Assert.False(typeof(IVisualKeyWait).IsAssignableFrom(typeof(ClickColorAction)));
        Assert.False(typeof(IVisualKeyWait).IsAssignableFrom(typeof(ClickImageAction)));
        Assert.True(Parse(Color.Replace("5000", "0")).IsValid);
    }

    [Fact]
    public void HeldWait_RoundTripsInBothCommandsNotesDisabledStepsAndFunctions()
    {
        var code = $"# NOTE Name\n# DELAY 50\n# DISABLED {Color} hold shift + W\n{Image} HOLD ctrl+d \"A \\\"quoted\\\" HOLD\" AQID";
        var parsed = Parse(code);
        Assert.True(parsed.IsValid, string.Join(Environment.NewLine, parsed.Errors));
        var color = Assert.IsType<WaitForColorAction>(parsed.Actions[0]);
        var image = Assert.IsType<WaitForImageAction>(parsed.Actions[1]);
        Assert.Equal(("SHIFT+W", false, 50, "Name"), (color.HoldKeys, color.Enabled, color.DelayBefore, color.Note));
        Assert.Equal(("CTRL+D", "A \"quoted\" HOLD", true), (image.HoldKeys, image.TemplateName, image.WaitForDisappear));
        Assert.Equal(new byte[] { 1, 2, 3 }, image.TemplatePng);
        var output = new ScriptParser().Serialize(parsed.Actions);
        Assert.Contains($"# DISABLED {Color} HOLD SHIFT+W", output);
        Assert.Contains($"{Image} HOLD CTRL+D \"A \\\"quoted\\\" HOLD\" AQID", output);
        Assert.Equal(output, new ScriptParser().Serialize(Parse(output).Actions));

        var project = new AutomationProject { Actions = [color], Functions = [new AutomationFunction { Actions = [image] }] };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, ProjectService.JsonOptions);
        var restored = ProjectIntegrity.Read(bytes, default);
        Assert.Equal("SHIFT+W", Assert.IsType<WaitForColorAction>(Assert.Single(restored.Actions)).HoldKeys);
        var item = Assert.IsType<WaitForImageAction>(Assert.Single(Assert.Single(restored.Functions).Actions));
        Assert.Equal("CTRL+D", item.HoldKeys);
        Assert.Equal(image.TemplatePng, item.TemplatePng);
        Assert.Contains("CTRL+D", item.Summary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeldWait_CloneAdaptHistoryAndPropertyNotificationsKeepTheGesture(bool image)
    {
        AutomationAction action = image ? new WaitForImageAction { TemplatePng = [1, 2, 3] } : new WaitForColorAction();
        var notifications = new List<string?>();
        action.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        var history = new WorkflowHistory();
        history.Reset([action]);
        var before = history.RetainedBytes;
        ((IVisualKeyWait)action).HoldKeys = " rShift+w ";
        Assert.Contains(nameof(IVisualKeyWait.HoldKeys), notifications);
        Assert.Contains(nameof(AutomationAction.Summary), notifications);
        Assert.True(history.Capture([action]));
        Assert.False(history.Capture([action]));
        Assert.True(history.RetainedBytes > before);
        Assert.Equal("RSHIFT+W", Assert.IsAssignableFrom<IVisualKeyWait>(action.Clone()).HoldKeys);
        var adapted = ClientGeometry.Adapt(action, new WindowTarget
        {
            ScaleToClient = true, ReferenceClientWidth = 640, ReferenceClientHeight = 480
        }, 1280, 960);
        Assert.Equal("RSHIFT+W", Assert.IsAssignableFrom<IVisualKeyWait>(adapted).HoldKeys);
        Assert.True(history.TryUndo(out var previous));
        Assert.Null(Assert.IsAssignableFrom<IVisualKeyWait>(Assert.Single(previous)).HoldKeys);
        Assert.True(history.TryRedo(out var later));
        Assert.Equal("RSHIFT+W", Assert.IsAssignableFrom<IVisualKeyWait>(Assert.Single(later)).HoldKeys);
    }

    [Theory]
    [InlineData("HOLD")]
    [InlineData("HOLD W+W")]
    [InlineData("HOLD CTRL+LCTRL")]
    [InlineData("HOLD SHIFT++W")]
    [InlineData("HOLD X Y")]
    [InlineData("HOLD A HOLD B")]
    [InlineData("HOLD W 200")]
    [InlineData("HOLD NONE")]
    [InlineData("KEY W")]
    public void InvalidHoldsFailOnTheOriginalLineWithoutLeakingToTheNextStep(string suffix)
    {
        foreach (var statement in new[] { Color + " " + suffix, Image + " " + suffix + " \"frame\" AQID" })
        {
            var code = $"# NOTE test\n    {statement}\nWAIT 15";
            var english = Parse(code);
            var error = Assert.Single(english.Errors);
            var vietnamese = Assert.Single(Parse(code, "vi").Errors);
            Assert.Equal(2, error.Line);
            Assert.Equal((error.Line, error.Column), (vietnamese.Line, vietnamese.Column));
            Assert.True(error.Column > 13);
            Assert.NotEqual(error.Message, vietnamese.Message);
            Assert.IsType<WaitAction>(Assert.Single(english.Actions));
        }
    }

    [Theory]
    [InlineData("CLICK_COLOR #4488AA 4 15 5000 150 LEFT 0 0 1 2 10 20 HOLD W")]
    [InlineData("CLICK_IMAGE 90 2500 125 LEFT 0 0 9 7 11 10 HOLD W \"A\" AQID")]
    [InlineData("# CONTINUE_KEYS\n" + Color + " HOLD W")]
    [InlineData("# WITH_KEYS W\n" + Color)]
    [InlineData(Image + " HOLD W\"A\" AQID")]
    [InlineData(Image + " \"A\" AQID HOLD W")]
    [InlineData(Color + " HOLD W # NOTE text")]
    public void AmbiguousOrMisplacedHoldsNeverParseAsOrdinaryWaitOrClick(string command) =>
        Assert.False(Parse(command).IsValid);

    [Fact]
    public void DiagnosticsDoNotExposeLargePasteOrEmbeddedText()
    {
        var paste = new string('Z', 500_000);
        var invalid = Parse("  " + Image + " HOLD " + paste + " \"private name\" AQID", "vi");
        var error = Assert.Single(invalid.Errors);
        Assert.Equal(2 + Image.Length + " HOLD ".Length + 1, error.Column);
        Assert.DoesNotContain("private", error.Message);
        Assert.DoesNotContain("ZZZZ", error.Message);
        Assert.True(error.Message.Length < 130);
        var injection = new WaitForColorAction { HoldKeys = "W\nKEY X" };
        Assert.Throws<InvalidOperationException>(() => new ScriptParser().Serialize([injection]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(149)]
    [InlineData(150)]
    public void HeldTimeoutMustAllowAnotherObservation(int timeout)
    {
        var command = Color.Replace("5000", timeout.ToString()) + " HOLD W";
        var error = Assert.Single(Parse(command).Errors);
        Assert.Equal(command.IndexOf($" {timeout} 150", StringComparison.Ordinal) + 2, error.Column);
        Assert.Contains("timeout", error.Message);
        Assert.Contains("chu kỳ", Assert.Single(Parse(command, "vi").Errors).Message);
        var action = new WaitForColorAction { TimeoutMilliseconds = timeout, HoldKeys = "W" };
        Assert.Throws<InvalidOperationException>(() => VisualKeyWait.Validate(action));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([action], null, null, default, PlaybackModes.GameForeground));
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Validate(new AutomationProject { Actions = [action] }, default));
    }

    [Theory]
    [InlineData("""{"$type":"waitForImage","holdKeys":"W"}""")]
    [InlineData("""{"$type":"waitForColor","holdKeys":"W","timeoutMilliseconds":0}""")]
    [InlineData("""{"$type":"waitForColor","timeoutMilliseconds":3600001,"holdKeys":"W"}""")]
    [InlineData("""{"$type":"waitForColor","timeoutMilliseconds":1000,"holdKeys":"W+W"}""")]
    [InlineData("""{"$type":"waitForColor","timeoutMilliseconds":1000,"holdKeys":"W","HoldKeys":"A"}""")]
    [InlineData("""{"$type":"clickImage","timeoutMilliseconds":1000,"holdKeys":"W"}""")]
    [InlineData("""{"$type":"clickColor","timeoutMilliseconds":1000,"holdKeys":"W"}""")]
    [InlineData("""{"$type":"keyHold","timeoutMilliseconds":1000,"holdKeys":"W"}""")]
    public void AmbiguousProjectFieldsAreRejectedBeforeDefaultsAreApplied(string item)
    {
        var bytes = Encoding.UTF8.GetBytes("{\"version\":1,\"actions\":[" + item + "]}");
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(bytes, default));
    }

    [Theory]
    [InlineData(PlaybackModes.Automatic)]
    [InlineData(PlaybackModes.Win32Messages)]
    [InlineData(PlaybackModes.UiAutomation)]
    [InlineData("unknown")]
    public async Task NonGameEnginesFailBeforeResolvingOrActivatingAnyWindow(string mode)
    {
        var rows = new AutomationAction[] { new KeyPressAction { KeyName = "A" }, new WaitForColorAction { HoldKeys = "W+D" } };
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate(rows, null, null, default, mode));
        using var runner = new BackgroundAutomationRunner(new NoWindows(), () => mode);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(new WindowTarget(), rows, PlaybackRunOptions.Count(1)));
        Assert.False(runner.IsRunning);
    }

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public void OnlyGameModesPassPreflight(string mode)
    {
        WorkflowPreflight.Validate([new WaitForColorAction { HoldKeys = "W+D" }], null, null, default, mode);
        VisualKeyWait.Validate(new WaitForImageAction { HoldKeys = "ALT+SPACE" }, mode);
        Assert.Throws<InvalidOperationException>(() => VisualKeyWait.Validate(new WaitForImageAction { HoldKeys = "CTRL+LCTRL" }, mode));
    }

    [Fact]
    public void HeldWaitBreaksLinkedHoldsAndRestoresTheGameKeyGap()
    {
        var wait = new WaitForColorAction { HoldKeys = "W+SHIFT" };
        var key = new KeyHoldAction { KeyName = "SHIFT+W", ContinueKeys = true };
        PlaybackSteps steps = [key, wait, key];
        Assert.Null(GameHoldSequence.Read(steps, 0, default));
        Assert.Null(GameHoldSequence.Read(steps, 1, default));
        Assert.Equal(30, BackgroundAutomationRunner.RepeatGap(key, wait, 60, TimeSpan.Zero));
        Assert.Equal(30, BackgroundAutomationRunner.RepeatGap(wait, new KeyPressAction { KeyName = "W" }, 60, TimeSpan.Zero));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(wait, new KeyPressAction { KeyName = "A" }, 60, TimeSpan.Zero));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(wait, key, 60, TimeSpan.FromMilliseconds(45)));
    }

    private sealed class NoWindows : IWindowManager
    {
        public WindowTarget GetTarget(IntPtr hwnd) => throw new NotSupportedException();
        public IntPtr Resolve(WindowTarget target) => throw new NotSupportedException("Live windows must not be queried in this test.");
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new NotSupportedException();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => throw new NotSupportedException();
        public void Activate(IntPtr hwnd) => throw new NotSupportedException();
        public bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint) => throw new NotSupportedException();
    }
}
