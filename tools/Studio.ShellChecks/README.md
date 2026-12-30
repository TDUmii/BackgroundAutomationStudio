# Packaged Studio shell checks

This Windows x64 acceptance tool starts the packaged Studio executable in its public `--preview` mode. It tests the document editor through Windows UI Automation. The tool has no project reference to Studio. Use it on the final executable extracted from a trusted package.

## Build and run offline checks

From the repository root, use the .NET 8 SDK with its Windows desktop targeting pack.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '4'
dotnet build .\tools\Studio.ShellChecks\Studio.ShellChecks.csproj -c Release
$checks = '.\tools\Studio.ShellChecks\bin\Release\net8.0-windows\Studio.ShellChecks.exe'
& $checks --self-test
```

No arguments, `--headless` and `--self-test` all run the same checks. They cover argument handling, process and command restrictions, expected check results, fake monitor coordinates, clipped or overlapping controls, and compressed and uncompressed bundle entries. No desktop or installed Studio is required. The success marker is `SHELL_CHECKS_SELF_TEST_OK`.

Offline assertions also cover the curve editor's opt-in flag, owner and provider identity, modal command restrictions, X/Y readout and expected script. These tests do not instantiate WPF controls. A live pass is required to exercise WPF binding and UI Automation providers.

The offline Find checks validate flag combinations, command permissions, one-based selection, exact result counts and the temporary Vietnamese note used in the live pass.

Use `--chooser` with `--live` to check the language switch and action catalog in a temporary preview. This opt-in permits opening and dismissing the list, editing its search field and clearing its filters. It checks an unaccented Vietnamese query, a script keyword, no-match recovery, the original step count, script and clean undo history. It never invokes a search result. Language changes in preview do not persist to the user's settings.

The Studio 3.1 chooser check also requests a small 816 × 476 window, scaled for the preview's DPI and capped at its original size. It checks 16 controls for overlap and clipping. It reads the position and action type exposed for each wait row and its checkbox, switches languages and checks those accessible names again. It confirms that the help and mode shortcuts are disabled while the chooser is open. The check does not open the guide or change the input mode.

## Inspect a release without starting it

Copy the 64-digit SHA-256 **of the extracted executable** from a trusted build record. A ZIP digest covers a different file. Use an absolute path on a fixed local drive without directory links.

```powershell
$studio = 'D:\VerifiedPackage\BackgroundAutomationStudio.exe'
$trustedExeHash = '<replace with the verified executable SHA-256>'
& $checks --inspect --exe $studio --sha256 $trustedExeHash
```

`SHELL_CHECKS_PACKAGE_OK` indicates that the executable digest, Windows product identity, minimum major version 3, managed assembly, preview markers and named WPF controls matched. The tool reads .NET 8 single-file bundle header v6, including compressed managed entries, without loading Studio code. It keeps the verified file open for reading through each check. A local multi-file developer build is also accepted. Its adjacent `BackgroundAutomationStudio.dll` is inspected and locked too. The supplied executable digest alone does not authenticate the DLL or other adjacent files. Verify the whole release first.

## Opt in to the visible acceptance pass

Use an unlocked local Windows session in which the Studio window fits. Leave the test windows alone until completion. Supply `--language en` or `--language vi` for one language, or use `both` for both.

```powershell
& $checks --live --exe $studio --sha256 $trustedExeHash --language both
if ($LASTEXITCODE -ne 0) { throw 'Studio shell checks failed' }
```

A successful run ends with `SHELL_CHECKS_OK languages=en,vi`. Exit code 2 indicates invalid arguments. Code 1 indicates a failed check, interruption or timeout. Ctrl+C requests cancellation. Each preview has an independent timeout and is cleaned up before the next language.

The first process loads a new two-step Steam project, checks that it is clean and invokes its Close button. A separate process per language then edits another temporary copy.

| Area | Evidence required |
| --- | --- |
| Startup | The launched PID exposes the `StudioPreview` window and correct localized preview label. The project name, Steam title and two workflow rows match the generated fixture. |
| Isolation | Steam access, target picking, playback and recording are disabled. The document title, Steam target and disabled commands are rechecked before commands. |
| Layout | Twelve controls have nonempty bounds inside the window and do not overlap. When space permits, the checker shrinks the preview to 956 × 616 logical pixels and restores its original size without requesting focus or changing Z order. |
| Workflow | Toggle the block palette, run Check, switch tabs, append a step in the script editor, undo and redo it. |
| Validation | A zero repeat count blocks Check. Restoring a valid count re-enables it. Invalid script text blocks editing commands. Restoring the last valid script preserves all three steps. |
| Client bounds | Check rejects x=800 and accepts x=799 on an 800 × 450 reference client. A successful Check must explicitly report unchecked live coordinates and no input sent. |
| Document integrity | The edited copy shows the dirty marker. The original fixture remains byte-for-byte unchanged after each process exits. |

## Optional workflow Find check

Use `--find` on a preview build that includes the Find bar. The flag can be combined with `--curve`. Both flags require `--live`.

```powershell
& $checks --live --find --exe $studio --sha256 $trustedExeHash --language both
if ($LASTEXITCODE -ne 0) { throw 'Studio Find checks failed' }
```

The checker opens the bar through `FindButton` and edits `FindBox` through ValuePattern. It invokes only the Find navigation and close buttons for this interaction. It reads the selected workflow item independently of `FindStatusText` so a matching count on the wrong row fails the check.

1. On the clean document, go to `#2`. Search for `cho`, wrap forward and backward across two wait steps, then verify that a miss retains the original selection. Close and reopen the bar. The query must be empty, the script unchanged, the document clean and both history commands disabled.
2. On the unsaved copy, add a synthetic note to step three and find `Đích cuối` with `dich cuoi`. Check the note on the selected row. Reject `#0` without moving the selection. Confirm one Undo removes only the note, Redo restores it and another Undo returns to the fixture used by the curve check.

The final Find marker is `PASS <language> find preserved selection, script, undo history, unsaved state and preview interlocks`. The opt-in pass adds 100 seconds to the editor timeout. It exercises UI Automation interactions and cannot establish that keyboard shortcuts or focus restoration work. It never calls a focus API or sends keyboard or mouse events.

## Optional drag curve editor check

Add `--curve` to the live command to open the owned action editor twice per language. Run this option in an idle local desktop session. The checker never requests keyboard focus. Windows or WPF may still activate a modal dialog when Studio opens it. A plain `--live` pass never opens this editor. Inspection and headless checks reject `--curve`.

```powershell
& $checks --live --curve --exe $studio --sha256 $trustedExeHash --language both
if ($LASTEXITCODE -ne 0) { throw 'Studio curve editor checks failed' }
```

The checker replaces the temporary workflow with a single marked drag. It selects only that row and opens the application’s Edit command. It accepts an `ActionEditorDialog` only if the original preview is its direct native owner, the native and UI Automation PIDs still match the retained child, the window provider reports the same handle and the editor is modal. The preview must be disabled while the editor is open. Unexpected windows are never dismissed. The normal timeout is 100 seconds per preview. The opt-in editing pass allows 180 seconds.

The dialog must expose the endpoint and duration fields as `DragStartX`, `DragStartY`, `DragEndX`, `DragEndY` and `DragDuration`. The main edit command uses `EditStepButton`. The dialog's point and dismissal commands use `SetPointButton`, `RemovePoint`, `SaveButton` and `CancelButton`. The script checks exercise the following behavior.

1. Change all four endpoint fields and the duration through ValuePattern. Verify the slider range, both endpoints, midpoint and X/Y readouts before saving.
2. Add points out of order, replace a point at the same time, remove a temporary point and verify the interpolated position.
3. Reject a point at button-up. Shorten the duration to the final waypoint, check the localized error and disabled slider, then restore the valid duration.
4. Save the action into the temporary editor. Require exactly two `# DRAG_POINT` directives in increasing order at 200 and 600 ms, the original row marker and `DRAG 40 60 360 300 800`. Undo and redo must restore the complete scripts.
5. Reopen the action, change an endpoint and add a third point, then cancel. The saved script must be unchanged and the workflow must pass offline preflight.

The final curve marker is `PASS <language> curve survived action save, undo, redo, cancel and offline preflight without sending input`. The action's Save button only updates the in-memory workflow. The checker cannot invoke project Save, Save As or a file picker. Package inspection alone does not establish the presence of the modal automation IDs.

## Isolation and limitations

The harness creates only synthetic fixtures. All automation starts from the retained child process's main HWND. It sends no keystrokes or pointer events and never selects a user window, calls a focus API, reads the desktop automation tree, accesses the clipboard, captures screenshots, navigates a native file dialog or opens a game. It does not install hooks, alter real Studio settings or contact a remote service. The .NET runtime can populate its normal local single-file extraction cache.

Edited previews are terminated by the retained process handle to avoid opening an activating native save prompt. The check covers the dirty marker and source integrity, not the save prompt, Save As or persistence of edited projects. The clean pass exercises normal shutdown. The tool checks UIA control bounds, not glyph rendering or text truncation. Preview intentionally disables live Steam connectivity and input. Use the separate desktop and Steam checks for those behaviors.
