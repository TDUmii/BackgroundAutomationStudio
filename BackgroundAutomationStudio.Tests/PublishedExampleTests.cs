using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class PublishedExampleTests
{
    [Theory]
    [InlineData("en", PlaybackModes.GameForeground)]
    [InlineData("en", PlaybackModes.GameBackground)]
    [InlineData("vi", PlaybackModes.GameForeground)]
    [InlineData("vi", PlaybackModes.GameBackground)]
    public void CopyableScriptIsTheSixStepExerciseFromTheSameRelease(string language, string mode)
    {
        var vi = language == "vi";
        var project = PracticeRoomProject.Create(new WindowTarget
        {
            ProcessId = 5, LastKnownHwnd = 6, ProcessName = "Room.exe", WindowClassName = "Training",
            WindowTitle = PracticeRoomProject.WindowTitle("11111111111111111111111111111111", vi)
        }, mode, vi);
        var parser = new ScriptParser();
        var text = Resource("Examples.NightHarbor");
        var result = parser.Parse(text, language);
        Assert.Empty(result.Errors);
        Assert.Equal(6, result.Actions.Count);
        foreach (var step in project.Actions) step.Note = "";
        Assert.Equal(parser.Serialize(project.Actions), parser.Serialize(result.Actions));
        Assert.Equal(text, parser.Serialize(result.Actions).ReplaceLineEndings("\n"));
        WorkflowPreflight.Validate(result.Actions, project.Target, (720, 448), playbackMode: mode);
        WorkflowPreflight.Validate(result.Actions, project.Target, (1080, 672), playbackMode: mode);
    }

    [Theory]
    [InlineData("Guides.Vietnamese", 6)]
    [InlineData("Guides.English", 3)]
    public void PublishedPracticeSnippetsMatchTheDownloadableScript(string resource, int stepCount)
    {
        var guide = Resource(resource);
        const string start = "```text\n";
        var begin = guide.IndexOf(start, StringComparison.Ordinal);
        Assert.True(begin >= 0);
        begin += start.Length;
        var end = guide.IndexOf("\n```", begin, StringComparison.Ordinal);
        Assert.True(end > begin);
        var actual = guide[begin..end];
        var parser = new ScriptParser();
        var sample = parser.Parse(Resource("Examples.NightHarbor"));
        var result = parser.Parse(actual);
        Assert.Empty(result.Errors);
        Assert.Equal(stepCount, result.Actions.Count);
        Assert.Equal(parser.Serialize(sample.Actions.Take(stepCount)), parser.Serialize(result.Actions));
    }

    private static string Resource(string name)
    {
        using var stream = typeof(PublishedExampleTests).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    }
}
