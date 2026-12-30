# Practice room acceptance checks

Build on Windows x64 with the .NET 8 SDK. The runner, matcher and project factory are compiled from the Studio source in the same tree. The target in live mode is a separate, explicitly supplied Studio release executable. These checks exercise the packaged practice window and the source-built runner. They do not drive the main application's editor or launch a game.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '3'
dotnet build .\tools\Studio.PracticeChecks\Studio.PracticeChecks.csproj -c Release --artifacts-path .\artifacts\practice-qa -m:3
$check = '.\artifacts\practice-qa\bin\Studio.PracticeChecks\release\Studio.PracticeChecks.exe'
& $check --headless
```

No arguments and `--headless` run the same local checks. The practice state machine follows the generated two-bend path and both languages and game modes. Negative controls check argument parsing, session and PID mismatch, modified plans, invalid scan ordering, wrong capture backends, stale status colors and cursor bounds. No window opens, no desktop pixels are read and no input is sent. The success marker is `PRACTICE_CHECKS_HEADLESS_OK`.

Headless checks also exercise the quiet launch contract, passive window and cover identities, z-order, changed geometry, six exact action bodies and synthetic WGC-labeled color frames at two sizes. The synthetic frames verify the evidence checks. They cannot establish that Windows Graphics Capture is available on a live machine.

## Inspect without launching

Use the absolute local path to the extracted `BackgroundAutomationStudio.exe` and its 64-digit SHA-256 from a trusted build record. A ZIP checksum covers a different file. Use a fixed drive without links or junctions.

```powershell
$studio = 'D:\VerifiedPackage\BackgroundAutomationStudio.exe'
$digest = '<trusted SHA-256 of the extracted executable>'
& $check --inspect --exe $studio --sha256 $digest
```

Inspection reuses the shell verifier and the .NET SDK bundle reader. It verifies the digest and Studio identity, then checks managed metadata for the practice window and its launch switch. No assembly from the supplied path is loaded into the checker. Inspection accepts a framework-dependent development apphost with its adjacent Studio DLL. The executable digest alone does not authenticate that DLL, so only single-file bundles qualify for live checks. Success ends in `PRACTICE_CHECKS_INSPECT_OK`.

## Opt in to quiet background practice

For a local unlocked Windows desktop, use a trusted single-file build that includes the separate `--practice-room-quiet` child switch. Older packages without that switch are rejected before launch. The tool accepts `--quiet` only with `--live --mode background`. The foreground path cannot be selected in this mode.

```powershell
& $check --live --quiet --mode background --exe $studio --sha256 $digest --iterations 2 --language vi
if ($LASTEXITCODE -ne 0) { throw 'Quiet practice checks failed' }
```

For a repeated visual check, add `--confirmations 3` to the quiet command. Values from 1 to 5 are accepted in quiet mode only. The checker requires that many consecutive positive observations of the blue reset, the amber click target and the green finish. A miss resets the relevant count. The held Right key still releases on the first valid green observation. The line `confirmed=3,3,3 held=1` shows the independent evidence counts for those four gates. The default is 1 and uses the unmodified bundled practice plan.

The checker starts only its own verified practice child, with a fresh session GUID and the parent process ID and start time. The quiet window starts outside the virtual desktop, skips the taskbar and uses the no-activate tool-window styles. A disabled, non-activating private cover is placed at the bottom of the normal z-order. The child accepts its initial move behind the matching cover only after verifying the parent and per-session marker. Both surfaces are real windows. The cover may be visible in an exposed part of the desktop or if higher windows are moved. Windows may display its capture indicator.

Keyboard and mouse activity in other applications are not sampled. Changes from one unrelated foreground window to another are allowed. Quiet mode does not register a hotkey, install global hooks, request foreground, restore a user's previous foreground window, reposition the pointer or wait for an idle keyboard. Use **Ctrl+C in the checker's console** to cancel. Escape in another application has no effect. The deadline is 45 seconds for startup plus 45 seconds per iteration.

The checker verifies the package digest, retained child image, PID, owner threads, original handles, session marker and private room caption. It checks the window styles, exact bounds, full coverage, adjacency and the original z-order tail. A monitor checks every 10 ms, with additional checks at step and capture boundaries. Activation of either test surface, loss of identity or changes to the covered pair abort the check. The cover stays in place while the checker shuts down its retained child. A forced exit fails acceptance.

Only the six built-in actions are allowed. The runner uses mode 3 targeted messages with foreground recovery and compatibility focus hints disabled. Each scan reads the verified child directly through the production Windows Graphics Capture backend with cursor capture disabled. The production color matcher and independent cue checks use the same pixels. No screen copy or PrintWindow fallback is allowed. Every iteration must verify the blue reset, observe a closed gate before the Right hold, reach green, follow the two-bend drag, locate the amber light, and verify the green finish. Separate WGC frames check the initial and final states.

Look for the specific screen evidence label `evidence=covered-wgc-every-scan` and exit code zero.

```text
PASS quiet_guards=... fixture_activation=not-observed recovery=disabled cursor=not-sampled physical_keys=not-sampled input=targeted-messages-only
PRACTICE_CHECKS_LIVE_OK iterations=2 engine=3 quiet=true evidence=covered-wgc-every-scan
```

This reports receiver state and covered pixels. It makes no claim that the physical cursor or keyboard stayed still. The ordinary modes below remain separate desktop tests.

## Opt in to ordinary live checks

Leave an unlocked local desktop idle before starting and throughout the run. Escape or Ctrl+C cancels. The checker uses a temporary, ordinary non-topmost window and requires it to obtain focus before starting the child. If Windows refuses, the check stops. Use 1–10 iterations and either `vi` or `en`. Defaults are one iteration and Vietnamese.

```powershell
& $check --live --mode background --exe $studio --sha256 $digest --iterations 2 --language vi
& $check --live --mode foreground --exe $studio --sha256 $digest --iterations 2 --language en
```

- Background mode requires the control window to cover the entire practice client and keep focus. The cursor must stay at its initial position. Independent initial and finish frames must report Windows.Graphics.Capture. A PrintWindow fallback cannot satisfy those witnesses.
- Foreground mode uses real keyboard and mouse input. It activates the verified child once, bounds movement to the practice route and lamp, and checks release of R, Right and the left button. It restores the original cursor position only after successful completion with stable focus and idle checks. An interruption leaves the cursor alone. The checker never reactivates an unrelated application.
- Every iteration runs the six fixed actions from `PracticeRoomProject.Create`. The production matcher must verify blue, observe an unsatisfied green precheck, observe green after the Right hold, match the amber beacon and verify the green completion signal. A separate capture also checks both finish colors. The reported capture backend is the independent witness backend. The production matcher's internal captures are not instrumented.
- No game, HWND, PID, user workflow, arbitrary key, script or additional child argument can be supplied. The only child command is `--practice-room <new-session-guid-N> <checker-pid> <checker-start-utc-ticks> <vi|en>`. Image path, retained process handle, original window handle, owner thread, session title, active surface and geometry are checked. Unexpected focus or cursor changes abort. The guard samples desktop state, so these observations are not a guarantee that every instantaneous transition is detectable.
- The process has a 45-second startup allowance plus 45 seconds per requested iteration. Each runner iteration has a 43-second deadline. The checker attempts clean shutdown and may terminate only its retained child handle on cleanup failure. Forced cleanup cannot pass. No screenshots, project files, input logs, external window titles or personal paths are written. The .NET runtime may populate its normal single-file extraction cache.

A successful live run ends in `PRACTICE_CHECKS_LIVE_OK`. Exit codes are 0 for success, 1 for failure, interruption or timeout, and 2 for invalid arguments. Package inspection never establishes that foreground or covered playback works. Run the corresponding explicit live mode for that evidence.
