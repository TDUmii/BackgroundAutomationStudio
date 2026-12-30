# Studio.GameProbe

Use the probe from a Windows x64 checkout with the .NET 8 SDK. It builds against Studio's Steam session, workflow parser, visual checks and input runner. The full editor and the probe are separate programs. The probe is for one controlled run at a time.

## Start offline

Run from the repository root. This first command only builds the probe. The second checks the example against its pinned game and mode, expands function calls and validates the steps without connecting to Steam, creating a hotkey, capturing a frame or sending input.

```powershell
dotnet build .\tools\Studio.GameProbe -c Release
$probe = '.\tools\Studio.GameProbe\bin\Release\net8.0-windows10.0.19041.0\Studio.GameProbe.exe'
& $probe 461040 --project .\examples\pico-park-classic-local-1-1.json --mode foreground --check-only
```

Look for `OFFLINE_CHECK_OK AppID=461040 steps=54 mode=GameForeground inputs=0`. Offline validation cannot establish whether the game is installed, whether a live frame can be acquired or how the game responds to input.

## Inspect an installed title

```powershell
& $probe --list
& $probe 461040
```

The list reads the local Steam catalog. A numeric AppID by itself checks an already running game. Adding `--launch` allows Steam to open the game. A project with automatic launch enabled still needs an explicit `--launch` to start a closed game from the probe. A project that forbids automatic launch must already be open.

| Option | Behavior |
| --- | --- |
| `--project FILE.json` | Check the saved Steam profile and expand enabled steps. |
| `--run STEPS.txt` | Parse a standalone script. Use `--reference WIDTHxHEIGHT` for a reference client size. Script files have no external function library. |
| `--mode foreground` or `--mode background` | Required with either input file. Foreground uses physical input, background posts messages. A project lock must match. |
| `--check-only` | Offline preflight with the AppID, input file, mode and optional timeout only. |
| `--timeout SECONDS` | Total limit of 1 to 900 seconds, default 120. |
| `--wait MS` and `--after MS` | Delay before the first capture or after the last step, from 0 to 120,000 ms. |
| `--press MS` | Game input press duration from 10 to 1,000 ms, default 65. |
| `--before NEW.png` and `--capture NEW.png` | Save client frames to separate new paths. Never use a private desktop, account screen or chat for captures. |
| `--cover` | Show and activate a small test window. This changes foreground focus. Reserve the desktop first. |

## Live input is explicit

Omitting `--check-only` when using `--project` or `--run` sends actions once, irrespective of the saved repeat schedule. Choose a permitted local test scene, close the editor if it owns the emergency shortcut and keep the desktop free. **Ctrl+Shift+F9** stops the probe. The foreground preflight also rejects a script that would send this reserved shortcut. A launch or game action may update local progress or synchronize through the game.

A completed probe confirms that the runner finished. Check the visible state independently. Keep any captures and console output private. Exit code 0 means the requested check or run finished, 1 means an error and 2 means cancellation or timeout.
