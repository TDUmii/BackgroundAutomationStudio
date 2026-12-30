# Studio.CaptureSoak

A finite Windows x64 QA tool for the full Studio capture and visual matching pipeline. It has no game dependency and takes no window handle or external target as an argument. No screenshots are written to disk.

## Build and check without a desktop

From the repository root, build into a separate output directory.

```powershell
dotnet build .\tools\Studio.CaptureSoak\Studio.CaptureSoak.csproj -c Release --artifacts-path .\artifacts\capture-soak-build
$soak = '.\artifacts\capture-soak-build\bin\Studio.CaptureSoak\release\Studio.CaptureSoak.exe'
& $soak --headless --iterations 1000 --seed 42
```

Headless mode encodes synthetic frames in memory, checks the same Studio color and image matchers, and tests cancellation of a bounded capture worker. It creates no windows, requests no desktop pixels and provides no WGC performance measurement. Its initial control cases deliberately substitute a stale frame, a wrong size, the cover, a false backend, a missing color and a missing template. A separate in-memory report injects a timeout, a failed fallback, a missed cancellation and stale markers both before submission and after the capture request. It checks error classification, counters, timing, and exclusion of private exception text. The controls do not enter measured samples.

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
- The report separates cold acquisition, warm acquisition and offline verification. Acquisitions include Studio's PNG encoding. Warm p50 and p95 use nearest-rank 0.1 ms bins capped at 12 seconds, with the actual maximum retained. Failed acquisitions have their own `acquisition.failed` histogram. A failed first acquisition leaves `coldMs` null. Frames that return but fail verification still contribute to acquisition timings and fail the run.
- `fallbackReasons` counts PrintWindow frames by WGC failure code. `wgcRetries` counts first-frame retries on returned captures. `recoveredWgcFrames` counts only retried WGC frames that passed the original ground-truth checks. A retry never hides a stale image or a non-WGC result. No pixel or window content is included in the report.
- A bounded-worker cancellation precedes the first frame. Before the second frame and every 128 frames thereafter, the tool cancels a live capture or another synthetic worker, then validates the next frame. Use at least two iterations to exercise cancellation of a real WGC request.
- Process resource measurements include working set, private and managed memory, OS handles and live GDI and USER handles. Compare after ten frames with later samples. Startup loads native code and starts worker threads. The final sample follows fixture disposal without forcing GC or waiting for the Studio device cache to expire.

## Reading a failure

Use `errorCounts` for the reason, `failureStages` for the step where it surfaced, and `firstErrors` for the first ten examples. For instance, `capture_deadline` at `worker_queue` means no worker started in time. The same code at `wgc_wait` means the worker was waiting for a frame. A native cancellation that arrived before the deadline is `capture_backend_cancelled`. A blank buffer, an invalid crop and a changed target have separate codes even if Windows supplies the same HRESULT. A failed PrintWindow call retains the WGC fallback reason and the preceding step. No branch serializes exception messages, window titles, process identities, absolute clock readings or image data.

The live fixture marks assignment of the new bitmap, dispatcher idle and the end of the configured settle delay. It does not add a presentation wait. The capture trace records the worker queue, WGC setup, start, final frame wait, surface copy and cleanup, validation and PNG encoding. `phaseTimings` summarizes steps with both endpoints. An incomplete step appears in the error's `timing.stageMsAtReturn`, including the delay before the caller resumed. `acquisition.slowestWarm` records the same detail for the slowest returned warm frame. A retry resets per-attempt WGC marks. Total acquisition still includes both attempts.

For `stale_frame`, compare `index`, `observedIndex` and `timing.presentation`. The capture clock uses [Direct3D11CaptureFrame.SystemRelativeTime](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.direct3d11captureframe.systemrelativetime), which timestamps the compositor frame. A negative `compositorFromSubmitMs` means the frame predates assignment of this bitmap. A negative `compositorFromRequestMs` means it predates the capture request. Later compositor timestamps do not prove that WPF had presented this update. The 24-bit marker decides the outcome in every case.

| Presentation group | Observation |
| --- | --- |
| `before_submit` | The compositor frame predates the fixture update. |
| `submit_to_idle` | The compositor frame falls between submission and dispatcher idle. |
| `idle_to_request` | The frame falls after idle and before the capture request. |
| `at_or_after_request` | The frame is at least as recent as the request. |
| `unavailable` or `clock_inconsistent` | Timing evidence is missing or inconsistent. |

`cancellation.failureReasons` distinguishes an already completed request, a result returned after cancellation and a worker still awaiting its two-second stop check. All misses remain failures. The `probe` entry includes elapsed time before sending the cancellation, which helps identify scheduler stalls. Timings describe this fixture and process only. Do not use synthetic results as evidence of WGC speed or game compatibility.
