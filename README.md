<img src="assets/logo.png" width="128" alt="Deorbit logo">

# Deorbit

A cleaner and disk explorer for Windows 11, where every tool is its own planet.
To deorbit something is to bring it down from orbit so it burns up, which is what this does with junk files.

**To start:** open `Deorbit.exe`. If you downloaded the source, build it first. Windows already has everything it needs:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

| Planet | Page | What it does | How it removes things |
| --- | --- | --- | --- |
| Earth | Clean | Temp files, browser and app caches, leftover updates, npm/pip caches | Permanently, after you confirm |
| Sun | Status | Live processor, memory, graphics, network and drive use | – |
| Jupiter | Disk space | Map of a whole drive, and its largest files | Recycle Bin |
| Saturn | Downloads | Archives you already unpacked, old installers, duplicate files | Recycle Bin |
| Neptune | Projects | `node_modules`, `.venv`, `.next`, `target` | Permanently, after you confirm |
| Mars | Apps | Runs an app's uninstaller, then looks for leftover folders | Recycle Bin for leftovers |
| Uranus | Startup | Switches apps on or off at sign-in | Removes nothing |
| Venus | Tune-up | DNS reset, SSD trim, Windows file repair | – |
| Moon | History | Everything Deorbit removed, and the folders you protected | – |

**Drag any planet** to turn it; let go while moving and it keeps gliding. **Double-click** it to give the page another planet. Your choice is remembered.

The specks around the planet on the Clean page are your junk: more junk, more specks, and they fall in as files are deleted.

## Safety

- Nothing is removed without a confirmation.
- Windows, Program Files, saved credentials, SSH keys and virtual disks are off limits.
- Links and junctions are never followed, so a cleanup cannot reach files stored somewhere else.
- Folders an app is using, and files that changed after the scan, are skipped.
- When removing duplicates, one copy always stays.
- The lock button on the Clean page protects a folder for good. Undo it in History.

Settings and history are in `%LOCALAPPDATA%\Deorbit`.

## Fast cleaning

Windows removes thousands of tiny files slowly, but a few big files hold nearly all the space. So Deorbit checks each folder, sets
it aside under a temporary name, frees the big files of all of them first, and sweeps up the crumbs in the background. If the app
is closed during that sweep, it finishes the next time it starts.

## Staying light

Only the planet's small square is repainted, at your screen's own speed; the rest of the window is painted once and left alone.
The planet rests while you work in another program. Scans run on a few low-priority threads. If Windows is set to show no
animations, planets only move when you drag them. Without a capable graphics card, the processor draws a simpler planet.

## Changing it

Close Deorbit, then rebuild with the compilers that are already part of Windows:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
powershell -ExecutionPolicy Bypass -File tests\ui.ps1
```

`-Test` runs the safety checks first and does not build if one fails. `ui.ps1` clicks through the finished app with dummy
files: it cleans, recycles, removes duplicates and uninstalls a dummy app. Planet colours and lighting are at the top of
`src\Planet.cs`; what the Clean page looks for is in `src\CleanRules.cs`.

## Credits

- Inspired by [Mole](https://github.com/tw93/mole) by tw93. Deorbit is a separate program with its own code and graphics, and is not affiliated with Mole.
- Planet maps by [Solar System Scope](https://www.solarsystemscope.com/textures/), based on NASA data, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Resized, and some darkened.
- Code licensed under GPL-3.0.
