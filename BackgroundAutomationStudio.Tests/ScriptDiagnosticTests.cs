using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ScriptDiagnosticTests
{
    private readonly ScriptParser _parser = new();

    [Theory]
    [InlineData("  CLICK 42 bad", "bad", "Tọa độ Y")]
    [InlineData("\t# DISABLED  CLICK    bad\t17", "bad", "Tọa độ X")]
    [InlineData("  # DELAY \t-5", "-5", "mili giây")]
    [InlineData(" DRAAG 0 0 1 1 15", "DRAAG", "Không nhận ra lệnh")]
    [InlineData("DRAG 0 12 4 wrong 50", "wrong", "thời gian kéo")]
    [InlineData(" DRAG 0 12 -4 65 50", "-4", "không được âm")]
    [InlineData("SCROLL 10 30 -12001", "-12001", "Mức cuộn")]
    [InlineData("MOVE -1 7", "-1", "di chuyển")]
    [InlineData("HOLD SHIFT + W + BAD 150", "BAD", "Không hỗ trợ phím")]
    [InlineData("KEY CTRL+LCTRL", "LCTRL", "tổ hợp")]
    [InlineData("HOLD SHIFT+W \t-58", "-58", "Thời gian giữ phím")]
    [InlineData("WAIT -1", "-1", "Thời gian chờ")]
    [InlineData("CALL demo", "demo", "ngoặc kép")]
    [InlineData("TYPE \"Mẫu 🐾\\z\"", "\\z", "đặc biệt")]
    [InlineData("TYPE \"OK\"  unexpected", "unexpected", "ngoặc kép")]
    [InlineData(" WAIT_COLOR #004944 10 1 50 100 NOPE 0 0 0 0", "NOPE", "APPEAR")]
    [InlineData("CLICK_COLOR nothex 10 1 50 100 LEFT 0 0 0 0 0 0", "nothex", "Mã màu")]
    [InlineData("CLICK_COLOR #ff1133 10 1 50 100 LEFT 0 oo 0 0 0 0", "oo", "nhấp màu")]
    [InlineData("WAIT_IMAGE 85 1 49 APPEAR 0 0 0 0 \"crop.png\" YQ==", "49", "Chu kỳ quét")]
    [InlineData("CLICK_IMAGE 85 1 100 RIGHT -10001 0 0 0 0 0 \"crop.png\" YQ==", "-10001", "Độ lệch")]
    [InlineData("WAIT_IMAGE 101 50 100 APPEAR 0 0 0 0 \"i.png\" YQ==", "101", "Độ khớp")]
    [InlineData("WAIT_IMAGE 85 1 100 APPEAR 0 0 0 0 \"a.png\" QUJD$A==", "$", "Base64")]
    public void Diagnostics_UseActualOneBasedSourcePosition(string source, string offending, string translated)
    {
        var result = _parser.Parse("# test\r\nWAIT 10\n\n" + source, "vi");
        var error = Assert.Single(result.Errors);
        var column = source.IndexOf(offending, StringComparison.Ordinal) + 1;
        Assert.True(column > 0);
        Assert.Equal((4, column), (error.Line, error.Column));
        Assert.StartsWith($"Dòng 4, cột {column}: ", error.ToString());
        Assert.Contains(translated, error.Message);
        Assert.Single(result.Actions);
    }

    [Fact]
    public void EnglishFormattingRemainsCompatibleAndCoordinatesAreStillAvailable()
    {
        var error = Assert.Single(_parser.Parse("\r\n   KEY D+ZZZ", "en").Errors);
        Assert.Equal("Line 2: Unsupported key \"D+ZZZ\"", error.ToString());
        Assert.Equal((2, 10), (error.Line, error.Column));
        var (line, message) = error;
        Assert.Equal(2, line);
        Assert.Equal(error.Message, message);
        Assert.Equal("Line 5: Sample", new ScriptError(5, "Sample").ToString());
    }

    [Fact]
    public void MissingValuesPointAfterTheLastTokenAndDoNotConsumeTheNextLine()
    {
        var result = _parser.Parse("   CLICK 42\r\nKEY\rWAIT 55\n   # DELAY 5", "vi");
        Assert.Equal(new[] { (1, 12), (2, 4), (4, 4) }, result.Errors.Select(e => (e.Line, e.Column)));
        Assert.Equal(55, Assert.IsType<WaitAction>(Assert.Single(result.Actions)).Milliseconds);
    }

    [Theory]
    [InlineData("WAIT_IMAGE 90 400 50 APPEAR 0 0 0 0 ")]
    [InlineData("CLICK_IMAGE 90 400 50 LEFT -3 2 0 0 0 0 ")]
    public void ImageNameEscapes_AreNotMisreportedAsBase64Failures(string prefix)
    {
        var source = prefix + "\"SecretTemplate\\bad.png\" QUI=";
        var en = Assert.Single(_parser.Parse(source, "en").Errors);
        var vi = Assert.Single(_parser.Parse(source, "vi").Errors);
        Assert.Equal(source.IndexOf('\\') + 1, en.Column);
        Assert.Equal(en.Column, vi.Column);
        Assert.Contains("template name", en.Message);
        Assert.Contains("Tên ảnh mẫu", vi.Message);
        Assert.DoesNotContain("Base64", vi.Message);
        Assert.DoesNotContain("SecretTemplate", en.Message);
        Assert.DoesNotContain("SecretTemplate", vi.Message);
    }

    [Theory]
    [InlineData("TYPE \"private-sample\\x\"")]
    [InlineData("TYPE private-sample")]
    [InlineData("TYPE \"private-sample\\")]
    [InlineData("TYPE\"private-sample\"")]
    [InlineData("TYPE \"private-sample\" pasted")]
    [InlineData("CALL \"private-sample\\q\"")]
    public void MalformedTextDoesNotAppearInAnError(string source)
    {
        foreach (var language in new[] { "en", "vi" })
        {
            var error = Assert.Single(_parser.Parse(source, language).Errors);
            Assert.DoesNotContain("private-sample", error.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\\x", error.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void HugePaste_DoesNotEchoOrAllocateASecondCopyForAnInvalidPayload()
    {
        var longToken = new string('A', 500_000);
        foreach (var source in new[] { longToken, "KEY " + longToken, "HOLD " + longToken + " 100", "TYPE \"" + longToken + "\\q\"" })
        {
            var diagnostic = Assert.Single(_parser.Parse(source, "vi").Errors);
            Assert.InRange(diagnostic.ToString().Length, 12, 190);
            Assert.DoesNotContain("AAAAAAAA", diagnostic.ToString());
        }
        var malformed = "WAIT_IMAGE 90 400 50 APPEAR 0 0 0 0 \"x\" " + longToken + "!AA=";
        var error = Assert.Single(_parser.Parse(malformed, "vi").Errors);
        Assert.Equal(malformed.IndexOf('!') + 1, error.Column);
        Assert.Contains("Base64", error.Message);
        Assert.DoesNotContain("AAAAAAAA", error.Message);
        var overLimit = "WAIT_IMAGE 90 400 50 APPEAR 0 0 0 0 \"x\" " + new string('B', (FramePickerSession.MaxTemplateBytes + 2) / 3 * 4 + 1);
        Assert.Contains("10 MB", Assert.Single(_parser.Parse(overLimit, "vi").Errors).Message);
    }

    [Theory]
    [InlineData("AA=A")]
    [InlineData("=A==")]
    [InlineData("A===")]
    [InlineData("AA")]
    [InlineData("")]
    [InlineData("YQ== A")]
    [InlineData("YQ===")]
    public void InvalidBase64CannotThrowOrBeMistakenForAnEmptyTemplate(string payload)
    {
        var error = Assert.Single(_parser.Parse($"CLICK_IMAGE 90 400 50 RIGHT 1 2 0 0 0 0 \"x\" {payload}", "vi").Errors);
        Assert.Contains("Base64", error.Message);
    }

    [Theory]
    [InlineData("WAIT_COLOR #ff5500 256 1 100 150 APPEAR 0 0 0 0", "255")]
    [InlineData("WAIT_COLOR #ff5500 1 1000001 100 150 APPEAR 0 0 0 0", "1000000")]
    [InlineData("CLICK_COLOR #ff5500 1 1 3600001 150 RIGHT 0 0 0 0 0 0", "3600000")]
    [InlineData("CLICK_COLOR #ff5500 1 9 200 150 LEFT 0 10001 0 0 0 0", "10000")]
    [InlineData("WAIT_IMAGE 88 3600001 150 APPEAR 0 0 0 0 \"x\" YQ==", "3600000")]
    [InlineData("CLICK_IMAGE 88 40 150 LEFT -10001 0 0 0 0 0 \"x\" YQ==", "10000")]
    public void OutOfRangeInputsReturnACorrectionInsteadOfSilentClamping(string source, string bound)
    {
        var result = _parser.Parse(source, "vi");
        Assert.Empty(result.Actions);
        Assert.Contains(bound, Assert.Single(result.Errors).Message);
    }

    [Fact]
    public void AllKnownDiagnosticsHaveVietnameseCopyAndRemainSingleLine()
    {
        foreach (var code in Enum.GetValues<ScriptIssue>())
        {
            var en = ScriptDiagnosticText.Create(2, 7, code, false);
            var vi = ScriptDiagnosticText.Create(2, 7, code, true);
            Assert.NotEqual(en.Message, vi.Message);
            Assert.StartsWith("Line 2: ", en.ToString());
            Assert.StartsWith("Dòng 2, cột 7: ", vi.ToString());
            Assert.DoesNotContain('\r', vi.Message);
            Assert.DoesNotContain('\n', vi.Message);
            Assert.Contains(vi.Message, c => c > 127);
            Assert.InRange(vi.Message.Length, 6, 160);
        }
    }

    [Fact]
    public async Task ConcurrentExplicitLanguagesRemainIndependent()
    {
        var jobs = Enumerable.Range(0, 100).Select(index => Task.Run(() =>
        {
            var vi = index % 2 == 0;
            const string script = "WAIT 5\n\tKEY UNKNOWN";
            var issue = Assert.Single(_parser.Parse(script, vi ? "vi" : "en").Errors);
            Assert.StartsWith(vi ? "Dòng 2, cột 6: Không hỗ trợ phím" : "Line 2: Unsupported key", issue.ToString());
            Assert.Equal(6, issue.Column);
        }));
        await Task.WhenAll(jobs);
    }

    [Fact]
    public void QuotedValuesAndTemplatesRoundTripAcrossLanguagesWithoutChangingEscapes()
    {
        AutomationAction[] source =
        [
            new TypeTextAction { Text = "Chào \"Bé\"!\\\r\n\t🐾" },
            new CallFunctionAction { FunctionName = "Mở \"cửa\"\\A" },
            new WaitForImageAction { TemplateName = "Nút \"qua\".png", TemplatePng = [0, 127, 255, 33], Enabled = false, DelayBefore = 70 },
            new ClickImageAction { TemplateName = "Mũi \\ tên.png", TemplatePng = [0, 255, 42], OffsetY = -65, RegionWidth = 44, RegionHeight = 73 }
        ];
        var script = _parser.Serialize(source);
        foreach (var language in new[] { "en", "vi" })
        {
            var parsed = _parser.Parse(script, language);
            Assert.True(parsed.IsValid, string.Join("\n", parsed.Errors));
            Assert.Equal(script, _parser.Serialize(parsed.Actions));
        }
    }
}
