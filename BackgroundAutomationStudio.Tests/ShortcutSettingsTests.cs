using System.IO;
using System.Windows.Input;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using Xunit;

namespace BackgroundAutomationStudio.Tests;

public sealed class ShortcutSettingsTests
{
    [Theory]
    [InlineData("ctrl+shift+F9", 6, 0x78)]
    [InlineData(" control + 2 ", 2, 0x32)]
    [InlineData("alt+shift+Q", 5, 0x51)]
    [InlineData("windows+f1", 8, 0x70)]
    [InlineData("WIN+CONTROL+SHIFT+ALT+M", 15, 0x4d)]
    public void NormalizesShortcutNamesWithoutChangingTheirMeaning(string text, uint modifiers, uint key)
    {
        Assert.True(HotkeyParser.TryParse(text, out var actualModifiers, out var actualKey));
        Assert.Equal(modifiers, actualModifiers);
        Assert.Equal(key, actualKey);
        Assert.Equal(0u, actualModifiers & GlobalHotkeyService.NoRepeat);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("F8")]
    [InlineData("W+D")]
    [InlineData("CTRL")]
    [InlineData("CTRL+SHIFT")]
    [InlineData("CTRL+CTRL+W")]
    [InlineData("CTRL+CONTROL+F9")]
    [InlineData("CTRL+W+D")]
    [InlineData("ALT++Q")]
    [InlineData("WIN+")]
    [InlineData("SHIFT+LSHIFT")]
    [InlineData("SHIFT+F25")]
    [InlineData("ALT+totally unknown")]
    public void RejectsAmbiguousAndUnmodifiedShortcuts(string? text) =>
        Assert.False(HotkeyParser.TryParse(text, out _, out _));

    [Fact]
    public void AliasesAndKeyOrderCannotBeUsedToBypassDistinctShortcutCheck()
    {
        Assert.True(HotkeyParser.SameShortcut("control+shift+F9", "SHIFT+ctrl+f9"));
        Assert.False(HotkeyParser.SameShortcut("CTRL+F9", "CTRL+F10"));
        Assert.False(HotkeyParser.SameShortcut("CTRL", "CTRL"));
        Assert.False(HotkeyParser.TryParse(new string(' ', 130) + "CTRL+W", out _, out _));
    }

    [Theory]
    [InlineData(Key.W, ModifierKeys.Control | ModifierKeys.Shift, "CTRL+SHIFT+W")]
    [InlineData(Key.D0, ModifierKeys.Windows, "WIN+0")]
    [InlineData(Key.F12, ModifierKeys.Alt, "ALT+F12")]
    [InlineData(Key.F8, ModifierKeys.None, "")]
    [InlineData(Key.RightShift, ModifierKeys.Control, "")]
    public void CaptureBoxProducesExactlyTheShortcutThatWillBeShown(Key key, ModifierKeys modifiers, string expected) =>
        Assert.Equal(expected, HotkeyParser.FromKeyEvent(key, modifiers));

    [Theory]
    [InlineData("CTRL+F1", "ctrl+f1", "Control+F1")]
    [InlineData("CTRL+SHIFT+F8", "CTRL+SHIFT+F9", "CTRL+SHIFT+F9")]
    [InlineData("CTRL+SHIFT+F10", "CTRL+SHIFT+F10", "CTRL+SHIFT+F10")]
    [InlineData(null, null, null)]
    [InlineData("A", "CTRL", "CTRL+W+D")]
    public void RecoversThreeDistinctShortcutsFromOlderOrBrokenSettings(string? run, string? pause, string? record)
    {
        var settings = new AppSettings
        {
            RunHotkey = run!, PauseHotkey = pause!, RecordHotkey = record!, Language = "VI",
            PlaybackMode = "unknown", GamePressDurationMilliseconds = -10
        };
        SettingsService.Normalize(settings);
        var keys = new HashSet<(uint, uint)>();
        foreach (var shortcut in new[] { settings.RunHotkey, settings.PauseHotkey, settings.RecordHotkey })
        {
            Assert.True(HotkeyParser.TryParse(shortcut, out var flags, out var key));
            Assert.True(keys.Add((flags, key)));
        }
        Assert.Equal(PlaybackModes.Automatic, settings.PlaybackMode);
        Assert.Equal("vi", settings.Language);
        Assert.Equal(AppSettings.MinimumGamePressDurationMilliseconds, settings.GamePressDurationMilliseconds);
    }
}
