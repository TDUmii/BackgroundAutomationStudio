using System.Diagnostics;
using BackgroundAutomationStudio.Native;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks
{
    // Fresh process, same owned window pair and the same production timeouts as the
    // normal suite. A successful second attempt must not turn a failed first one green.
    private async Task CoveredCapturePairAsync()
    {
        Require(_cover.Foreground, "The cover must remain foreground for both capture attempts.");
        var activations = _target.Activations;
        var failed = new List<string>();
        foreach (var phase in new[] { "cold", "warm" })
        {
            var label = "covered-capture-" + phase;
            var elapsed = Stopwatch.StartNew();
            try
            {
                await CheckAsync(label, async () =>
                {
                    var before = _missingPaths.Count;
                    await CoveredAsync();
                    Require(_missingPaths.Count == before, "The required Windows.Graphics.Capture route was unavailable.");
                    Require(_events.Count == 0 && _cover.Foreground && _target.Activations == activations &&
                        _windows.Activations == 0 && NativeMethods.GetForegroundWindow() == _cover.Handle,
                        "The capture changed foreground, activated the target or received input.");
                });
            }
            catch (Exception error) when (error is not OperationCanceledException && !Token.IsCancellationRequested)
            {
                _windows.Check();
                failed.Add(phase);
                Console.Error.WriteLine($"FAIL {label} elapsed_ms={elapsed.ElapsedMilliseconds} {error.GetType().Name} {error.Message}");
            }
        }
        Require(failed.Count == 0, "Required WGC capture failed during " + string.Join(" and ", failed) + ".");
        Console.WriteLine($"  Two verified {Width}x{Height} covered frames. No input sent.");
    }
}
