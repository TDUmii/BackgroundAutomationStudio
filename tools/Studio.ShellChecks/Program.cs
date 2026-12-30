using System.Diagnostics;
using System.IO;
using System.Text;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Studio.ShellChecks;

internal static class Program
{
    [MTAThread]
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--help"]) { Console.WriteLine(Options.Usage); return 0; }
        Options? options;
        try { options = Options.Parse(args); }
        catch (ArgumentException error) { Console.Error.WriteLine(error.Message); return 2; }
        try
        {
            if (options == null) { SelfTests.Run(); return 0; }
            using var abort = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; abort.Cancel(); };
            using var package = new Package(options);
            Console.WriteLine($"PASS package sha256={options.Hash}");
            if (options.InspectOnly)
            {
                Console.WriteLine("SHELL_CHECKS_PACKAGE_OK");
                return 0;
            }
            // Exercise real clean shutdown once. Edited previews must not open a modal save prompt.
            await RunPreview(options, options.Languages.First(), cleanOnly: true, abort.Token);
            foreach (var language in options.Languages)
                await RunPreview(options, language, cleanOnly: false, abort.Token);
            Console.WriteLine($"SHELL_CHECKS_OK languages={string.Join(',', options.Languages)}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"SHELL_CHECKS_FAILED {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryImageName(SafeProcessHandle process, uint flags, StringBuilder buffer, ref int size);

    private static bool MatchesImage(Process child, string expected)
    {
        // A just-created process can have a null MainModule while its loader starts.
        // Read the identity directly from the process handle retained by this test.
        var buffer = new StringBuilder(32768);
        var length = buffer.Capacity;
        if (!QueryImageName(child.SafeHandle, 0, buffer, ref length))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return length > 0 && string.Equals(Path.GetFullPath(buffer.ToString(0, length)), expected,
            StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RunPreview(Options options, string language, bool cleanOnly, CancellationToken abort)
    {
        abort.ThrowIfCancellationRequested();
        Paths.CheckLocal(Path.GetTempPath(), true);
        var directory = Directory.CreateTempSubdirectory("studio-shell-");
        var path = Path.Combine(directory.FullName, "fixture.json");
        var project = "SC-" + Guid.NewGuid().ToString("N")[..8];
        var bytes = Fixture.Create(project);
        try
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(bytes);
            var start = Fixture.StartInfo(options.Exe, language, directory.FullName);
            abort.ThrowIfCancellationRequested();
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Studio did not start.");
            try
            {
                // Retain the process handle. A stale numeric PID can never be used for teardown.
                _ = child.SafeHandle;
                if (child.Id == Environment.ProcessId || !MatchesImage(child, options.Exe))
                    throw new InvalidOperationException("Child executable identity mismatch.");

                Console.WriteLine($"START {language} {(cleanOnly ? "clean-close" : "editor")} pid={child.Id}");
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(abort);
                var curve = options.Curve && !cleanOnly;
                var find = options.Find && !cleanOnly;
                var chooser = options.Chooser && !cleanOnly;
                limit.CancelAfter(TimeSpan.FromSeconds((curve ? 180 : 100) + (find ? 100 : 0) + (chooser ? 80 : 0)));
                // UIA is synchronous. Bound even a stalled provider from outside its worker thread.
                var worker = Task.Run(() => new Scenario(child, project, language, limit.Token).Run(cleanOnly, curve, find, chooser), limit.Token);
                try { await worker.WaitAsync(limit.Token); }
                catch (OperationCanceledException) when (!abort.IsCancellationRequested)
                {
                    throw new TimeoutException("The preview or its UI Automation provider stopped responding.");
                }
                if (cleanOnly && (!child.WaitForExit(10000) || child.ExitCode != 0))
                    throw new InvalidOperationException("Close did not exit cleanly.");
                if (!cleanOnly && child.HasExited) throw new InvalidOperationException("Studio exited during editing.");
            }
            finally
            {
                // Do not use CloseMainWindow on the dirty document. It would show an activating native dialog.
                if (!child.HasExited)
                {
                    try { child.Kill(entireProcessTree: false); }
                    catch (InvalidOperationException) when (child.HasExited) { }
                    if (!child.WaitForExit(10000)) throw new TimeoutException("The owned preview process did not exit.");
                }
            }
            Paths.CheckLocal(path, false);
            if (new FileInfo(path).Length != bytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("The original fixture changed while editing the preview.");
            Console.WriteLine($"PASS {language} {(cleanOnly ? "clean-exit" : "edited-copy")} source-unchanged");
        }
        finally
        {
            // Never recursively delete an arbitrary temporary directory or follow a replacement link.
            Paths.CheckLocal(directory.FullName, true);
            if (File.Exists(path))
            {
                Paths.CheckLocal(path, false);
                File.Delete(path);
            }
            directory.Delete(recursive: false);
        }
    }
}
