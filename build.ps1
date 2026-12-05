[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'RAMCA-Release'),
    [ValidateSet('win-x64','win-arm64')][string]$Runtime = 'win-x64',
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($PSScriptRoot)
$output = [IO.Path]::GetFullPath($OutputDirectory)
$separator = [IO.Path]::DirectorySeparatorChar
if (!$StageOnly -and ($output.TrimEnd($separator) -eq $root.TrimEnd($separator) -or
        $output.StartsWith($root.TrimEnd($separator) + $separator,[StringComparison]::OrdinalIgnoreCase))) {
    throw 'The portable release must be outside the source repository. Use -StageOnly to build artifacts without starting a host.'
}
$stage = Join-Path $root ('dist\release-' + [guid]::NewGuid().ToString('N'))
$cli = Join-Path $stage 'cli'
$desktop = Join-Path $stage 'desktop'
$package = Join-Path $stage 'package'
[void][IO.Directory]::CreateDirectory($package)

function Publish([string]$Project,[string]$Destination) {
    & dotnet publish (Join-Path $root $Project) -c Release -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $Destination
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $Project" }
}
Publish 'src\LocalIdeBridge\LocalIdeBridge.csproj' $cli
Publish 'src\Ramca.Desktop\Ramca.Desktop.csproj' $desktop
foreach ($file in @((Join-Path $cli 'LocalIdeBridge.exe'),(Join-Path $desktop 'RAMCA.exe'))) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Expected executable missing: $file" }
    Copy-Item -LiteralPath $file -Destination $package
}
Get-ChildItem -LiteralPath $package -Filter '*.exe' | Get-FileHash -Algorithm SHA256 | Format-Table -AutoSize
if ($StageOnly) {
    Write-Host "Staged package: $package"
    return
}
[void][IO.Directory]::CreateDirectory($output)
$lock = $null
$staged = @()
try {
    $data = Join-Path $output 'data'
    [void][IO.Directory]::CreateDirectory($data)
    try {
        $lock = [IO.File]::Open((Join-Path $data 'host.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    } catch {
        throw "A RAMCA host may be running in $output. Close it before updating."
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
    Write-Host "Installed both executables in $output. Existing portable state was retained."
    Write-Host 'Run RAMCA.exe (desktop) or LocalIdeBridge.exe (legacy CLI), not both at once.'
} finally {
    foreach ($item in $staged) {
        if ([IO.File]::Exists($item.Temporary)) { [IO.File]::Delete($item.Temporary) }
    }
    if ($null -ne $lock) { $lock.Dispose() }
}
