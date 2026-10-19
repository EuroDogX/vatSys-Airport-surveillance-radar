<#
    Builds AirportSurveillanceRadar.dll (and .pdb) without Visual Studio.

    It compiles AirportSurveillanceRadar.cs against the assemblies that ship with the local vatSys installation.
    The compiler is the C# 5 compiler that is part of the .NET Framework (no download needed); a
    Roslyn csc.exe (e.g. <repo>\.build\roslyn\...\csc.exe) is preferred when present, and the
    sources are kept C# 5 compatible so either one works.

    Usage:
        powershell -ExecutionPolicy Bypass -File .\build.ps1
        powershell -ExecutionPolicy Bypass -File .\build.ps1 -VatSysBin 'D:\Application\vatSys\bin'
        powershell -ExecutionPolicy Bypass -File .\build.ps1 -CscPath 'C:\path\to\csc.exe' -OutDir 'C:\out'

    Output (default OutDir: .\dist, ready to be copied into a vatSys profile's Plugins folder):
        AirportSurveillanceRadar.dll, AirportSurveillanceRadar.pdb, install.ps1, unblock.ps1, Deploy.cmd, Unblock.cmd, README.md
#>
[CmdletBinding()]
param(
    [string]$VatSysBin,
    [string]$CscPath,
    [string]$OutDir,
    [switch]$DebugBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

function Find-VatSysBin {
    param([string]$Explicit)

    $candidates = @()
    if ($Explicit) { $candidates += $Explicit }
    $candidates += @(
        'D:\Application\vatSys\bin',
        'C:\Program Files (x86)\vatSys\bin',
        'C:\Program Files\vatSys\bin',
        'D:\Program Files\vatSys\bin'
    )

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path (Join-Path $candidate 'vatSys.exe'))) { return $candidate }
    }

    throw "vatSys\bin not found. Pass it with -VatSysBin, e.g. -VatSysBin 'D:\Application\vatSys\bin'"
}

function Get-CscPath {
    param([string]$Explicit)

    if ($Explicit) {
        if (-not (Test-Path $Explicit)) { throw "csc.exe not found at '$Explicit'" }
        return $Explicit
    }

    # Roslyn, if this repository or the machine happens to have it (nicer diagnostics, same output).
    $roslyn = Get-ChildItem -Path (Join-Path $root '.build') -Recurse -Filter 'csc.exe' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'net472' } | Select-Object -First 1
    if ($roslyn) { return $roslyn.FullName }

    $vs = Get-ChildItem -Path 'C:\Program Files\Microsoft Visual Studio', 'C:\Program Files (x86)\Microsoft Visual Studio' `
        -Recurse -Filter 'csc.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($vs) { return $vs.FullName }

    # The .NET Framework C# 5 compiler, always present on Windows.
    foreach ($frameworkDir in @("$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319", "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319")) {
        $csc = Join-Path $frameworkDir 'csc.exe'
        if (Test-Path $csc) { return $csc }
    }

    throw 'No csc.exe found. Pass one with -CscPath.'
}

$vatsysBin = Find-VatSysBin -Explicit $VatSysBin
$csc = Get-CscPath -Explicit $CscPath

# The .NET Framework compiler already references its own framework assemblies, so reference the
# matching flavour (Framework vs Framework64) to avoid duplicate-identity errors. Roslyn references
# nothing by default, so it gets the 32-bit framework assemblies explicitly (vatSys.exe is x86).
if ($csc -match '(\\Microsoft\.NET\\Framework(?:64)?\\v4\.0\.30319)\\csc\.exe$') {
    $framework = $csc -replace '\\csc\.exe$', ''
} else {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}

if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$references = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Drawing.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $framework 'System.ComponentModel.Composition.dll'),
    (Join-Path $vatsysBin 'vatSys.exe')
)

foreach ($reference in $references) {
    if (-not (Test-Path $reference)) { throw "Missing reference: $reference" }
}

$output = Join-Path $OutDir 'AirportSurveillanceRadar.dll'
$arguments = @(
    '/nologo',
    '/target:library',
    '/langversion:5',
    '/platform:x86',
    "/out:$output"
)

# /deterministic+ is only understood by Roslyn
if ($csc -notmatch 'Framework(64)?\\v4\.0\.30319') { $arguments += '/deterministic+' }

if ($DebugBuild) {
    $arguments += '/debug:full'
    $arguments += '/optimize-'
    $arguments += '/define:DEBUG;TRACE'
} else {
    $arguments += '/debug:pdbonly'
    $arguments += '/optimize+'
    $arguments += '/define:TRACE'
}

$arguments += ($references | ForEach-Object { "/reference:$_" })

# Every source in the plug-in folder (the self test lives in a sub-folder and is built separately).
$sources = Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName
if (-not $sources) { throw "no .cs sources in $root\src" }
$arguments += $sources
$arguments += (Join-Path $root 'src\Properties\AssemblyInfo.cs')

Write-Host "sources  : $(($sources | ForEach-Object { Split-Path $_ -Leaf }) -join ', ')"
Write-Host "csc      : $csc"
Write-Host "vatSys   : $vatsysBin"
Write-Host "output   : $output"
Write-Host ''

& $csc @arguments
$exitCode = $LASTEXITCODE
if ($exitCode -ne 0) { throw "Compilation failed with exit code $exitCode" }

# Ship the maintenance scripts with the binaries so they are available wherever the folder is copied.
foreach ($extra in 'unblock.ps1', 'Unblock.cmd') {
    $source = Join-Path $root $extra
    if (Test-Path $source) { Copy-Item $source $OutDir -Force }
}

# The build output is code and maintenance scripts only: the README lives in the repository (its
# pictures are there too), and no image is ever produced or copied into dist\.
foreach ($stale in 'README.md', 'README.en.md') {
    $path = Join-Path $OutDir $stale
    if (Test-Path $path) { Remove-Item -LiteralPath $path -Force }
}

foreach ($image in (Get-ChildItem -LiteralPath $OutDir -File -Recurse |
        Where-Object { $_.Extension -match '^\.(png|jpe?g|gif|bmp|ico)$' })) {
    Remove-Item -LiteralPath $image.FullName -Force
}

# vatSys.exe.config does not enable <loadFromRemoteSources>, so a plugin DLL that still carries the
# Internet zone mark (MOTW) fails to load with HRESULT 0x80131515. Clear the mark on everything we
# just produced; this is a no-op when no file is blocked.
$blocked = 0
foreach ($file in (Get-ChildItem -LiteralPath $OutDir -File -Recurse)) {
    $streams = Get-Item -LiteralPath $file.FullName -Stream * -ErrorAction SilentlyContinue
    if ($streams | Where-Object { $_.Stream -eq 'Zone.Identifier' }) {
        Unblock-File -LiteralPath $file.FullName
        $blocked++
    }
}
if ($blocked -gt 0) { Write-Host "unblocked $blocked file(s) in $OutDir" }

Get-Item $output, ($output -replace '\.dll$', '.pdb') -ErrorAction SilentlyContinue |
    Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize

Write-Host 'Build succeeded.'

