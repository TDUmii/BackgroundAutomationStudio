# Background Automation Studio

Record a Windows workflow, edit the steps and replay it against one window. Studio 3.1 can open an installed Steam game, wait for a visual cue, hold keys through a timed drag and stop at the first failed step. The editor is available in English and Vietnamese.

**[Download the Windows x64 app](https://github.com/TDUmii/BackgroundAutomationStudio/releases/latest/download/BackgroundAutomationStudio.exe)** · [Offline illustrated guide](https://github.com/TDUmii/BackgroundAutomationStudio/releases/latest/download/HUONG-DAN.html) · [Release notes and SHA-256](https://github.com/TDUmii/BackgroundAutomationStudio/releases/latest) · [Hướng dẫn tiếng Việt](docs/steam.vi.md)

Download the single EXE and run it on Windows 10 build 19041 or newer, or Windows 11. The app includes its .NET runtime. If you want to verify the download, compare `(Get-FileHash .\BackgroundAutomationStudio.exe -Algorithm SHA256).Hash` with the checksum on the same release.

Press **F1** for help with your first run, Steam and the shortcuts currently available on your machine. Switch between English and Vietnamese directly from the toolbar. The optional **HUONG-DAN.html** download covers 12 topics in both languages. Open it in a browser, select **English** if needed and choose a numbered instruction to highlight the corresponding control. It works offline.

![The English editor with seven editable steps, a color gate, held keys and a drag in a synthetic training project](docs/images/workflow.png)

## Try a complete workflow in a minute

1. Select **Open practice room** on the start screen or **File → Practice · Night Harbor** from a project. Studio opens a separate local training window with six editable steps. No Steam account or game is required.
2. Leave **3 - Background game (beta)** selected and press **Check workflow**. This checks the plan without sending input. The log tells you whether live client bounds were available.
3. Press **Run workflow** once. Watch the car reach the green signal, the cell follow two bends and the amber beacon turn green. The final color check confirms the result. You can cover the practice window while it runs. Keep it open and out of the minimized state.
4. Select the **Drag** step to inspect its two waypoints. In **Script**, compare it with the [complete six-step exercise](examples/night-harbor.txt). Closing and reopening the room preserves your edited steps in Studio.

The practice room uses a temporary game mode. Returning to an ordinary project restores your normal setting.

## Edit without losing your place

| Goal | Keyboard or control |
| --- | --- |
| Add a new action | **Ctrl+K** searches English, Vietnamese with or without accents, and script names such as `WAIT_COLOR`. Use the arrow keys and Enter to open the editor. Esc leaves the workflow unchanged. |
| Find an existing step | **Ctrl+F** on the **Steps** tab. Enter and Shift+Enter move between matches. Search for a note or a row such as `#3`. |
| Skip a step temporarily | Select a row and press **Space**. The **Skipped** label stays visible until you enable the step again. |
| Change order or duplicate | **Alt+↑** and **Alt+↓** move a selected row. **Ctrl+D** duplicates it. **Ctrl+Z** undoes a workflow edit. |
| Reach another area | **F6** and **Shift+F6** move between the toolbar, setup, workflow and run controls. Use these to leave a script field where Tab indents text. |
| Fix a disabled run | Read the message above Record and Run. The nearby button leads to the affected setting or step when a correction is available. |
| Check the input mode | Click the mode name on the lower right. Open **Window & coordinates** below the schedule to review the reference size and scaling. |

Studio adapts to windows down to 800 × 460 logical pixels. On a narrow screen **Clear all** remains in **Edit**. The run and recording controls stay in place while the setup panel scrolls.

## Open a Steam game

Use a local, single-player or otherwise permitted test screen. Start with a short sequence and a repeat count of one. A game may save progress, record times or sync results through Steam.

| Goal | In Studio |
| --- | --- |
| Choose a game without starting it | Select **Steam**, search by title or App ID and choose **Link only**. Enter links the selected game without starting it. |
| Connect for recording or capture | Choose **Open & connect**. This opens the game through Steam if needed and does not execute the workflow. A locked project can reconnect directly. |
| Handle a launcher or loading screen | Set **Startup delay (s)** in the Steam dialog. After a fresh launch, Studio waits and verifies the window again. Use a visual wait for the first interactive screen. |
| Start a closed game on playback | Enable **Launch on Run if closed**. With this off, open the game before pressing Run. |
| Keep a tested setup together | Select game mode 2 or 3, then **Lock this game and mode**. Opening a saved project never changes your active input mode. |
| Rehearse a small change | Use **Check workflow** first. **Run step** and **Run from here once** send real actions and ignore the repeat schedule. |

Steam discovery uses the installed library manifests. Studio checks the AppID, title, installation folder and ownership of the selected window. If installations conflict, check the library in Steam. A separate, unpinned project can target an already running window manually.

### A real two-player example

Choose **File → Steam example · PICO PARK Classic** to inspect the [54-step project](examples/pico-park-classic-local-1-1.json). Opening the example does not start a game. It targets **PICO PARK:Classic Edition** (Steam AppID `461040`) in foreground mode 2. It was exercised in a local two-player stage 1-1 run with default controls, a 1280 × 720 client and the game closed or at its initial title screen. The route uses 28 color checks. The first three and last two require three consecutive observations so that a single flash cannot advance those steps. The movement sequence keeps its original timing. Playing can change your local best time.

A different title screen, key mapping, save state, language, timing or aspect ratio can invalidate the route. Review the first color checks and make a copy before adapting it. A queued background click is no guarantee of a game response. In a separate Poly Bridge test the game did not react to a queued click, while foreground controls worked.

## Choose an input mode

| Mode | Best fit | What happens |
| --- | --- | --- |
| **1 · Strict background** | Everyday desktop windows | Targets compatible controls without taking over the physical pointer. Games that require raw input often ignore it. |
| **2 · Foreground game** | Games that require the active window | Activates the selected target and uses the real Windows keyboard and pointer stream. Keep the desktop free. Losing focus interrupts held input. |
| **3 · Background game** | A game that accepts posted window messages | Leaves the pointer free. Verify a visible response before building a longer sequence. A game may ignore every message. |
| **4 · Modern controls** | Desktop controls that respond to UI Automation | A control may take focus or interrupt typing. |
| **5 · Classic Win32 messages** | Legacy desktop windows | Sends window messages without moving the physical pointer. |

The default global shortcuts are **Ctrl+Shift+F8** for recording, **Ctrl+Shift+F9** for Run/Stop and **Ctrl+Shift+F10** for Pause/Resume. Check **F1 → Shortcuts** and change a busy or conflicting combination in **Settings → General**. If Run/Stop is unavailable, resolve it before starting. Pause or stop during a held gesture can end the step. Check the target before retrying.

## Build a workflow that can recover

- **Record briefly.** Recording starts on request and follows the selected foreground target. Enable pointer motion or timed drag paths under **Settings → Recording** if needed. A stationary left-button hold is a drag with identical endpoints. Right-click recording supports clicks.
- **Check a small region.** Capture a color or PNG from the game. Test the match in the editor, include a little room for movement and exclude similar buttons. A color threshold applies to one connected area. Use [a held visual wait](docs/visual-key-waits.md) to release movement as soon as a signal appears.
- **Ignore a brief flash.** In the image or color editor, expand the timing summary and set **Checks in a row** to 2 or 3. In a script, place `# CONFIRM 3` immediately before a visual step. A click needs a stable center as well as a match. Held waits always release on the first qualifying observation. [How repeated checks work](docs/visual-key-waits.md#consecutive-checks).
- **Check the outcome.** After a click, wait for the next screen or a changed color. Studio distinguishes submitted input from a visual condition it actually observed. A missing or blank frame cannot prove disappearance.
- **Adapt carefully.** Client coordinates follow the window when it moves. **Scale coordinates** maps the recorded client size to the current client. A different aspect ratio, a letterbox or a changed HUD may require new samples. Avoid moving or resizing during held gestures.
- **Find the original step.** Use **Ctrl+F** in the steps view, including a row number such as `#17`. Toggle **Follow steps** while running. In **Run log**, choose **Go to step** after an error. The original row can differ from the playback index when rows are disabled or a reusable function expands.
- **Keep a recoverable copy.** Open a JSON file with **Ctrl+O** or drop it into the window. If another editor has changed the file on disk, save your version under a different name and compare both copies.

### Script example

These lines are the first half of Night Harbor. The third step checks the signal before pressing Right, then releases the key when green appears. Times are in milliseconds. Run the full exercise in its own practice window.

```text
KEY R
WAIT_COLOR #68A5FF 9 240 9000 120 APPEAR 574 120 86 36
WAIT_COLOR #46E6A1 9 240 12000 100 APPEAR 574 120 86 36 HOLD RIGHT
```

The editor supports `CLICK`, `RIGHT_CLICK`, `DOUBLE_CLICK`, `DRAG`, `SCROLL`, `MOVE`, `TYPE`, `KEY`, `HOLD`, `WAIT`, `CALL`, `WAIT_IMAGE`, `CLICK_IMAGE`, `WAIT_COLOR` and `CLICK_COLOR`. Directives such as `# DELAY`, `# NOTE`, `# DISABLED`, `# WITH_KEYS`, `# DRAG_KEYS`, `# DRAG_POINT` and `# CONTINUE_KEYS` belong to the following step. Keep directives with that step when moving script lines.

## Inspect and share safely

A normal file open never starts playback. Preview mode disables live connection, recording, playback and global shortcuts. It edits a copy and asks for a destination on first save.

```powershell
.\BackgroundAutomationStudio.exe --preview --language vi --open ".\project.json"
```

Projects are local JSON. They may contain typed text, keystrokes, coordinates, window titles, embedded screenshots and notes. Review them before sharing. **Export report** writes timings, step kinds, source positions, counts and outcome codes, with up to 300 recent step entries. It excludes project text, screenshot pixels, key values, coordinates and window titles.

Visual checks can use visible screen pixels, Windows Graphics Capture for a covered window and a bounded PrintWindow fallback when available. Protected surfaces, exclusive fullscreen, stale game frames and higher-integrity targets can prevent reliable operation. Try a windowed or borderless local session. Studio does not inject code, install drivers, inspect game memory or bypass capture restrictions. Use it only where automation is permitted. See [SECURITY.md](SECURITY.md) for reporting issues.

## Build and verify from source

Use Windows x64 and the .NET 8 SDK selected by [global.json](global.json). Run these commands from the repository root.

```powershell
dotnet build .\BackgroundAutomationStudio.sln -c Release
dotnet test .\BackgroundAutomationStudio.sln -c Release --no-build
dotnet run --project .\BackgroundAutomationStudio -c Release
```

To validate the Steam example with [Studio.GameProbe](tools/Studio.GameProbe/README.md) offline, without opening Steam, capturing pixels or sending input, run the following command.

```powershell
dotnet run --project .\tools\Studio.GameProbe -c Release -- 461040 --project .\examples\pico-park-classic-local-1-1.json --mode foreground --check-only
```

See the separate verification guides for [practice room checks](tools/Studio.PracticeChecks/README.md), [editor checks](tools/Studio.ShellChecks/README.md), [desktop input checks](tools/Studio.DesktopChecks/README.md) and [capture endurance](tools/Studio.CaptureSoak/README.md). Their live modes are opt-in. Read the conditions for physical input before using them.

### Test the editor while the desktop is in use

```powershell
dotnet run --project .\tools\Studio.UiReview -c Release -- --workflow
```

This check exercises the WPF editor in memory with a temporary two-step project. It switches languages, searches for actions and steps, toggles blocks and verifies undo, redo and the original file. It never shows Studio, connects to Steam, sends physical input or registers shortcuts. Look for `OFFSCREEN_WORKFLOW_OK`. It covers the controls and bindings inside the process. It cannot verify the operating system's automation bridge or the packaged startup path.

To test a complete published EXE without using your own screen, run **Build and test** manually in GitHub Actions. Supply the stable tag and the EXE's trusted SHA-256. The manual job checks the version and digest, then runs the [packaged editor checks](tools/Studio.ShellChecks/README.md) in both languages on hosted Windows. Pushes and pull requests only run the noninteractive checks.

### Build the bilingual offline guide

```powershell
dotnet run --project .\tools\Studio.UiReview -c Release -- .\artifacts\ui-review
```

The review tool renders synthetic WPF windows and writes `HUONG-DAN.html` alongside the snapshots. It measures the visible controls in both languages and embeds the matching PNGs in the HTML. It checks every topic for missing translations, clipped markers and mismatched version labels. The optional [browser check](tools/Studio.UiReview/Guide/check.cjs) uses Node.js, Playwright and installed Edge. With those available, run `node tools/Studio.UiReview/Guide/check.cjs artifacts/ui-review/HUONG-DAN.html` to exercise the offline file at four viewport sizes.

### Build the single-file Windows release

From a Git checkout, run PowerShell 7 x64 on Windows. The [packaging script](scripts/Publish-Studio.ps1) exports the committed source to a new directory under `artifacts`. Local edits, local projects and personal settings are excluded. It verifies the product version and commit, then runs the shell and practice bundle inspectors without launching Studio. It returns the paths to the EXE and `SHA256SUMS.txt`. Nothing is uploaded.

```powershell
$package = & .\scripts\Publish-Studio.ps1 -ExpectedCommit (git rev-parse HEAD)
$package | Format-List
```

The existing Windows CI job builds and inspects this package after testing. Its digest describes that particular build. Use the checksum published with the exact release you downloaded.

## Mini editions

The two optional Mini editions remain available as separate downloads.

- **[Foreground Recorder Mini](https://github.com/TDUmii/BackgroundAutomationStudio/releases/download/mini-v2.1.0/BackgroundAutomationRecorderMini.exe)** records clicks, right clicks, wheel input, key presses, and an optional sampled pointer path from one focused window, then plays that recording once through the normal physical Windows input stream. It keeps only the focused Engine 2 behavior and can also export portable JSON. Its lightweight recorder does not convert a drag gesture into a held-button `Drag` action. Use the complete Studio when drag recording is required.
- **[One Click Mini](https://github.com/TDUmii/BackgroundAutomationStudio/releases/download/mini-v2.1.0/BackgroundAutomationClickRepeaterMini.exe)** is the smallest edition. It focuses one selected window, moves the physical pointer to one client-relative point, and repeats that click with an interval, count, infinite mode, press duration, point picker, and global start or stop shortcut. Cancel point selection with its button or `Escape`; completed, stopped, and error results remain visible until the next operation.

Each mini download is one self-contained Windows x64 EXE that needs no separate .NET installation or adjacent runtime files. Both default to English, include Vietnamese, use `CTRL+SHIFT+F9` for playback start or stop when the shortcut is available, and omit OpenCV and the full Studio editor to reduce download size. Both Mini editions intentionally take foreground focus and use the physical mouse or keyboard. They pause when the selected target loses focus and continue after it regains focus. They are not background automation and cannot leave the pointer free during playback. They do not replace the complete Studio release.
