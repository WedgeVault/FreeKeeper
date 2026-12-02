# FreeKeeper

**Own your PC outright.** FreeKeeper is a free, open-source PC maintenance suite for Windows 10 and 11 —
cleaning, uninstalling, startup control, blocking, updates and privacy in one app, with a cozy Windows 7 look.

No subscription. No ads. No "upgrade to Pro". No telemetry. It only goes online when you press a button that says so.

> CCleaner started life as *Crap Cleaner*. FreeKeeper keeps that spirit and drops everything that came after it.

## What it does
| Page | What it does |
|---|---|
| Home | Drive space, drive health (SMART), live CPU and memory, a junk estimate, pending updates, next scheduled clean |
| Cleaner | Windows, browser and app caches. Analyze first, then clean. Cookie keep-list so you stay signed in, plus optional community rules (winapp2.ini) |
| Registry | **Issues**: a careful scan for entries that point at deleted files, every fix backed up. **Editor**: browse, edit, find, import/export. **Snapshots**: compare before and after |
| Programs | Desktop and Store apps: uninstall, quiet uninstall, repair, remove broken entries, sweep leftovers. **Install Monitor**: record an install, then remove everything it added |
| Updates | Finds out-of-date programs with winget and updates them silently |
| Startup | Run keys, Startup folders and scheduled tasks, compatible with Task Manager |
| Services | Start, stop and change startup type, with "safe to disable?" advice. Essential services are protected |
| Processes | Live CPU / memory / disk. End, end tree, suspend, priority, block from running, block from the internet |
| Blocker | Every launch block and internet block in one list, including whole folders |
| Slop Swatter | Shuts down the stuff Windows and big vendors push on you — Edge, Copilot, Widgets, Google and Adobe updaters, licence checkers, promo apps and more. If something swatted tries to start, you get an **"Allow it this time?"** pop-up. **Unswat** puts it all back |
| Privacy | 23 reversible Windows privacy switches that show the exact setting they change, plus a hosts file editor with optional ad/tracker blocklists |
| Disk Analyzer | Treemap of what's using space, file types and largest files. **Drive Wiper**: TRIM for SSDs, overwrite for hard disks |
| Duplicates | Finds files with identical contents; always keeps at least one copy |
| History | Every change FreeKeeper made, with undo where possible |
| Options | 16 themes, scheduled cleaning, cookie keep-list, community rules |

## Safety first
- Registry changes are exported to a `.reg` backup before they happen; deleted scheduled tasks are saved; your own files go to the Recycle Bin.
- Everything is shown before anything is changed.
- Backups and history live in `%ProgramData%\FreeKeeper`. Uninstalling FreeKeeper lifts every block it made and undoes the Slop Swatter.

## Install
Download `FreeKeeperSetup-x.y.z.exe` from the [Releases](../../releases) page and run it.

Windows may show *"Windows protected your PC"* the first time, because the installer isn't code-signed yet.
Click **More info → Run anyway**. FreeKeeper asks for administrator rights when it starts, because most of what it does needs them.

## Command line
`freekeeper-cli.exe` is installed next to `FreeKeeper.exe`:

```
freekeeper-cli analyze [--rules id,id] [--verbose]   show what would be cleaned
freekeeper-cli clean   [--rules id,id] [--verbose]   clean it (open programs are skipped)
freekeeper-cli rules                                 list rule ids and which are ticked
freekeeper-cli updates                               list programs with updates (winget)
freekeeper-cli update <Id> [<Id>…] | --all           update them silently
freekeeper-cli schedule                              show the scheduled clean
```
Run it from an administrator terminal to include Windows' own temp folders.

## Building from source
Requires the .NET 11 SDK. The installer also needs Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1              # app into .\publish, installer into .\dist
.\build.ps1 -NoInstaller # app only
```
See [docs/HOW-IT-WORKS.md](docs/HOW-IT-WORKS.md) for how the pieces fit together.

## Contributing
Bug reports, ideas and pull requests are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence
FreeKeeper is free software under the [GNU General Public License v3.0 or later](LICENSE).
You may use, study, change and share it; if you share a changed version, it must stay open under the same licence.

The FreeKeeper name and logo belong to WedgeVault. Forks are welcome — please give yours a different name so people can tell them apart.

© 2026 [WedgeVault](https://wedgevault.com)
