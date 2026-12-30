using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ScriptLineSafetyTests
{
    private readonly ScriptParser _parser = new();

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\f")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void MultilineNotesDoNotAddCommandsOrChangeWhichRowIsEnabled(string separator)
    {
        var script = _parser.Serialize([
            new WaitAction { Note = $"Chờ{separator}KEY A{separator}# DELAY 500", Enabled = false, Milliseconds = 25 },
            new WaitAction { Note = $"Next{separator}WAIT 99", Milliseconds = 50 }
        ]);
        var result = _parser.Parse(script + "\nWAIT 75", "vi");
        Assert.True(result.IsValid, string.Join("\n", result.Errors));
        Assert.Equal(3, result.Actions.Count);
        Assert.False(result.Actions[0].Enabled);
        Assert.Equal("Chờ KEY A # DELAY 500", result.Actions[0].Note);
        Assert.Equal("Next WAIT 99", result.Actions[1].Note);
        Assert.All(result.Actions, action => Assert.Equal(0, action.DelayBefore));
        Assert.Equal(new[] { 50, 75 }, WorkflowFunctionExpander.Expand(result.Actions, [])
            .Select(action => Assert.IsType<WaitAction>(action).Milliseconds));
    }

    [Theory]
    [InlineData("\f", "\\f")]
    [InlineData("\u0085", "\\u0085")]
    [InlineData("\u2028", "\\u2028")]
    [InlineData("\u2029", "\\u2029")]
    public void QuotedTextFunctionAndTemplateNamesKeepSeparatorsAndLiteralEscapes(string separator, string escape)
    {
        var value = $"Đổi \"màu\"{separator}A{escape}\\{separator}B🐾";
        var script = _parser.Serialize([
            new TypeTextAction { Text = value },
            new CallFunctionAction { FunctionName = value },
            new WaitForImageAction { TemplatePng = [1, 2], TemplateName = value, Enabled = false }
        ]);
        Assert.DoesNotContain(separator, script);
        Assert.Contains("\\" + escape, script);
        foreach (var language in new[] { "en", "vi" })
        {
            var result = _parser.Parse(script, language);
            Assert.True(result.IsValid, string.Join("\n", result.Errors));
            Assert.Equal(value, Assert.IsType<TypeTextAction>(result.Actions[0]).Text);
            Assert.Equal(value, Assert.IsType<CallFunctionAction>(result.Actions[1]).FunctionName);
            Assert.Equal(value, Assert.IsType<WaitForImageAction>(result.Actions[2]).TemplateName);
            Assert.Equal(script, _parser.Serialize(result.Actions));
        }
    }

    [Theory]
    [InlineData("\\u")]
    [InlineData("\\u202")]
    [InlineData("\\u202a")]
    [InlineData("\\uD800")]
    [InlineData("\\u0000")]
    public void UnsupportedEscapeStillFailsAtTheBackslash(string sequence)
    {
        var result = _parser.Parse($"TYPE \"A{sequence}\"\nWAIT 12");
        var error = Assert.Single(result.Errors);
        Assert.Equal((1, 8), (error.Line, error.Column));
        Assert.IsType<WaitAction>(Assert.Single(result.Actions));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    public void MalformedBareTokensCannotIntroduceAnEnabledStatement(string separator)
    {
        var script = _parser.Serialize([
            new KeyPressAction { KeyName = $"W{separator}WAIT 100", Enabled = false },
            new KeyHoldAction { KeyName = $"W 100{separator}WAIT", Enabled = false },
            new WaitForColorAction { ColorHex = $"#ABC123{separator}KEY A", Enabled = false },
            new ClickColorAction { ColorHex = $"#ABC123{separator}KEY A", Enabled = false }
        ]);
        var result = _parser.Parse(script);
        Assert.False(result.IsValid);
        Assert.DoesNotContain(result.Actions, step => step.Enabled);
        Assert.Equal(4, script.Split(Environment.NewLine).Length);
    }
}
