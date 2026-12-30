# Studio desktop checks

This Windows x64 harness exercises the shipping Studio runner and visual matcher against two temporary Win32 windows. One receives the workflow. The other takes focus and completely covers the first. The checks compare the messages and pixels the windows actually receive with known fixture values.

## Build and verify without a desktop

Run from the repository root with the .NET 8 SDK.

```powershell
dotnet build .\tools\Studio.DesktopChecks\Studio.DesktopChecks.csproj -c Release --artifacts-path .\artifacts\desktop-checks
$checks = '.\artifacts\desktop-checks\bin\Studio.DesktopChecks\release\Studio.DesktopChecks.exe'
& $checks --self-test
```

No arguments, `--self-test` and `--headless` have the same effect. The verifier receives synthetic message samples, including intentionally wrong scan codes, missing releases, incorrect characters, swapped coordinates and input on the wrong window. Curve checks also reject a clipped corner, a missing button flag, a short dwell, a mistimed key transition and movement after button-up. Visual wait checks round-trip the test scripts and reject missing prechecks, incorrect physical keyboard state, unexpected receiver messages, late progression and print fallbacks. This mode creates no windows, registers no hotkeys, sends no input and captures no screen pixels.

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
| Continuous game holds | Foreground and background each deliver exactly four edges for three consecutive holds of Up, Up+Right and Up. A held key must not bounce between intervals. |
| Stop and focus loss | Stop releases held keys. Losing focus after a chord is pressed releases both arrows and reports an interruption. Restoring focus cannot press them again or start the next step. |
| Manual pause | Explicit Pause releases the arrows while the target stays active. Resume holds the chord for only the remaining active time, excluding the pause. |
| Schedules | Duration and clock deadlines interrupt a held key or paused wait without sending a later step. |
| Bounds | An invalid click and drag endpoint in both modes produce no button event or cursor movement. |
| Background input | The target receives keyboard, text and click messages while the cover retains focus and the physical pointer stays put. |
| Modified background drag | Up surrounds one continuous drag, Right goes down and up inside it, and a separate Shift+Ctrl click carries both modifier bits through button-up. |
| Timed background curve | The private receiver sees all three exact corners and their stationary intervals, with the two Right transitions during the first and second turns. Physical cursor, foreground and released state remain unchanged. |
| Interrupted pointer gestures | Pausing a covered background click or drag sends exactly one button-down and one button-up. Immediate Resume cannot grab the mouse again or run the next step. The runner reports an interruption. |
| Capture and matching | An unobstructed screen capture and a covered Windows Graphics Capture frame both contain the 520 × 300 target and its green patch. Color and image actions produce real button-down and button-up pairs at `(116, 150)` and `(330, 150)`. |
| Negative paths | The cover's color cannot trigger a click in the target. A cancelled visual wait, cancelled capture, invalid handle and invalid crop cannot create a successful input event. |

Frames and image templates remain in memory. The harness writes diagnostic lines to the console, including capture routes, the fixture's sampled pixel, Unicode test code units and click coordinates. It saves no screenshots, does not launch Steam or a game, and makes no network request.

Check the final marker and exit code together. A fallback frame can pass the pixel check while leaving the required capture backend untested. In that case the final verdict reports the missing route and exits with an error.

```text
DESKTOP_CHECKS_OK mode=live passed=21 elapsed_ms=...
```

## Isolate covered capture startup

Use a fresh process on the unlocked desktop to separate graphics initialization from the input and recorder checks.

```powershell
& $checks --live --covered-capture
```

This mode opens only the owned fixture pair and verifies two covered Windows Graphics Capture frames. It sends no input. The cold and warm attempts each report their elapsed time, backend, frame dimensions and known pixel. Production timeouts stay in effect. A fallback or a failure on either attempt fails the command, even if the other succeeds. Foreground or cursor changes stop both attempts.

```text
DESKTOP_CHECKS_OK mode=covered-capture passed=2 elapsed_ms=...
```

## Wait for a color or image with arrow keys held

This independent opt-in suite sends real **Up + Right** key events in the foreground and then posts the same chord to the fully covered private receiver. No mouse event, recorder hook or game is needed. Leave both keyboard and pointer idle and use the same emergency stop keys as for the standard live checks. The 90-second safety deadline still applies.

```powershell
& $checks --live --visual-keys
```

The receiver paints or hides the green patch and multicolor tile only when both arrow downs have arrived. It repaints the initial state on release. The image template is cropped from a real, unobstructed receiver frame. Both game modes run the production script parser, runner, color and image matchers. The live checks verify these outcomes.

| Case | Required evidence |
| --- | --- |
| Bound window | A visual workflow aimed at the second, unbound private window is rejected before activation or the first row. |
| Satisfied waits | Color and image APPEAR and DISAPPEAR each finish on one usable frame, with no key event. |
| Receiver reaction | Both matchers see an unsatisfied frame before any key is sent. The change to a satisfied frame happens while both arrows are held. Scan codes, reverse-order release, final pixels and progression to a harmless final WAIT must agree. |
| Physical state | Foreground scans see both arrows physically pressed during the hold. Covered scans see no physical arrow input. The cover keeps foreground focus and the cursor stays fixed. |
| Timeout | A missing color expires after repeated valid negative frames. A failed capture cannot stand in for this timeout. The receiver releases both arrows and the final WAIT never starts. |
| Cancellation and pause | The harness withholds the return of a real positive match while cancelling or rapidly pausing and resuming. Both keys must be released before the result is allowed to return. Its late arrival cannot advance the workflow. |
| Focus and geometry | Foreground focus switches only to the private cover. Windows may deliver the two releases there. Under the cover, Stop and a separate seven-pixel width reduction of the private receiver must each interrupt a pending match without advancing. The receiver is destroyed after the last check. |

Covered checks require actual `Windows.Graphics.Capture` frames and sample both known regions before and after the gesture. The matcher does not expose its backend name per scan. The harness checks that the cover owns both regions and remains foreground, and rejects any receiver `WM_PRINT` or `WM_PRINTCLIENT` request during the case. It also requires a valid match observation from the production matcher for each completed scan. No captured image is written to disk. The owner check does not attempt HWND recycling or transfer a window to a different process.

```text
DESKTOP_CHECKS_OK mode=visual-keys passed=22 elapsed_ms=...
```

## Exercise the recorder hooks

The recorder check is a separate, explicit live mode. Run it on an idle desktop. **This mode moves the physical mouse and performs three real drags.** It uses the same two temporary test windows, registers Shift+F17, Shift+F18 and Shift+F19 for the test and installs Studio's real recording hooks only during the test sessions. It uses an in-memory settings object without loading or changing your Studio profile.

```powershell
& $checks --live --recorder
```

The nine checks verify the following behaviors.

1. Overlapping key transitions produce three timed holds in the order `W`, `W+D`, `W`. Their combined duration tracks the actual physical input interval.
2. Three custom shortcuts reach the test hotkey receiver without adding modifiers or shortcut actions to the workflow. Changing settings mid-session leaves the active recording configuration unchanged.
3. Text and time from the other test window are excluded. The active recording clock stays frozen until focus returns.
4. Stopping while a key is held finalizes that hold. Starting a second session on the other fixture keeps the two recordings separate.
5. The step limit, Cancel and Dispose all release the recorder's hook handles.
6. One approach and one drag are recorded in reference coordinates at twice the live client size. The fixture is positioned under the original pointer so that restoration also stays inside its client. The return movement only runs when the fixture still owns focus and the pointer is still at the expected endpoint.
7. A second drag holds Up throughout and adds Right for only part of the drag. The recorder retains both key transitions.
8. A third drag uses three exact turns with 540 ms stationary intervals. The production foreground runner draws inside the owned client. Studio's recorder uses its 250 ms WPF timer, doubles reference coordinates and preserves the key state across three rows. Only the verified drag is converted back to the live client and replayed through background messages. The receiver checks the original and replayed turns, key timing and releases. The pointer returns to the starting desktop location before the posted replay.
9. Closing the selected fixture stops recording and preserves completed steps. No input is sent after this deliberate window closure.

The timed fixture uses `(96,110) → (96,236) → (315,236) → (315,82) → (406,82)`. The receiver must observe each exact corner with the left button held. It reports arrival, dwell and key times relative to button-down. The 2,460 ms route allows 325 ms total timing variation and 230 ms at a corner. The original live stroke must dwell for at least 325 ms per turn. The sampled recording and posted replay must preserve at least 115 ms at each turn, accounting for the 250 ms recording timer. A timestamp alone cannot substitute for the expected coordinates or button state.

The verifier also checks that recorded steps can be serialized, parsed and serialized again without changing the script. Escape, Ctrl+Shift+F7 and Ctrl+C are available during the run. Passing `--recorder` alone is rejected.

```text
DESKTOP_CHECKS_OK mode=recorder passed=9 elapsed_ms=...
```

| Exit code | Meaning |
| --- | --- |
| `0` | All checks in the requested mode passed. |
| `1` | A check failed, a required capture backend was unavailable, or setup could not finish. |
| `2` | The run was interrupted by a stop request, a safety guard or the deadline. |
| `64` | Invalid command-line arguments. |

The receiver deliberately accepts ordinary Windows messages. Actual game compatibility still requires observing the intended state change in that game, especially when it polls hardware input or suspends rendering in the background.
