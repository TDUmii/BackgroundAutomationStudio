using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.NET.HostModel.AppHost;

namespace Studio.ShellChecks;

internal static class SelfTests
{
    // No process starts or UI Automation calls. All bundle, resource and input data is synthetic.
    internal static void Run()
    {
        var count = 0;
        void Require(bool ok, string check)
        {
            if (!ok) throw new InvalidOperationException("Self-test failed: " + check);
            count++;
        }
        void Reject<T>(Action attempt, string check) where T : Exception
        {
            try { attempt(); }
            catch (T) { count++; return; }
            throw new InvalidOperationException("Expected rejection: " + check);
        }

        const string exe = @"D:\Package\BackgroundAutomationStudio.exe";
        var hash = new string('a', 64);
        Require(Options.Parse([]) == null && Options.Parse(["--headless"]) == null && Options.Parse(["--self-test"]) == null,
            "default mode stays offline");
        var live = Options.Parse(["--live", "--exe", exe, "--sha256", hash])!;
        Require(!live.InspectOnly && !live.Curve && !live.Find && !live.Chooser && live.Hash == hash.ToUpperInvariant() && live.Languages.SequenceEqual(["en", "vi"]), "live contract");
        Require(Options.Parse(["--live", "--chooser", "--exe", exe, "--sha256", hash]) is { Chooser: true, Find: false, Curve: false } &&
            Options.Parse(["--live", "--curve", "--chooser", "--exe", exe, "--sha256", hash, "--find"]) is { Chooser: true, Find: true, Curve: true },
            "chooser opt-in is independent");
        Require(Options.Parse(["--live", "--find", "--exe", exe, "--sha256", hash]) is { Find: true, Curve: false } &&
            Options.Parse(["--live", "--curve", "--exe", exe, "--sha256", hash, "--find"]) is { Find: true, Curve: true } &&
            Options.Parse(["--live", "--find", "--curve", "--exe", exe, "--sha256", hash]) is { Find: true, Curve: true },
            "find is opt-in and independent of the curve editor");
        Require(Options.Parse(["--live", "--curve", "--exe", exe, "--sha256", hash])!.Curve &&
            Options.Parse(["--live", "--sha256", hash, "--language", "vi", "--exe", exe, "--curve"])!.Curve,
            "the modal editor requires a separate opt-in");
        Require(Options.Parse(["--inspect", "--exe", exe, "--sha256", hash])!.InspectOnly, "inspect stays offline");
        Require(Options.Parse(["--live", "--language", "vi", "--exe", exe, "--sha256", hash])!.Languages.Single() == "vi",
            "single language");
        foreach (var args in new string[][]
        {
            ["--live"], ["--exe", exe, "--sha256", hash], ["--live", "--pid", "333", "--sha256", hash],
            ["--live", "--exe", exe, "--sha256", "ffff"], ["--live", "--exe", exe, "--sha256", new string('z', 64)],
            ["--live", "--exe", exe, "--sha256", hash, "--language", "de"],
            ["--live", "--exe", exe, "--sha256", hash, "--exe", exe],
            ["--curve", "--exe", exe, "--sha256", hash], ["--headless", "--curve"], ["--live", "--curve"],
            ["--live", "--exe", exe, "--sha256", hash, "--curve", "--curve"],
            ["--inspect", "--exe", exe, "--sha256", hash, "--curve"],
            ["--live", "--exe", exe, "--sha256", hash, "--curve", "--language"],
            ["--find", "--exe", exe, "--sha256", hash], ["--headless", "--find"], ["--live", "--find"],
            ["--inspect", "--exe", exe, "--sha256", hash, "--find"],
            ["--live", "--find", "--exe", exe, "--sha256", hash, "--find"],
            ["--inspect", "--chooser", "--exe", exe, "--sha256", hash],
            ["--headless", "--chooser"], ["--live", "--chooser", "--chooser", "--exe", exe, "--sha256", hash],
            ["--headless", "--live"], ["--self-test", "--exe", exe], ["--live", "--exe", @"D:\game.exe", "--sha256", hash]
        }) Reject<ArgumentException>(() => Options.Parse(args), "invalid or ambiguous launch arguments");

        foreach (string path in new[] { @"\\server\share\app.exe", @"\\?\C:\app.exe", "C:relative", "file:remote", @"D:\foo:bar", "data.json" })
            Reject<ArgumentException>(() => Paths.LocalPath(path), "non-local or ambiguous path");
        Require(Options.IsStudio(Options.AppName, "BackgroundAutomationStudio.dll", 3), "valid product");
        Require(!Options.IsStudio(Options.AppName, "BackgroundAutomationStudio.dll", 2), "outdated product");
        Require(!Options.IsStudio("Other", "BackgroundAutomationStudio.dll", 3), "another product");
        Require(!Options.IsStudio(Options.AppName, "Other.exe", 3), "wrong original filename");
        using (var shortFile = new MemoryStream("abc"u8.ToArray()))
        {
            Require(Package.MatchesHash(shortFile, "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"), "SHA-256 pin");
            shortFile.Position = 0;
            Require(!Package.MatchesHash(shortFile, hash), "hash mismatch");
        }

        var marker = Encoding.Unicode.GetBytes("--preview and StudioPreview");
        foreach (var compressed in new[] { true, false })
        {
            var (bundle, header) = FakeBundle(marker, compressed);
            using (bundle)
            using (var payload = Package.ReadBundleAssembly(bundle, header, "Fixture.dll"))
            {
                Package.ConfirmPreview(payload);
                Require(payload.ToArray().AsSpan().SequenceEqual(marker), "managed payload round-trip");
                Reject<InvalidDataException>(() => Package.ReadBundleAssembly(bundle, header, "Other.dll"), "wrong bundle entry");
                Reject<InvalidDataException>(() => Package.ReadBundleAssembly(bundle, -1, "Fixture.dll"), "invalid bundle offset");
            }
        }
        var (oversized, position) = FakeBundle(marker, false, int.MaxValue);
        using (oversized) Reject<InvalidDataException>(() => Package.ReadBundleAssembly(oversized, position, "Fixture.dll"), "oversized payload");
        using (var old = new MemoryStream(Encoding.Unicode.GetBytes("--preview")))
            Reject<InvalidDataException>(() => Package.ConfirmPreview(old), "no preview peer");
        using (var split = new MemoryStream(new byte[65536 - 7].Concat(marker).ToArray()))
        {
            Package.ConfirmPreview(split);
            count++;
        }

        Require(Scope.Owns(71, 71, 71, "StudioPreview"), "correct owner");
        Require(!Scope.Owns(71, 72, 71, "StudioPreview") && !Scope.Owns(71, 71, 72, "StudioPreview") &&
                !Scope.Owns(71, 71, 71, "") && !Scope.Owns(0, 0, 0, "StudioPreview"), "no stale HWND, peer or zero PID");
        foreach (var id in new[] { "RunButton", "SelectWindowButton", "RecordButton", "SteamButton", "SaveButton", "PinButton", "AddActionButton", "Unknown" })
            Require(!Enum.GetValues<Operation>().Any(op => Scope.Allows(op, id, true) || Scope.Allows(op, id, false)), "deny " + id);
        foreach (var id in new[] { "ActionSearchField", "AddActionButton", "DismissActionPicker", "ClearActionSearch", "ResetActionFilter", "LanguageButton" })
        {
            var expected = id == "ActionSearchField" ? Operation.Edit : Operation.Invoke;
            foreach (var op in Enum.GetValues<Operation>())
                Require(Scope.Allows(op, id, false, chooser: true) == (op == expected) &&
                    !Scope.Allows(op, id, false, true, true) && !Scope.Allows(op, id, true, chooser: true) &&
                    !Scope.AllowsEditor(op, id, false, true), "chooser rejects other scopes " + id);
        }
        foreach (var id in new[] { "Choice_KeyHold", "Choice_Click", "Choice_WaitForColor", "ActionMatchCount", "RunButton", "SteamButton",
                     "RecordButton", "SaveButton", "SetupFixButton", "PracticeButton", "SelectWindowButton" })
            Require(!Enum.GetValues<Operation>().Any(op => Scope.Allows(op, id, false, chooser: true)), "chooser cannot use " + id);
        Require(Scope.Allows(Operation.Invoke, "CloseButton", true) && !Scope.Allows(Operation.Invoke, "CloseButton", false),
            "close only before editing");
        Require(Scope.Allows(Operation.Edit, "ScriptBox", false) && !Scope.Allows(Operation.Invoke, "ScriptBox", false),
            "control and operation must both match");
        foreach (var id in new[] { "FindButton", "FindBox", "FindNextButton", "FindPreviousButton", "CloseFindButton" })
        {
            var expected = id == "FindBox" ? Operation.Edit : Operation.Invoke;
            foreach (var op in Enum.GetValues<Operation>())
                Require(Scope.Allows(op, id, false, find: true) == (op == expected) &&
                    !Scope.Allows(op, id, false, curve: true) && !Scope.Allows(op, id, true, true, true) &&
                    !Scope.AllowsEditor(op, id, false, true), "restricted Find control " + id);
        }
        foreach (var id in new[] { "FindStatusText", "SaveButton", "RunButton", "RecordButton", "SteamButton",
                     "SelectWindowButton", "EditStepButton", "WorkflowList", "CloseButton", "Other" })
            Require(!Enum.GetValues<Operation>().Any(op => Scope.Allows(op, id, false, find: true)), "Find cannot use " + id);
        Require(FindFixture.Marked("SC-test") == "WAIT 137\nWAIT 444\n# NOTE Đích cuối SC-test\nCLICK 799 449" &&
            FindFixture.Marked("SC-test").Replace("# NOTE Đích cuối SC-test\n", "", StringComparison.Ordinal) == Fixture.FixedPoint,
            "only a synthetic note changed before restoring the curve input");
        Require(FindFixture.MatchesHit("1/2  ·  #1", 1, 2, 1) && !FindFixture.MatchesHit("1/2 · #10", 1, 2, 1) &&
            !FindFixture.MatchesHit("2/2 · #1", 1, 2, 1) && !FindFixture.MatchesHit(null, 1, 2, 1), "exact Find status");
        Require(FindFixture.SelectedExactly([false, true, false], 3, 2) &&
            !FindFixture.SelectedExactly([true, true, false], 3, 2) &&
            !FindFixture.SelectedExactly([false, true], 3, 2) &&
            !FindFixture.SelectedExactly([false, false], 2, 1) &&
            !FindFixture.SelectedExactly([false, true], 2, 0), "single matching one-based selection");

        Require(Scope.OwnsEditor(71, 100, 200, 100, 71, 71, 200, "ActionEditorDialog", true),
            "directly owned modal in the retained process");
        foreach (var wrong in new Func<bool>[]
        {
            () => Scope.OwnsEditor(71, 100, 200, 101, 71, 71, 200, "ActionEditorDialog", true),
            () => Scope.OwnsEditor(71, 100, 200, 100, 72, 71, 200, "ActionEditorDialog", true),
            () => Scope.OwnsEditor(71, 100, 200, 100, 71, 72, 200, "ActionEditorDialog", true),
            () => Scope.OwnsEditor(71, 100, 200, 100, 71, 71, 201, "ActionEditorDialog", true),
            () => Scope.OwnsEditor(71, 100, 200, 100, 71, 71, 200, "StudioPreview", true),
            () => Scope.OwnsEditor(71, 100, 200, 100, 71, 71, 200, "ActionEditorDialog", false),
            () => Scope.OwnsEditor(71, 100, 100, 100, 71, 71, 100, "ActionEditorDialog", true),
            () => Scope.OwnsEditor(71, 100, 0, 100, 71, 71, 0, "ActionEditorDialog", true)
        }) Require(!wrong(), "editor isolation rejects mismatched identity, owner, windows and modality");
        Require(Scope.Allows(Operation.SelectStep, "WorkflowList", false, true) &&
            Scope.Allows(Operation.Invoke, "EditStepButton", false, true) &&
            !Scope.Allows(Operation.Invoke, "EditStepButton", true, true) &&
            !Scope.Allows(Operation.Invoke, "EditStepButton", false), "row editing requires the opt-in dirty preview");
        foreach (var (op, id) in new (Operation, string)[]
        {
            (Operation.Expand, "PointEditor"), (Operation.Scrub, "DragScrub"),
            (Operation.Edit, "DragDuration"), (Operation.Edit, "DragStartX"), (Operation.Edit, "DragStartY"),
            (Operation.Edit, "DragEndX"), (Operation.Edit, "DragEndY"), (Operation.Edit, "PointX"),
            (Operation.Edit, "PointY"), (Operation.Edit, "PointTime"), (Operation.Invoke, "SaveButton"),
            (Operation.Invoke, "CancelButton"), (Operation.Invoke, "SetPointButton"), (Operation.Invoke, "RemovePoint")
        })
        {
            Require(Scope.AllowsEditor(op, id, false, true) && !Scope.AllowsEditor(op, id, true, true) &&
                !Scope.AllowsEditor(op, id, false, false) && !Scope.Allows(op, id, false, true) &&
                !Enum.GetValues<Operation>().Any(other => op != other && Scope.AllowsEditor(other, id, false, true)),
                "only the opted-in modal may execute " + id);
        }
        foreach (var id in new[] { "RunButton", "RecordButton", "SteamButton", "SelectWindowButton", "CloseButton",
            "ScriptBox", "ScheduleField", "FramePickDrag", "EditStepButton", "SaveAsButton", "Unknown" })
            Require(!Enum.GetValues<Operation>().Any(op => Scope.AllowsEditor(op, id, false, true)), "reject editor " + id);
        Require(CurveFixture.MatchesReadout("400 ms   X 210  Y 160", 400, 210, 160) &&
            !CurveFixture.MatchesReadout("400 ms   X 160  Y 210", 400, 210, 160) &&
            !CurveFixture.MatchesReadout("400 ms   X 210  Y 160", 401, 210, 160) &&
            !CurveFixture.MatchesReadout(null, 400, 210, 160), "time and both axes must match independently");
        Require(CurveFixture.Saved("SC-test").Split('\n').SequenceEqual(
            ["# DRAG_POINT 200 140 220", "# DRAG_POINT 600 280 100", "# NOTE Curve-SC-test", "DRAG 40 60 360 300 800"]) &&
            !CurveFixture.Saved("SC-test").Contains(CurveFixture.Note("SC-other"), StringComparison.Ordinal),
            "ordered points, edited endpoints, duration and unique note");

        using var json = JsonDocument.Parse(Fixture.Create("SC-test"));
        var root = json.RootElement;
        Require(root.GetProperty("actions").GetArrayLength() == 2 &&
            root.GetProperty("actions").EnumerateArray().All(step => step.GetProperty("$type").GetString() == "wait"), "inert fixture");
        Require(root.GetProperty("target").GetProperty("scaleToClient").GetBoolean() &&
            !root.GetProperty("target").TryGetProperty("lastKnownHwnd", out _), "no real handle");
        var start = Fixture.StartInfo(exe, "vi", @"D:\Temp folder");
        Require(!start.UseShellExecute && start.ArgumentList.SequenceEqual(["--preview", "--language", "vi", @"D:\Temp folder\fixture.json"]),
            "preview-only launch arguments preserve spaces");
        Require(Expectations.ValidSummary("2 enabled steps. Target not connected. Live coordinates remain unchecked. No input sent.", "en", 2),
            "English Check status");
        Require(Expectations.ValidSummary("2 bước đang bật. Đích chưa kết nối. Chưa kiểm tra được tọa độ thực. Chưa gửi thao tác.", "vi", 2),
            "Vietnamese Check status");
        Require(!Expectations.ValidSummary("12 enabled steps. Live coordinates remain unchecked. No input sent.", "en", 2) &&
            !Expectations.ValidSummary("2 enabled steps. Current client bounds checked. No input sent.", "en", 2), "stale Check status");

        var window = new Rect(-1900, -25, 940, 600);
        var controls = new Dictionary<string, Rect> { ["a"] = new(-1880, 0, 100, 35), ["b"] = new(-1772, 0, 140, 35) };
        Expectations.CheckLayout(window, 1.5, controls);
        count++;
        controls["b"] = new(-1850, 8, 80, 40);
        Reject<InvalidOperationException>(() => Expectations.CheckLayout(window, 1.5, controls), "overlapping buttons");
        controls["b"] = new(-1010, 0, 140, 35);
        Reject<InvalidOperationException>(() => Expectations.CheckLayout(window, 1.5, controls), "clipped button");
        controls["b"] = Rect.Empty;
        Reject<InvalidOperationException>(() => Expectations.CheckLayout(window, 1, controls), "collapsed button");

        // Self-publishing this test as a compressed single file also exercises the SDK's real manifest.
        var host = Environment.ProcessPath;
        if (host != null && Path.GetFileName(host).Equals("Studio.ShellChecks.exe", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.Open(host, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (HostWriter.IsBundle(host, out long offset))
            {
                using var managed = Package.ReadBundleAssembly(stream, offset, "Studio.ShellChecks.dll");
                Package.ConfirmPreview(managed);
                Console.WriteLine("PASS inspected own .NET single-file manifest");
            }
            else Console.WriteLine("PASS own loose apphost detected");
            count++;
        }
        Console.WriteLine($"SHELL_CHECKS_SELF_TEST_OK assertions={count}");
    }

    private static (MemoryStream Stream, long Header) FakeBundle(byte[] bytes, bool compress, long? size = null)
    {
        var data = new MemoryStream();
        data.WriteByte(0);
        if (compress)
        {
            using var deflate = new DeflateStream(data, CompressionLevel.Optimal, leaveOpen: true);
            deflate.Write(bytes);
        }
        else data.Write(bytes);
        var header = data.Position;
        using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        writer.Write(6u); writer.Write(0u); writer.Write(1); writer.Write("Fixture");
        for (var i = 0; i < 5; i++) writer.Write(0L);
        writer.Write(1L); writer.Write(size ?? bytes.LongLength); writer.Write(compress ? header - 1 : 0L);
        writer.Write((byte)1); writer.Write("Fixture.dll");
        return (data, header);
    }
}
