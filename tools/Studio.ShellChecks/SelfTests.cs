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
        Require(!live.InspectOnly && live.Hash == hash.ToUpperInvariant() && live.Languages.SequenceEqual(["en", "vi"]), "live contract");
        Require(Options.Parse(["--inspect", "--exe", exe, "--sha256", hash])!.InspectOnly, "inspect stays offline");
        Require(Options.Parse(["--live", "--language", "vi", "--exe", exe, "--sha256", hash])!.Languages.Single() == "vi",
            "single language");
        foreach (var args in new string[][]
        {
            ["--live"], ["--exe", exe, "--sha256", hash], ["--live", "--pid", "333", "--sha256", hash],
            ["--live", "--exe", exe, "--sha256", "ffff"], ["--live", "--exe", exe, "--sha256", new string('z', 64)],
            ["--live", "--exe", exe, "--sha256", hash, "--language", "de"],
            ["--live", "--exe", exe, "--sha256", hash, "--exe", exe],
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
        Require(Scope.Allows(Operation.Invoke, "CloseButton", true) && !Scope.Allows(Operation.Invoke, "CloseButton", false),
            "close only before editing");
        Require(Scope.Allows(Operation.Edit, "ScriptBox", false) && !Scope.Allows(Operation.Invoke, "ScriptBox", false),
            "control and operation must both match");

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
