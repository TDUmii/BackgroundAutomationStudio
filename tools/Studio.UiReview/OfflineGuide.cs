using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using BackgroundAutomationStudio;
using BackgroundAutomationStudio.Views;

namespace Studio.UiReview;

/// <summary>Build the offline manual only from this run's synthetic WPF frames, never from disk screenshots.</summary>
internal static class OfflineGuide
{
    private sealed record Frame(int Width, int Height, int[][] Boxes, string Image);
    private sealed record Step(string Title, string Text);
    private sealed record Copy(string Label, string Title, string Intro, string Alt, Step[] Steps, string Tip);
    private sealed record Topic(string Id, Copy Vi, Copy En);
    private static readonly Dictionary<string, Frame> Frames = new(StringComparer.Ordinal);

    internal static void Capture(Window window, string name, FrameworkElement root, int width, int height, byte[] png)
    {
        int[] Box(params FrameworkElement[] targets)
        {
            var bounds = Rect.Empty;
            foreach (var target in targets)
            {
                if (target.Visibility != Visibility.Visible || target.ActualWidth < 1 || target.ActualHeight < 1)
                    throw new InvalidDataException($"Invisible guide target {name}/{target.Name}.");
                var origin = target.TranslatePoint(new Point(), root);
                bounds.Union(new Rect(origin.X + root.Margin.Left, origin.Y + root.Margin.Top,
                    target.ActualWidth, target.ActualHeight));
            }
            var left = Math.Max(0, (int)Math.Floor(bounds.Left) - 4);
            var top = Math.Max(0, (int)Math.Floor(bounds.Top) - 4);
            var right = Math.Min(width, (int)Math.Ceiling(bounds.Right) + 4);
            var bottom = Math.Min(height, (int)Math.Ceiling(bounds.Bottom) + 4);
            if (bounds.Left < -1 || bounds.Top < -1 || bounds.Right > width + 1 || bounds.Bottom > height + 1)
                throw new InvalidDataException($"Clipped guide target {name}/{targets[0].Name}: {bounds}.");
            return [left, top, right - left, bottom - top];
        }

        static FrameworkElement Row(ItemsControl list, int index) =>
            list.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement
                ?? throw new InvalidDataException($"Guide row {index} is not rendered.");

        FrameworkElement Field(string id) => Program.FindControl<FrameworkElement>(root, id)
            ?? throw new InvalidDataException($"Missing guide field {name}/{id}.");

        int[][]? boxes = (name[3..], window) switch
        {
            ("empty", MainWindow w) => [Box(w.LanguageButton), Box(w.PracticeButton), Box(w.StarterLinks)],
            // The board is one vector drawing, with a fixed logical coordinate system.
            ("harbor", _) => [[567, 109, 103, 51], [68, 215, 476, 118], [577, 247, 80, 83]],
            ("steam", SteamLibraryWindow w) => [Box(w.Search), Box(w.Link), Box(w.Open)],
            ("connected", MainWindow w) => [Box(w.TargetNameText, w.ConnectSteamButton), Box(w.ModePanel), Box(w.RecordButton)],
            ("example", MainWindow w) => [Box(w.GameLockBox), Box(w.SetupFixButton), Box(Row(w.WorkflowList, 0), Row(w.WorkflowList, 2))],
            ("choose", MainWindow w) => [Box(w.Picker.Query), Box(w.Picker.Filter), Box(Row(w.Picker.Results, 2))],
            ("loaded", MainWindow w) => [Box(w.FindButton), Box(Row(w.WorkflowList, 5)), Box(w.RunFromHereButton)],
            ("hold-color", ActionEditorWindow) => [Box(Field("ColorHex"), Field("ColorHue")), Box(Field("RegionOptions"), Field("TimingOptions")), Box(Field("VisualHoldKeys"))],
            ("drag", ActionEditorWindow w) => [Box(w.DragChart, w.DragScrub), Box(w.PointEditor), Box(w.AddChangeButton)],
            ("issue", MainWindow w) => [Box(w.LogTab), Box(w.JumpToIssueButton), Box(w.CheckButton)],
            ("settings", SettingsWindow w) => [Box(w.EnglishRadio, w.VietnameseRadio), Box(w.RecordHotkeyBox, w.PauseHotkeyBox), Box(w.SaveSettingsButton)],
            ("guide-keys", QuickGuideWindow w) => [Box(w.GlobalKeys), Box(w.ContinueButton), Box(w.CloseGuide)],
            _ => null
        };
        if (boxes == null) return;
        if (boxes.Length != 3 || boxes.Any(b => b[0] < 0 || b[1] < 0 || b[2] < 12 || b[3] < 12 ||
            b[0] + b[2] > width || b[1] + b[3] > height))
            throw new InvalidDataException($"Invalid guide illustration {name}.");
        Frames.Add(name, new(width, height, boxes, "data:image/png;base64," + Convert.ToBase64String(png)));
    }

    internal static void Write(string root)
    {
        static string Read(string name)
        {
            using var stream = typeof(OfflineGuide).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidDataException($"Missing embedded guide resource {name}.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var topics = JsonSerializer.Deserialize<Topic[]>(Read("Guide.topics.json"), json)
            ?? throw new InvalidDataException("Missing guide text.");
        if (topics.Length == 0 || topics.Select(t => t.Id).Distinct().Count() != topics.Length || topics.Length * 2 != Frames.Count)
            throw new InvalidDataException("Every guide topic needs two distinct screenshots.");
        foreach (var topic in topics)
        {
            foreach (var (language, copy) in new[] { ("vi", topic.Vi), ("en", topic.En) })
            {
                if (!Frames.ContainsKey($"{language}-{topic.Id}") || copy.Steps.Length != 3 ||
                    new[] { copy.Label, copy.Title, copy.Intro, copy.Alt, copy.Tip }.Any(string.IsNullOrWhiteSpace) ||
                    copy.Steps.Any(s => string.IsNullOrWhiteSpace(s.Title) || string.IsNullOrWhiteSpace(s.Text)))
                    throw new InvalidDataException($"Incomplete guide topic {language}/{topic.Id}.");
            }
        }
        var version = typeof(App).Assembly.GetName().Version!.ToString(3);
        if (!BackgroundAutomationStudio.Services.LocalizationService.Get("VersionLabel").EndsWith(" " + version, StringComparison.Ordinal))
            throw new InvalidDataException("Studio and the offline guide must show the same version.");
        var html = Read("Guide.index.html");
        const string marker = "__GUIDE_DATA__";
        if (html.Split(marker).Length != 2) throw new InvalidDataException("Expected one guide data placeholder.");
        var payload = JsonSerializer.Serialize(new { version, topics, frames = Frames }, json);
        File.WriteAllText(Path.Combine(root, "HUONG-DAN.html"), html.Replace(marker, payload), new UTF8Encoding(false));
        Console.WriteLine($"OFFLINE_GUIDE_OK version={version} topics={topics.Length} images={Frames.Count} marks={Frames.Count * 3}");
    }
}
