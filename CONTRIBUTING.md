# Contributing to FreeKeeper

Thanks for helping out. Every change goes through a pull request and is reviewed by WedgeVault before it's merged.

## Reporting a bug or asking for something
Open an [issue](../../issues). For bugs, please include:
- your Windows version (Settings → System → About),
- the FreeKeeper version (Options → About),
- what you did, what you expected, and what happened instead,
- anything relevant from the **History** page.

## Sending a change
1. Fork the repository and create a branch for your change.
2. Keep it focused: one fix or feature per pull request.
3. Build with `.\build.ps1 -NoInstaller` and make sure it succeeds (the theme contrast check runs as part of it).
4. Describe what you changed and how you tested it.

## House rules
- **Nothing destructive without a way back.** Registry changes get a `.reg` backup first, the user's own files go to the
  Recycle Bin, and anything FreeKeeper changes is written to History.
- **Show before you touch.** Every action lists exactly what it will change before it changes it.
- **No network calls the user didn't ask for.** No telemetry, no update pings, no analytics.
- **No new dependencies** without a good reason — the app uses only .NET and Windows itself.
- Themes are colours and feel only: no logos, characters or other people's trademarks.

By submitting a pull request you agree that your contribution is licensed under the project's licence (GPL-3.0-or-later).
