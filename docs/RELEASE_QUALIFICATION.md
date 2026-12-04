# Desktop release qualification - 2026-12-04

Status: qualified release candidate for the implemented trusted-project Windows x64 daily engineering workflows. Pixel-perfect artboard reproduction is not a release criterion.

## Evidence

| Check | Result |
| --- | --- |
| Release test suite with RAMCA_QA_QUICK_TUNNEL=1 | 163 passed, 0 failed, 1 skipped (164 total) |
| Real public HTTPS Quick Tunnel test | Passed in final suite |
| Remaining skip | Windows symbolic-link creation privilege unavailable; junction confinement passes separately |
| Concurrent collaboration fixture | Included in final suite: 16 identities and 112 authenticated requests |
| Native desktop release publish | Successful, self-contained Windows x64 |
| Expanded smoke tests | Graphite, violet, mono, light each exited 0 |
| Actual first-run form | Explicit trust, workspace and preset saved; deferred trust removal and staged restart preferences checked |
| Named collaboration | Private composer, approval/decline, file edit and owner undo; non-default-room invitations and identity resume |
| Private tunnel configuration | Invalid values rejected, local credential persistence/replacement/disable verified with a non-executable fixture; no real private account used |

Artifact: dist/ramca-desktop/RAMCA.exe
Size: 164431298 bytes (approximately 156.81 MiB)
SHA-256: F01EB76749456135E49FC42C49A75E4D52AD29B62E83C9C9511429BBBF743252

### Short resource samples

Measured after the isolated smoke operations, not a long-duration idle or production workload benchmark. CPU is a percentage of one logical core.

| Preset | Working set (MiB) | Private bytes (MiB) | CPU (% one logical core) | Sample |
| --- | ---: | ---: | ---: | ---: |
| Graphite Blue | 112.3 | 35.5 | 3.23 | 30.00 s |
| Deep Violet | 108.0 | 34.3 | 4.69 | 5.00 s |
| Slate Mono | 111.9 | 35.3 | 12.82 | 5.00 s |
| Light | 111.9 | 35.1 | 12.50 | 5.00 s |

The short samples include post-operation work. No near-zero idle CPU or memory-leak certification is claimed.

## Reproduce

From the repository root on Windows with .NET 10 SDK:

    $env:RAMCA_QA_QUICK_TUNNEL = '1'
    dotnet test tests/LocalIdeBridge.Tests/LocalIdeBridge.Tests.csproj -c Release
    Remove-Item Env:RAMCA_QA_QUICK_TUNNEL
    dotnet publish src/Ramca.Desktop/Ramca.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/ramca-desktop
    foreach ($preset in @('graphite','violet','mono','light')) {
        $env:RAMCA_QA_IDLE_SECONDS = if ($preset -eq 'graphite') { '30' } else { '5' }
        $target = Join-Path (Get-Location) ("dist/qa-" + $preset + "-" + [guid]::NewGuid().ToString('N'))
        $proc = Start-Process -FilePath (Join-Path (Get-Location) 'dist/ramca-desktop/RAMCA.exe') -ArgumentList @('--smoke-test', ('"' + $target + '"'), $preset) -Wait -PassThru
        if ($proc.ExitCode -ne 0) { throw "Smoke failed: $preset" }
        Get-Content (Join-Path $target 'smoke-result.txt')
    }
    Remove-Item Env:RAMCA_QA_IDLE_SECONDS
    Get-FileHash dist/ramca-desktop/RAMCA.exe -Algorithm SHA256

The opt-in test creates a temporary public tunnel to disposable data. The smoke harness uses fresh isolated portable homes; generated executables, fixture data and screenshots are not committed.

## Remaining boundaries

- Private OpenAI account connectivity and individual third-party AI providers have not all been exercised end-to-end. The real public HTTPS transport is verified. Provider tool/network access and ability to keep working vary.
- GUI smoke tests cover major workflows, not every interactive control, accessibility combination or DPI. Visual design is intentionally practical rather than exact.
- Appearance applies on relaunch. Advanced TLS/bind-mode/custom-tunnel/executable policy settings remain in config. Restart preferences and trust removal are applied only on next desktop launch.
- Direct-call output locators are bounded to the current host lifetime. More extensive historical search and filtering remain optional improvements.
- Task scope constrains RAMCA file tools, not arbitrary trusted build/test executables. No OS-level sandbox or guarantee against a hostile external writer.
- Undo supports verified compatible text changes, paired renames and inverse candidate proposals, not arbitrary semantic dependency analysis or whole-task atomic undo.
- Review gates are project-wide and independent of submitting identity, not proof of all contributor provenance. Evidence remains agent-reported.
- Candidate archival is explicit and conservative. No timer deletes unique work.
- No long-duration soak, code-signing certification, or migration against the user's live state is claimed.
