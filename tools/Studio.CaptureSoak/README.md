# Studio.CaptureSoak

A finite Windows x64 QA tool for the full Studio capture and visual matching pipeline. It has no game dependency and takes no window handle or external target as an argument. No screenshots are written to disk.

## Build and check without a desktop

From the repository root, build into a separate output directory.

```powershell
dotnet build .\tools\Studio.CaptureSoak\Studio.CaptureSoak.csproj -c Release --artifacts-path .\artifacts\capture-soak-build
$soak = '.\artifacts\capture-soak-build\bin\Studio.CaptureSoak\release\Studio.CaptureSoak.exe'
& $soak --headless --iterations 1000 --seed 42
```

Headless mode encodes synthetic frames in memory, checks the same Studio color and image matchers, and tests cancellation of a bounded capture worker. It creates no windows, requests no desktop pixels and provides no WGC performance measurement. Its initial control cases deliberately substitute a stale frame, a wrong size, the cover, a false backend, a missing color and a missing template.

## Live covered-window run

Use an interactive Windows 10 build 19041 or newer session with Windows Graphics Capture available. Start with a short run before a longer soak.

```powershell
& $soak --iterations 12 --seed 42 --interval 160 --settle 85
& $soak --duration 1800 --seed 42 --interval 300 --settle 85
```

The live fixture places a small disabled WPF cover and target behind ordinary windows, close to the lower-right corner of the primary work area. A quiet cover can be visible on an empty desktop. Neither surface requests focus or uses topmost placement. A Windows capture border may appear. The executable does not register input hooks, send input, restore focus, inspect other windows' titles or attach to games. It checks its own process, visibility, window styles, client bounds, occlusion and foreground before and after each measured capture. A violated fixture invariant aborts the run. Windows may throttle rendering of covered surfaces. A stale result is counted and never retried away.

The synthetic client changes size every seven frames. Its 24-bit sequence marker, two fixed sentinels, moving color block, smaller decoy and alternating template establish independent expected values. Each successful capture is scanned for the expected color and glyph, and both are searched for in deliberately wrong regions. Matching tolerates six channel values for color, one pixel of geometry and a template score of at least 94%. Live captures through a fallback backend fail the WGC requirement, even when the pixels look correct.

## Limits and results

- Supply at least one of `--iterations N` or `--duration SECONDS` for live mode. When both are present the first limit wins. The absolute ceilings are 1,000,000 attempts and 86,400 seconds. A headless run without either limit uses 100 attempts.
- `--seed N` accepts 0 through 2147483647. Reuse a seed for comparable scene sequences. The default is 20261229.
- `--interval MS` pauses after each iteration except the last. The defaults are 180 ms live and zero headless. `--settle MS` gives the WPF compositor time to present each live update before measuring. It defaults to 65 ms.
- Ctrl+C in the owning console cancels the run. Progress goes to standard error. The single JSON object on standard output can be redirected to a private report file.
- Exit status 0 indicates a passing run, 1 a failed or aborted run, 2 invalid arguments or an unsupported Windows version, and 130 an interrupt. A run with no completed attempts fails.
- The report separates cold acquisition, warm acquisition and offline verification. The first acquisition includes Studio's PNG encoding. Warm p50 and p95 use nearest-rank 0.1 ms bins capped at 12 seconds, with the actual maximum retained. A failed acquisition does not contribute a timing sample.
- `fallbackReasons` counts PrintWindow frames by WGC failure code. `wgcRetries` counts first-frame retries on returned captures. `recoveredWgcFrames` counts only retried WGC frames that passed the original ground-truth checks. A retry never hides a stale image or a non-WGC result. No pixel or window content is included in the report.
- A bounded-worker cancellation precedes the first frame. Before the second frame and every 128 frames thereafter, the tool cancels a live capture or another synthetic worker, then validates the next frame. Use at least two iterations to exercise cancellation of a real WGC request.
- Process resource measurements include working set, private and managed memory, OS handles and live GDI and USER handles. Compare after ten frames with later samples. Startup loads native code and starts worker threads. The final sample follows fixture disposal without forcing GC or waiting for the Studio device cache to expire.
