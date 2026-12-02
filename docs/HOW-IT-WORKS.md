# How FreeKeeper works

## Layout
```
src/FreeKeeper.App/    WPF app: window, pages (Views), view-models, themes
src/FreeKeeper.Core/   the engines, no UI: cleaning, registry, programs, blocking, swatter, disk…
src/FreeKeeper.Cli/    freekeeper-cli.exe, using the same engines as the app
tools/ThemeCheck/      build-time contrast check for every theme
installer/             Inno Setup script
```
C# on .NET 11, WPF, no NuGet packages. A small hand-written MVVM layer lives in `ViewModels/Mvvm.cs`.
The app starts unelevated and asks for admin itself, so the tiny "this program is blocked" notice can run without a UAC prompt.
The release build is a self-contained, ReadyToRun folder, so no .NET install is needed.

## Principles
1. **Nothing destructive without a way back.** Registry changes write a `.reg` backup first; deleted scheduled tasks are saved as XML;
   the user's files go to the Recycle Bin. Junk caches and temp files are deleted outright — that's the point — and temp files younger
   than 24 hours are skipped.
2. **Analyze, then run.** Every page shows what it will touch, with sizes, before it touches it.
3. **No network calls the user didn't trigger** (winget updates, rule-list downloads).
4. **Fast.** Everything slow runs off the UI thread; lists are virtualized; live views pause when hidden.

Everything FreeKeeper changes is written to `%ProgramData%\FreeKeeper\history.jsonl` and shown on the History page.

## Pages and how they work
- **Cleaner**: built-in rules for Windows, browsers and common apps (`Core/Cleaning/RuleCatalog.cs`), plus optional winapp2.ini
  community rules. Community rules may never sweep a protected system or profile folder. Cookie cleaning deletes rows from the
  browsers' cookie databases through Windows' built-in SQLite (`winsqlite3.dll`) and keeps sites on the keep-list.
- **Scheduled clean**: a Task Scheduler task `\FreeKeeper\Scheduled clean` runs `FreeKeeper.exe --scheduled-clean` (no window),
  as the signed-in user, elevated. Open programs are skipped, never closed.
- **Registry**: conservative checks that only flag absolute paths on connected fixed drives that are definitely missing. The editor
  backs up every delete and overwrite. Snapshots are sorted, compressed files compared in one streaming pass.
- **Programs**: reads the Uninstall keys (both views, per-user and machine) and Store packages. The Install Monitor takes a
  before/after snapshot of installer locations and registry, and can remove what an installer added.
- **Updates**: parses `winget upgrade` output by its column positions and runs `winget upgrade --id … --exact --silent`.
- **Blocker**: launch blocks use Image File Execution Options — Windows starts `FreeKeeper.exe --blocked …` instead of the
  program. Internet blocks are a pair of Windows Firewall rules (in and out).
- **Slop Swatter**: a catalog of pushy extras (`Core/Swatter/SlopCatalog.cs`). Swatting ends processes, adds launch blocks, disables
  services, tasks and startup entries, writes policy values and removes Store apps. Everything except removed apps is recorded in
  `%ProgramData%\FreeKeeper\swatter.json` and put back exactly by Unswat.
  *Allow it this time:* the unelevated pop-up drops a request file and starts the hidden elevated task
  `\FreeKeeper\Slop Swatter helper` (registered while FreeKeeper runs as admin). The helper lifts that one block until the program
  has been closed for 15 seconds, then blocks it again.
- **Privacy**: each switch is a list of registry values with on/off states; applying writes a `.reg` backup of the old values first.
  The hosts editor keeps untouched lines byte-for-byte and manages one blocklist section between markers.
- **Disk Analyzer / Duplicates**: parallel scans that don't follow junctions; duplicates are matched by size, then partial hash,
  then full SHA-256.
- **Drive Wiper**: SSDs get TRIM; hard disks get overwrite passes. Wipe files are opened delete-on-close so nothing is left behind.

## Themes
All themes are data in `src/FreeKeeper.Core/Themes/themes.json`: palette tokens plus a few "signature" roles (gradients, patterns,
glows, button shape). `ThemeManager` turns an entry into WPF resources at runtime; the UI only uses `DynamicResource T.*` (tokens)
and `R.*` (roles). The default theme uses WPF's real Aero controls; the rest use `Theme/ThemedControls.xaml`.
`tools/ThemeCheck` enforces WCAG contrast for every theme and `build.ps1` stops if one fails.

## Command-line switches
| Switch | Purpose |
|---|---|
| `--page <name>` | Open on a page (home, cleaner, registry, programs, updates, startup, services, processes, blocker, slop, privacy, disk, duplicates, history, options) |
| `--scheduled-clean` | Clean what's ticked with no window (what the scheduled task runs) |
| `--no-elevate` | Don't ask for admin (read-only browsing) |
| `--unblock-all` | Remove every block FreeKeeper created and undo the Slop Swatter (the uninstaller runs this) |
| `--migrate` | Carry data, blocks and tasks over from pre-1.0 test builds (the installer runs this) |
| `--theme <id>` | Start with a theme without saving it |
| `--blocked <exe>`, `--swatter-helper` | Internal: the blocked-program notice and the Slop Swatter's elevated helper |
| `--analyze [--analyze-arg x]`, `--snap <png>`, `--snap-delay <ms>`, `--then-theme <id>`, `--make-icon <ico>` | Developer aids for testing and screenshots |
