# Desktop release qualification - 2026-12-04

Status: qualified release candidate for the implemented trusted-project Windows x64 workflows. This is not a claim of universal provider compatibility or completion of every design-artboard detail.

## Evidence

| Check | Result |
| --- | --- |
| Release test suite | 160 passed, 0 failed, 2 skipped (162 total) |
| Separately executed opt-in real HTTPS Quick Tunnel test | Passed; temporary authenticated access, unauthorized rejection and revocation |
| Combined distinct tests | 161 passed, 0 failed, 1 skipped |
| Remaining skip | Windows symbolic-link creation privilege unavailable; junction confinement passed separately |
| Concurrent collaboration fixture | 16 identities, 112 successful HTTP requests in 6.169 seconds during the full suite; isolated files, operation IDs and edit histories |
| Native desktop publish | Successful, self-contained Windows x64 |
| Smoke tests | Graphite, violet, mono and light each exited 0; all eight views rendered and real board/edit, approval and owner undo handlers exercised |

The final publish differs from the full backend suite build only by the desktop idle refresh fallback adjustment. All four final smoke tests ran against that published executable.

Artifact: dist/ramca-desktop/RAMCA.exe
Size: 164366274 bytes (approximately 156.75 MiB)
SHA-256: 9C3A6991F18022663FC6DAD18555B009967B322D6F4B8C5EE60BD469997FEDBB

### Short desktop resource samples

Each sample measured the fixture desktop for approximately five seconds after smoke operations. CPU is a percentage of one logical core, not total machine CPU. These short samples are not a long-duration idle or production workload benchmark.

| Preset | Working set (MiB) | Private bytes (MiB) | CPU (% one logical core) |
| --- | ---: | ---: | ---: |
| Graphite Blue | 105.8 | 32.0 | 7.51 |
| Deep Violet | 105.2 | 31.8 | 7.17 |
| Slate Mono | 101.4 | 31.4 | 1.25 |
| Light | 101.5 | 31.7 | 0.31 |

## Reproduce

From the repository root on Windows with .NET 10 SDK:

    dotnet test tests/LocalIdeBridge.Tests/LocalIdeBridge.Tests.csproj -c Release
    $env:RAMCA_QA_QUICK_TUNNEL = '1'
    dotnet test tests/LocalIdeBridge.Tests/LocalIdeBridge.Tests.csproj -c Release --filter 'FullyQualifiedName~Real'
    Remove-Item Env:RAMCA_QA_QUICK_TUNNEL
    dotnet publish src/Ramca.Desktop/Ramca.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/ramca-desktop
    foreach ($preset in @('graphite','violet','mono','light')) {
        $target = Join-Path (Get-Location) ("dist/qa-" + $preset + "-" + [guid]::NewGuid().ToString('N'))
        $proc = Start-Process -FilePath (Join-Path (Get-Location) 'dist/ramca-desktop/RAMCA.exe') -ArgumentList @('--smoke-test', ('"' + $target + '"'), $preset) -Wait -PassThru
        if ($proc.ExitCode -ne 0) { throw "Smoke failed: $preset" }
        Get-Content (Join-Path $target 'smoke-result.txt')
    }
    Get-FileHash dist/ramca-desktop/RAMCA.exe -Algorithm SHA256

The opt-in test creates a temporary public tunnel to a disposable fixture, not an existing user project. Smoke runs use new isolated portable homes. Generated binaries, fixture data and screenshots are intentionally not committed.

## Remaining boundaries

- Individual third-party AI chat providers have not all been exercised end-to-end. The real HTTPS transport is verified; provider ability to call it and stay active varies.
- Native screenshots are produced by the smoke harness; full visual parity, interactive accessibility and every DPI/layout combination are not certified.
- Theme presets persist and take effect on next launch. Immediate palette/font and all design settings are not implemented. Listener/resource controls require configuration and restart.
- Task scope constrains file tools, not arbitrary trusted build/test executables. No OS-level sandbox or guarantee against a hostile external writer.
- Undo supports verified compatible text changes, paired renames and inverse candidate proposals, not arbitrary semantic dependency analysis or whole-task atomic undo.
- Review gates are project-wide and independent of submitting identity, not proof of all contributor provenance. Evidence remains agent-reported.
- Candidate archival is explicit, only for verified integrated clean worktrees. No timer deletes unique work.
- No long-duration performance soak, code-signing certification or installed upgrade test against the user's live data is claimed.
