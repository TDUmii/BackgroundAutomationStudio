using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using Microsoft.NET.HostModel.AppHost;
using Studio.ShellChecks;

namespace Studio.PracticeChecks;

internal sealed record Plan(Options Package, bool Background, int Iterations, bool Quiet = false, int Confirmations = 1)
{
    internal const string Usage = """
        Studio.PracticeChecks [--headless]
        Studio.PracticeChecks --inspect --exe <absolute Studio exe> --sha256 <trusted executable digest>
        Studio.PracticeChecks --live --mode background|foreground --exe <absolute Studio exe> --sha256 <digest>
                              [--iterations 1..10] [--language vi|en]
        Studio.PracticeChecks --live --quiet --mode background --exe <absolute Studio exe> --sha256 <digest>
                              [--iterations 1..10] [--language vi|en] [--confirmations 1..5]
        Default/headless use only local test data. Inspection does not start the supplied executable.
        Live requires a trusted single-file release. For ordinary live checks leave the desktop idle.
        Background takes focus on a private guard. Foreground moves the real cursor. Escape or Ctrl+C stops.
        Quiet uses a passive covered room. No physical input is sampled. Use Ctrl+C in this console to stop.
        No game, HWND, PID, user project, keystroke, path to a script or child arguments are accepted.
        """;

    internal string Engine => Background ? PlaybackModes.GameBackground : PlaybackModes.GameForeground;
    internal bool Vi => Package.Language == "vi";

    internal static Plan? Parse(string[] args)
    {
        if (args is [] or ["--headless"]) return null;
        if (args.Length is < 5 or > 14 || args[0] is not ("--inspect" or "--live"))
            throw new ArgumentException(Usage);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var quiet = false;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--quiet" && !quiet && args[0] == "--live") { quiet = true; continue; }
            if (i + 1 >= args.Length || args[i] is not ("--mode" or "--iterations" or "--exe" or "--sha256" or "--language" or "--confirmations") ||
                !values.TryAdd(args[i], args[i + 1])) throw new ArgumentException(Usage);
            i++;
        }
        var inspect = args[0] == "--inspect";
        var language = values.GetValueOrDefault("--language", "vi");
        var mode = values.GetValueOrDefault("--mode");
        if (!values.TryGetValue("--exe", out var path) || !values.TryGetValue("--sha256", out var hash) ||
            language is not ("vi" or "en") || inspect && values.Count != 2 ||
            !inspect && mode is not ("background" or "foreground") || quiet && mode != "background" ||
            !int.TryParse(values.GetValueOrDefault("--iterations", "1"), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
            count is < 1 or > 10 || !quiet && values.ContainsKey("--confirmations") ||
            !int.TryParse(values.GetValueOrDefault("--confirmations", "1"), NumberStyles.None, CultureInfo.InvariantCulture, out var checks) ||
            checks is < 1 or > 5) throw new ArgumentException(Usage);
        var package = Options.Parse([args[0], "--exe", path, "--sha256", hash, "--language", language])!;
        return new(package, mode == "background", count, quiet, checks);
    }

    internal ProcessStartInfo Child(string session, int pid, long ticks)
    {
        if (Package.InspectOnly || Quiet && !Background || !Guid.TryParseExact(session, "N", out var id) || id == Guid.Empty ||
            pid <= 0 || ticks <= 0 || ticks > DateTime.MaxValue.Ticks) throw new CheckFailure("launch-arguments");
        return new ProcessStartInfo(Package.Exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(Package.Exe)!,
            ArgumentList = { Quiet ? "--practice-room-quiet" : "--practice-room", id.ToString("N"), pid.ToString(CultureInfo.InvariantCulture),
                ticks.ToString(CultureInfo.InvariantCulture), Package.Language }
        };
    }
}

internal sealed class CheckFailure(string code) : InvalidOperationException(code);

internal static class Program
{
    internal static void Require(bool condition, string code)
    {
        if (!condition) throw new CheckFailure(code);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--help"] or ["-h"]) { Console.WriteLine(Plan.Usage); return 0; }
        Plan? plan;
        try { plan = Plan.Parse(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Console.Error.WriteLine(Plan.Usage);
            return 2;
        }
        try
        {
            SelfChecks.Run();
            if (plan == null)
            {
                Console.WriteLine("PRACTICE_CHECKS_HEADLESS_OK desktop=none");
                return 0;
            }
            // The verifier holds the exact hashed file open until the child exits.
            using var verified = new Package(plan.Package);
            var bundle = InspectRoom(plan.Package.Exe, plan.Quiet);
            Console.WriteLine($"PASS inspection sha256={plan.Package.Hash} bundle={bundle} room_metadata=present");
            if (plan.Package.InspectOnly)
            {
                Console.WriteLine("PRACTICE_CHECKS_INSPECT_OK process_started=false");
                return 0;
            }
            Require(bundle, "live-needs-single-file");
            Require(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041), "windows-version");
            return Live(plan);
        }
        catch (Exception error) { return Failure(error); }
    }

    internal static int Failure(Exception error)
    {
        // No window titles, paths, images, coordinates, language text or raw user input in reports.
        var code = error is CheckFailure check ? check.Message : $"{error.GetType().Name}-0x{error.HResult:X8}";
        Console.Error.WriteLine($"PRACTICE_CHECKS_FAILED reason={code}");
        return 1;
    }

    private static bool InspectRoom(string path, bool quiet)
    {
        var bundled = HostWriter.IsBundle(path, out var offset);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using Stream managed = bundled
            ? Package.ReadBundleAssembly(file, offset, Options.AppName + ".dll")
            : File.Open(Path.ChangeExtension(path, ".dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var pe = new PEReader(managed, PEStreamOptions.LeaveOpen);
        var metadata = pe.GetMetadataReader();
        Require(metadata.TypeDefinitions.Any(handle =>
        {
            var type = metadata.GetTypeDefinition(handle);
            return metadata.StringComparer.Equals(type.Namespace, "BackgroundAutomationStudio.Practice") &&
                   metadata.StringComparer.Equals(type.Name, "PracticeRoomWindow") &&
                   (!quiet || type.GetMethods().Any(method =>
                       metadata.StringComparer.Equals(metadata.GetMethodDefinition(method).Name, "PrepareQuietRoom")));
        }), "room-type-missing");
        managed.Position = 0;
        using var bytes = new MemoryStream();
        Require(managed.Length is > 0 and <= 64 * 1024 * 1024, "assembly-size");
        managed.CopyTo(bytes);
        Require(bytes.GetBuffer().AsSpan(0, (int)bytes.Length).IndexOf(
            Encoding.Unicode.GetBytes(quiet ? "--practice-room-quiet" : "--practice-room")) >= 0,
            quiet ? "quiet-room-switch-missing" : "room-switch-missing");
        return bundled;
    }

    private static int Live(Plan plan)
    {
        Console.WriteLine($"START mode={(plan.Quiet ? "quiet-background" : plan.Background ? "background" : "foreground")} iterations={plan.Iterations} lang={plan.Package.Language}");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45 + 45 * plan.Iterations));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var result = 1;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var live = new LiveChecks(plan, stop);
                    if (plan.Quiet) await live.RunQuietAsync();
                    else await live.RunAsync();
                    stop.Token.ThrowIfCancellationRequested();
                    Console.WriteLine($"PRACTICE_CHECKS_LIVE_OK iterations={plan.Iterations} engine={PlaybackModes.GetIndex(plan.Engine)}" +
                        (plan.Quiet ? " quiet=true evidence=covered-wgc-every-scan" : ""));
                    result = 0;
                }
                catch (Exception error) { result = Failure(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            });
            Dispatcher.Run();
            return result;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
