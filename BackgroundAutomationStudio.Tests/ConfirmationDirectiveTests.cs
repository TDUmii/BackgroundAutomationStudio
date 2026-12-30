using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ConfirmationDirectiveTests
{
    private const string ColorWait = "WAIT_COLOR #46E6A1 9 240 12000 100 APPEAR 574 120 86 36";
    private const string ImageWait = "WAIT_IMAGE 88 5000 150 DISAPPEAR 1 2 30 40 \"mẫu.png\" AQID";
    private const string ColorClick = "CLICK_COLOR #FFB53E 8 300 6000 120 LEFT -5 2 589 259 58 58";
    private const string ImageClick = "CLICK_IMAGE 90 6000 150 RIGHT -3 7 1 2 30 40 \"mẫu.png\" AQU=";
    private readonly ScriptParser _parser = new();

    [Theory]
    [InlineData(ColorWait)]
    [InlineData(ImageWait)]
    [InlineData(ColorClick)]
    [InlineData(ImageClick)]
    public void AllFourVisualStepsPreserveTheCountDelayNoteAndDisabledState(string command)
    {
        foreach (var language in new[] { "en", "vi" })
        foreach (var count in new[] { 1, 2, 3, 4, 5 })
        {
            var input = $"# DELAY 75\n  # cOnFiRm\t{count}\n# NOTE Kiểm tra\n# DISABLED {command}\n{ColorWait}";
            var parsed = _parser.Parse(input, language);
            Assert.True(parsed.IsValid, string.Join("\n", parsed.Errors));
            Assert.Equal(2, parsed.Actions.Count);
            var first = Assert.IsAssignableFrom<VisualScanAction>(parsed.Actions[0]);
            Assert.False(first.Enabled);
            Assert.Equal(75, first.DelayBefore);
            Assert.Equal("Kiểm tra", first.Note);
            Assert.Equal(count, first.Confirmations);
            Assert.Equal(1, Assert.IsType<WaitForColorAction>(parsed.Actions[1]).Confirmations);
            var serialized = _parser.Serialize(parsed.Actions);
            Assert.Equal(count == 1 ? 0 : 1, serialized.Split("# CONFIRM ").Length - 1);
            if (count > 1) Assert.Contains($"# CONFIRM {count}{Environment.NewLine}", serialized);
            var restored = _parser.Parse(serialized, language);
            Assert.True(restored.IsValid);
            Assert.Equal(count, Assert.IsAssignableFrom<VisualScanAction>(restored.Actions[0]).Confirmations);
            Assert.Equal(serialized, _parser.Serialize(restored.Actions));
        }
    }

    [Theory]
    [InlineData("# CONFIRM", 10)]
    [InlineData("# CONFIRM 0", 11)]
    [InlineData("# CONFIRM 6", 11)]
    [InlineData("# CONFIRM 25", 11)]
    [InlineData("# CONFIRM 1.5", 11)]
    [InlineData("# CONFIRM -2", 11)]
    [InlineData("# CONFIRM +2", 11)]
    [InlineData("# CONFIRM 2x", 11)]
    [InlineData("# CONFIRM=2", 10)]
    [InlineData("# CONFIRM: 2", 10)]
    [InlineData("# CONFIRM2", 10)]
    [InlineData("# CONFIRM 2  3", 14)]
    [InlineData("# CONFIRM 2\tsecret", 13)]
    [InlineData("# CONFIRM # NOTE", 11)]
    public void MalformedDirectivesReportTheRealColumnAndDoNotProduceAnUnconfirmedAction(
        string directive, int column)
    {
        var input = $"WAIT 10\r\n  {directive}\r\n{ImageClick}\r\n{ColorWait}";
        foreach (var language in new[] { "vi", "en" })
        {
            var parsed = _parser.Parse(input, language);
            var error = Assert.Single(parsed.Errors);
            Assert.Equal((2, 2 + column), (error.Line, error.Column));
            Assert.Contains(language == "vi" ? "số nguyên" : "count", error.Message);
            Assert.DoesNotContain("secret", error.Message);
            Assert.Collection(parsed.Actions, a => Assert.IsType<WaitAction>(a),
                a => Assert.Equal(1, Assert.IsType<WaitForColorAction>(a).Confirmations));
        }
    }

    [Theory]
    [InlineData("# CONFIRM 2\n# NOTE unfinished")]
    [InlineData("# CONFIRM 2\nWAIT 10")]
    [InlineData("# CONFIRM 2\n# DISABLED KEY W")]
    [InlineData("# CONFIRM 1\nCALL \"loop\"")]
    [InlineData("# CONFIRM 2\nCLICK 30 30")]
    [InlineData("# CONFIRM 3\n# WITH_KEYS W\n# DRAG_POINT 100 20 30\nDRAG 10 10 30 50 200")]
    public void DirectiveMustBeFollowedByAVisualStep(string input)
    {
        var parsed = _parser.Parse("\n  " + input, "vi");
        var error = Assert.Single(parsed.Errors);
        Assert.Equal((2, 3), (error.Line, error.Column));
        Assert.Contains("ảnh hay màu", error.Message);
        Assert.Empty(parsed.Actions);
    }

    [Fact]
    public void DuplicateIsNeverSilentlyOverriddenAndDoesNotCarryIntoTheNextInstruction()
    {
        var input = $"# CONFIRM 4\n# NOTE Xin chào\n   #CONFIRM 2\n{ColorClick}\n{ColorWait}";
        var parsed = _parser.Parse(input, "en");
        var error = Assert.Single(parsed.Errors);
        Assert.Equal((3, 4), (error.Line, error.Column));
        Assert.Contains("Only one", error.Message);
        Assert.Equal(1, Assert.IsType<WaitForColorAction>(Assert.Single(parsed.Actions)).Confirmations);
    }

    [Theory]
    [InlineData("WAIT_COLOR broken")]
    [InlineData("NOPE")]
    [InlineData("# DISABLED CLICK_IMAGE bad")]
    public void AFailedStatementConsumesAllItsPendingDirectives(string invalid)
    {
        var parsed = _parser.Parse($"# CONFIRM 3\n# DELAY 10\n# NOTE Old\n{invalid}\n{ImageClick}");
        Assert.Equal(4, Assert.Single(parsed.Errors).Line);
        var next = Assert.IsType<ClickImageAction>(Assert.Single(parsed.Actions));
        Assert.Equal((1, 0, ""), (next.Confirmations, next.DelayBefore, next.Note));
    }

    [Theory]
    [InlineData(ColorWait + " HOLD W")]
    [InlineData("WAIT_IMAGE 90 1500 150 APPEAR 10 10 20 20 HOLD W \"x\" AQID")]
    public void AVisualHoldCanOnlyUseTheDefaultCount(string command)
    {
        var parsed = _parser.Parse($"  # CONFIRM 2\n# DISABLED {command}\n{ColorClick}", "vi");
        var error = Assert.Single(parsed.Errors);
        Assert.Equal((1, 13), (error.Line, error.Column));
        Assert.Contains("giữ phím", error.Message);
        Assert.Equal(1, Assert.IsType<ClickColorAction>(Assert.Single(parsed.Actions)).Confirmations);
        var plain = _parser.Parse("# CONFIRM 1\n" + command);
        Assert.True(plain.IsValid);
        Assert.Equal("W", Assert.IsAssignableFrom<IVisualKeyWait>(Assert.Single(plain.Actions)).HoldKeys);
        Assert.DoesNotContain("# CONFIRM", _parser.Serialize(plain.Actions));
    }

    [Theory]
    [InlineData(0, 2, false)]
    [InlineData(99, 2, false)]
    [InlineData(100, 2, false)]
    [InlineData(101, 2, true)]
    [InlineData(400, 5, false)]
    [InlineData(401, 5, true)]
    public void TimeoutMustAllowAllAdditionalIntervals(int timeout, int count, bool valid)
    {
        var parsed = _parser.Parse($"# CONFIRM {count}\nCLICK_COLOR #AAAAAA 5 40 {timeout} 100 LEFT 0 0 0 0 0 0", "en");
        Assert.Equal(valid, parsed.IsValid);
        if (valid)
            Assert.Equal(count, Assert.IsType<ClickColorAction>(Assert.Single(parsed.Actions)).Confirmations);
        else
        {
            var issue = Assert.Single(parsed.Errors);
            Assert.Equal((1, 11), (issue.Line, issue.Column));
            Assert.Contains("timeout", issue.Message);
            Assert.Contains($"{(count - 1) * 100} ms", issue.Message);
            Assert.Empty(parsed.Actions);
        }
    }

    [Fact]
    public void TimingGuidanceUsesTheParserLanguageAndTheStepInterval()
    {
        var parsed = _parser.Parse("# CONFIRM 4\nWAIT_IMAGE 95 870 290 APPEAR 0 0 0 0 \"a\" AQID", "vi");
        var issue = Assert.Single(parsed.Errors);
        Assert.Contains("thời gian chờ trên 870 ms", issue.Message);
        Assert.StartsWith("Dòng 1, cột 11", issue.ToString());
    }

    [Fact]
    public void CommentsStillWorkAndWaypointsKeepTheirOriginalScope()
    {
        var parsed = _parser.Parse($"# Confirmed by tester\n#   CONFIRM 3\n# NOTE Demo\n\n{ColorClick}\n" +
            "# WITH_KEYS W\n# DRAG_POINT 75 10 15\nDRAG 0 0 40 30 300");
        Assert.True(parsed.IsValid);
        Assert.Equal(3, Assert.IsType<ClickColorAction>(parsed.Actions[0]).Confirmations);
        var drag = Assert.IsType<DragAction>(parsed.Actions[1]);
        Assert.Equal("W", drag.HeldKeys);
        Assert.Equal(new DragWaypoint(75, 10, 15), Assert.Single(drag.Waypoints!));
    }
}
