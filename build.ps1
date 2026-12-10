[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [ValidateSet('win-x64','win-arm64')][string]$Runtime = 'win-x64',
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root 'release'
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
$separator = [IO.Path]::DirectorySeparatorChar
$root = $root.TrimEnd($separator)
$output = $output.TrimEnd($separator)
$inside = $output.StartsWith($root + $separator,[StringComparison]::OrdinalIgnoreCase)
if (!$StageOnly -and ($output -eq $root -or ($inside -and $output -ne (Join-Path $root 'release')))) {
    throw 'Use the repository release folder or an output folder outside the checkout.'
}
$marker = Join-Path $output 'ramca.local-state'
$localState = $inside -or [IO.File]::Exists($marker)
$state = $output
if (!$StageOnly -and $localState) {
    if (![IO.File]::Exists($marker) -and ((Test-Path (Join-Path $output 'config.json')) -or (Test-Path (Join-Path $output 'data')))) {
        throw 'Existing portable state found in release. Move that installation outside the checkout before building.'
    }
    $localData = [Environment]::GetFolderPath('LocalApplicationData')
    if (!$localData) { throw 'Local application data is unavailable.' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($output.ToUpperInvariant()))).Replace('-','').ToLowerInvariant()
    } finally { $sha.Dispose() }
    $state = Join-Path $localData ('RAMCA\instances\' + $hash)
}
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist ('release-' + [guid]::NewGuid().ToString('N'))
$cli = Join-Path $stage 'cli'
$desktop = Join-Path $stage 'desktop'
$package = Join-Path $stage 'package'
$artifacts = Join-Path $stage 'artifacts'
$lock = $null
$staged = @()
$keepStage = $false

function Publish([string]$Project,[string]$Destination) {
    & dotnet publish (Join-Path $root $Project) -c Release -r $Runtime --self-contained true --artifacts-path $artifacts -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $Destination
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $Project" }
}

try {
    if (!$StageOnly) {
        [void][IO.Directory]::CreateDirectory($output)
        $data = Join-Path $state 'data'
        [void][IO.Directory]::CreateDirectory($data)
        try {
            $lock = [IO.File]::Open((Join-Path $data 'host.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        } catch {
            throw "A RAMCA host may be running in $output. Close it before updating."
        }
    }

    [void][IO.Directory]::CreateDirectory($package)
    Publish 'src\LocalIdeBridge\LocalIdeBridge.csproj' $cli
    Publish 'src\Ramca.Desktop\Ramca.Desktop.csproj' $desktop
    foreach ($file in @((Join-Path $cli 'LocalIdeBridge.exe'),(Join-Path $desktop 'RAMCA.exe'))) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Expected executable missing: $file" }
        Copy-Item -LiteralPath $file -Destination $package
    }
    Get-ChildItem -LiteralPath $package -Filter '*.exe' | Get-FileHash -Algorithm SHA256 | Format-Table -AutoSize
    if ($StageOnly) {
        $keepStage = $true
        Write-Host "Staged package: $package"
        return
    }
    if ($localState -and ![IO.File]::Exists($marker)) {
        [IO.File]::WriteAllText($marker,'RAMCA uses per-installation local application data.')
    }
    foreach ($name in @('RAMCA.exe','LocalIdeBridge.exe')) {
        $target = Join-Path $output $name
        $temporary = Join-Path $output ('.ramca-update-' + [guid]::NewGuid().ToString('N') + '.tmp')
        $staged += [PSCustomObject]@{ Target=$target; Temporary=$temporary; Backup=$null; Installed=$false }
        Copy-Item -LiteralPath (Join-Path $package $name) -Destination $temporary
    }
    try {
        foreach ($item in $staged) {
            if ([IO.File]::Exists($item.Target)) {
                $item.Backup = $item.Target + '.previous-' + [guid]::NewGuid().ToString('N')
                [IO.File]::Replace($item.Temporary,$item.Target,$item.Backup)
            } else {
                [IO.File]::Move($item.Temporary,$item.Target)
            }
            $item.Installed = $true
        }
    } catch {
        foreach ($item in $staged) {
            if ($item.Installed -and $item.Backup -and [IO.File]::Exists($item.Backup)) {
                [IO.File]::Replace($item.Backup,$item.Target,$null)
            } elseif ($item.Installed -and !$item.Backup) {
                [IO.File]::Delete($item.Target)
            }
        }
        throw
    }
    # Both replacements succeeded. Backups were for transactional rollback only.
    foreach ($item in $staged) {
        if ($item.Backup -and [IO.File]::Exists($item.Backup)) {
            [IO.File]::Delete($item.Backup)
        }
    }
    Write-Host "Installed both executables in $output."
    Write-Host "Shared runtime state: $state (existing state retained)."
    Write-Host 'Run RAMCA.exe (desktop) or LocalIdeBridge.exe (legacy CLI), not both at once.'
} finally {
    try {
        foreach ($item in $staged) {
            if ([IO.File]::Exists($item.Temporary)) { [IO.File]::Delete($item.Temporary) }
        }
        # Keep only explicitly requested successful staging packages.
        if (!$keepStage -and (Test-Path -LiteralPath $stage)) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
        if (!$keepStage -and (Test-Path -LiteralPath $dist) -and
            @(Get-ChildItem -LiteralPath $dist -Force).Count -eq 0) {
            [IO.Directory]::Delete($dist)
        }
    } finally {
        if ($null -ne $lock) { $lock.Dispose() }
    }
}
