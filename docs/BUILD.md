# Building RAMCA

Install the .NET 10 SDK on Windows, clone the repository, and double-click **Build.cmd**. Alternatively, run from PowerShell:

```powershell
.\build.ps1
```

Both self-contained executables are built from the same source and installed in the repository's `release` directory:

- `release\RAMCA.exe` — desktop application.
- `release\LocalIdeBridge.exe` — CLI application.

Both use the same core, tools, configuration, and runtime state. Run one host at a time. The CLI can also act as a client of the running host. You need the SDK to build, not to run the published executables.

The generated `ramca.local-state` marker makes both executables use a shared, per-release-path directory under `%LOCALAPPDATA%\RAMCA\instances`. This keeps credentials, databases, and managed candidates out of the source tree, so RAMCA can trust its own checkout. Settings displays the actual state directory. Rebuilding preserves it. Moving the release folder changes its default state location. An explicit `--home` or `LOCALIDEBRIDGE_HOME` overrides the default; keep that state outside trusted projects.

To update a separate existing portable installation, close its host and run:

```powershell
.\build.ps1 -OutputDirectory 'C:\path\to\RAMCA'
```

Existing portable state is retained. Back up state before moving installations. The build does not migrate credentials, kill running hosts, or overwrite a running executable. It checks the host lease before publishing, directs compiler intermediates into its own staging directory, uses backups only for rollback, and removes that staging directory and successful replacement backups. A normal build leaves only the current release binaries and marker; independent IDE builds and tests may still generate bin/obj directories.

Use `-StageOnly` for CI or disposable test packages under `dist`. Do not run a normal host from a staging package inside its source checkout.

The icon resources are generated from `logo.png` and the double-diamond mark. To regenerate them, run `scripts\Make-Icons.ps1`.
