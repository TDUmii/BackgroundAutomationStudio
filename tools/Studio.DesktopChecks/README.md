# Studio desktop checks

This Windows x64 harness exercises the shipping Studio runner and visual matcher against two temporary Win32 windows. One receives the workflow. The other takes focus and completely covers the first. The checks compare the messages and pixels the windows actually receive with known fixture values.

## Build and verify without a desktop

Run from the repository root with the .NET 8 SDK.

```powershell
dotnet build .\tools\Studio.DesktopChecks\Studio.DesktopChecks.csproj -c Release --artifacts-path .\artifacts\desktop-checks
$checks = '.\artifacts\desktop-checks\bin\Studio.DesktopChecks\release\Studio.DesktopChecks.exe'
& $checks --self-test
```

No arguments, `--self-test` and `--headless` have the same effect. The verifier receives synthetic message samples, including intentionally wrong scan codes, missing releases, incorrect characters, swapped coordinates and input on the wrong window. This mode creates no windows, registers no hotkeys, sends no input and captures no screen pixels.

An exit code of zero and the following marker confirm that the verifier passed.

```text
DESKTOP_CHECKS_OK mode=self-test desktop_activity=none
```

## Exercise the real Windows desktop

Use an unlocked local Windows session with an idle keyboard and mouse. The primary display must have at least 600 × 380 pixels. Close other automation tools first. The full capture check needs Windows Graphics Capture on Windows 10 version 2004 or later, with capture permitted and a working graphics device.

```powershell
& $checks --live
```

**Press Escape, Ctrl+Shift+F7 or Ctrl+C to stop.** The run has a 90-second safety deadline. It takes foreground focus on the test windows and sends real arrow-key and Unicode keyboard events through Studio. All intended clicks use background delivery. The foreground pointer checks deliberately request invalid coordinates and require rejection before any pointer movement.

The tool accepts no external target, script, project or file path. Both test windows belong to the harness process. A per-window marker, process ID, thread ID and foreground check guard the session. Switching to an unrelated window stops the run. During the covered checks, the foreground and cursor must also stay fixed. Leave the desktop idle until the summary appears.

The following groups are verified in live mode.

| Group | Required observation |
| --- | --- |
| Target binding | A workflow aimed at the cover is rejected before activation. |
| Foreground input | Exactly one target activation, simultaneous Up and Right, extended scans 48 and 4D in hexadecimal, reverse-order releases and matching Unicode characters. |
| Stop, blur and schedules | Held input releases on Stop and loss of focus. The hold resumes only after refocus. Duration and clock deadlines interrupt a held key or paused wait without sending a later step. |
| Bounds | An invalid click and drag endpoint in both modes produce no button event or cursor movement. |
| Background input | The target receives keyboard, text and click messages while the cover retains focus and the physical pointer stays put. |
| Capture and matching | An unobstructed screen capture and a covered Windows Graphics Capture frame both contain the 520 × 300 target and its green patch. Color and image actions produce real button-down and button-up pairs at `(116, 150)` and `(330, 150)`. |
| Negative paths | The cover's color cannot trigger a click in the target. A cancelled visual wait, cancelled capture, invalid handle and invalid crop cannot create a successful input event. |

Frames and image templates remain in memory. The harness writes diagnostic lines to the console, including capture routes, the fixture's sampled pixel, Unicode test code units and click coordinates. It saves no screenshots, does not launch Steam or a game, and makes no network request.

Check the final marker and exit code together. A fallback frame can pass the pixel check while leaving the required capture backend untested. In that case the final verdict reports the missing route and exits with an error.

```text
DESKTOP_CHECKS_OK mode=live passed=14 elapsed_ms=...
```

| Exit code | Meaning |
| --- | --- |
| `0` | All checks in the requested mode passed. |
| `1` | A check failed, a required capture backend was unavailable, or setup could not finish. |
| `2` | The run was interrupted by a stop request, a safety guard or the deadline. |
| `64` | Invalid command-line arguments. |

The receiver deliberately accepts ordinary Windows messages. Actual game compatibility still requires observing the intended state change in that game, especially when it polls hardware input or suspends rendering in the background.
