# Building RAMCA

Use the desktop application for daily work. The CLI remains a separate executable with the same host and portable state format.

On Windows with the .NET 10 SDK:

```powershell
.\build.ps1
```

The default destination is the sibling folder `RAMCA-Release`, outside the source repository. It contains `RAMCA.exe` and `LocalIdeBridge.exe`. On first launch, the host creates its portable state beside the executables. Do not run two hosts against the same home. Keep this folder outside any project you want to trust.

To update an existing portable installation, close the application first, then run:

```powershell
.\build.ps1 -OutputDirectory 'C:\path\to\RAMCA'
```

Existing configuration, credentials, logs, and history are retained. Back up your portable state before updates. The script preserves displaced executables as versioned `.previous-*` backups. It never kills the running host.

For CI or inspection only, use `-StageOnly` to build both binaries in one disposable package below `dist`. Do not use that in-repository directory as a live portable home when developing RAMCA itself. The script builds before installing; an unsuccessful publish does not overwrite your installed binaries.

The two icon resources are generated from the original `logo.png` and the native double-diamond mark. To regenerate them, run `scripts\Make-Icons.ps1`.
