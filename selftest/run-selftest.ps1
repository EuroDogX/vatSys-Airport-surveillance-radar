<#
    Builds and runs AirportSurveillanceRadarSelfTest.exe.

    The test loads vatSys.exe the way the plug-in does inside vatSys (32-bit process, vatSys.exe next
    to the test binary) and checks the reflection recipe against the installed vatSys build, including
    a live ASDControlDX round trip. It does not start vatSys.

    Layout it needs:
        selftest\            AirportSurveillanceRadarSelfTest.cs
        dist\                AirportSurveillanceRadar.dll        (built by ..\build.ps1)

    Usage:
        powershell -ExecutionPolicy Bypass -File .\run-selftest.ps1
        powershell -ExecutionPolicy Bypass -File .\run-selftest.ps1 -SkipRun
        powershell -ExecutionPolicy Bypass -File .\run-selftest.ps1 -KeepRunDir
        powershell -ExecutionPolicy Bypass -File .\run-selftest.ps1 -Previews   (regenerate the README pictures)
#>
[CmdletBinding()]
param(
    [string]$VatSysBin = 'D:\Application\vatSys\bin',
    [string]$CscPath,
    [string]$RunDir,
    [switch]$Rebuild,
    [switch]$SkipRun,
    [switch]$KeepRunDir,
    [switch]$Previews
)

$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here
$bin = Join-Path $here 'bin'

# The test compiles against dist\AirportSurveillanceRadar.dll, so a stale build would be tested. -Rebuild runs
# ..\build.ps1 first; without it, the current dist\ is used as-is.
if ($Rebuild) {
    Write-Host "rebuilding the plug-in ..."
    & (Join-Path $root 'build.ps1') -VatSysBin $VatSysBin
    if ($LASTEXITCODE -ne 0) { throw "plug-in build failed with exit code $LASTEXITCODE" }
    Write-Host ''
}

function Get-CscPath {
    param([string]$Explicit)
    if ($Explicit) { return $Explicit }

    foreach ($frameworkDir in @("$env:WINDIR\Microsoft.NET\Framework\v4.0.30319", "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319")) {
        $csc = Join-Path $frameworkDir 'csc.exe'
        if (Test-Path $csc) { return $csc }
    }

    throw 'No csc.exe found. Pass one with -CscPath.'
}

$csc = Get-CscPath -Explicit $CscPath
if ($csc -match '(\\Microsoft\.NET\\Framework(?:64)?\\v4\.0\.30319)\\csc\.exe$') {
    $framework = $csc -replace '\\csc\.exe$', ''
} else {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}

New-Item -ItemType Directory -Force -Path $bin | Out-Null

# The build folder holds the test binary only. vatSys itself is never copied into the repository:
# the run folder gets hard links to the installed files, so the test loads vatSys' own assemblies
# in place. Old runs may have left real copies behind; remove everything except the test binary.
if (Test-Path $bin) {
    Get-ChildItem -LiteralPath $bin -File -Force |
        Where-Object { $_.Name -notlike 'AirportSurveillanceRadarSelfTest.*' } |
        Remove-Item -Force -ErrorAction SilentlyContinue
}

$pluginDll = Join-Path $root 'dist\AirportSurveillanceRadar.dll'
if (-not (Test-Path $pluginDll)) { throw "AirportSurveillanceRadar.dll not built yet. Run ..\build.ps1 first." }

$references = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Drawing.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $framework 'System.ComponentModel.Composition.dll'),
    (Join-Path $VatSysBin 'vatSys.exe'),
    $pluginDll
)

foreach ($reference in $references) {
    if (-not (Test-Path $reference)) { throw "Missing reference: $reference" }
}

$exe = Join-Path $bin 'AirportSurveillanceRadarSelfTest.exe'
$arguments = @(
    '/nologo',
    '/target:exe',
    '/langversion:5',
    '/platform:x86',
    '/main:AirportSurveillanceRadarSelfTest',
    '/debug:pdbonly',
    "/out:$exe"
)
$arguments += ($references | ForEach-Object { "/reference:$_" })
$arguments += (Join-Path $here 'AirportSurveillanceRadarSelfTest.cs')

Write-Host "csc    : $csc"
Write-Host "plugin : $pluginDll"
Write-Host "output : $exe"
Write-Host ''

& $csc @arguments
if ($LASTEXITCODE -ne 0) { throw "Self test build failed with exit code $LASTEXITCODE" }

if ($SkipRun) { Write-Host 'built only (-SkipRun)'; exit 0 }

# vatSys.exe.config does not enable <loadFromRemoteSources>, so the CLR refuses to load an assembly
# that still carries the Internet zone mark. The test therefore runs from a scratch folder that is
# unblocked first (and removed afterwards unless -KeepRunDir is given). It normally lives under the
# plug-in folder; pass -RunDir to put it anywhere else (e.g. inside Documents\vatSys Files).
if (-not $RunDir) {
    $RunDir = Join-Path $here 'run'
}
if (Test-Path $RunDir) { Remove-Item $RunDir -Recurse -Force -ErrorAction SilentlyContinue }
$runBin = Join-Path $RunDir 'bin'
New-Item -ItemType Directory -Force -Path $runBin | Out-Null

# vatSys is linked, not copied: the test loads the installed assemblies in place. Only the test
# binary and the plug-in under test are real files in the run folder.
function Add-TestFile {
    param([string]$Source, [string]$Destination, [switch]$Link)
    if (Test-Path $Destination) { Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue }
    if ($Link) {
        try {
            New-Item -ItemType HardLink -Path $Destination -Target $Source -Force | Out-Null
            return
        } catch {
            # different volume, or hard links not allowed: fall back to a copy
        }
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}

foreach ($file in (Get-ChildItem -LiteralPath $bin -File -Force)) {
    Add-TestFile $file.FullName (Join-Path $runBin $file.Name)
}
Add-TestFile $pluginDll (Join-Path $runBin 'AirportSurveillanceRadar.dll')
$pluginPdb = Join-Path $root 'dist\AirportSurveillanceRadar.pdb'
if (Test-Path $pluginPdb) { Add-TestFile $pluginPdb (Join-Path $runBin 'AirportSurveillanceRadar.pdb') }

Add-TestFile (Join-Path $VatSysBin 'vatSys.exe') (Join-Path $runBin 'vatSys.exe') -Link
foreach ($extra in 'vatSys.exe.config', 'vatSys.xml') {
    $source = Join-Path $VatSysBin $extra
    if (Test-Path $source) { Add-TestFile $source (Join-Path $runBin $extra) }
}

# vatSys' own dependencies have to be resolvable next to the test binary, exactly as they sit next
# to vatSys.exe: Assembly.GetType() returns null (or throws) for a type whose base type cannot be
# loaded, and ASDControlDX derives from SharpDX.Windows.RenderControl. The huge native binaries
# and the voice stack are not needed.
$skipDependencies = @(
    'libcef.dll', 'libEGL.dll', 'libGLESv2.dll', 'd3dcompiler_47.dll', 'chrome_elf.dll',
    'e_sqlite3.dll', 'GeoVR.Client.dll', 'CefSharp.Core.Runtime.dll'
)
$dependencyCount = 0
foreach ($dependency in (Get-ChildItem -LiteralPath $VatSysBin -Filter '*.dll' -File)) {
    if ($skipDependencies -contains $dependency.Name) { continue }
    Add-TestFile $dependency.FullName (Join-Path $runBin $dependency.Name) -Link
    $dependencyCount++
}
Write-Host "dependencies: $dependencyCount DLL(s) linked from $VatSysBin"

# Only the real copies are unblocked; doing this on a hard link would also clear the mark on the
# installed vatSys file it points at.
foreach ($name in 'AirportSurveillanceRadarSelfTest.exe', 'AirportSurveillanceRadarSelfTest.pdb',
    'AirportSurveillanceRadar.dll', 'AirportSurveillanceRadar.pdb', 'vatSys.exe.config') {
    $file = Join-Path $runBin $name
    if (-not (Test-Path $file)) { continue }
    $streams = Get-Item -LiteralPath $file -Stream * -ErrorAction SilentlyContinue
    if ($streams | Where-Object { $_.Stream -eq 'Zone.Identifier' }) { Unblock-File -LiteralPath $file }
}

$testExe = Join-Path $runBin 'AirportSurveillanceRadarSelfTest.exe'

# The profile that has airports in it (the test can find one itself, but naming it makes the run
# reproducible). No PNGs are written unless -Previews is asked for; the chart checks render in memory.
$airspace = Get-ChildItem -Path (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'vatSys Files\Profiles') `
    -Recurse -Filter 'Airspace.xml' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match 'ZSHA' } | Select-Object -First 1
$previewDir = Join-Path $here 'generated'
if ($Previews) { New-Item -ItemType Directory -Force -Path $previewDir | Out-Null }

Write-Host "running : $testExe"
Write-Host "airspace: $(if ($airspace) { $airspace.FullName } else { '<auto>' })"
Write-Host "previews: $(if ($Previews) { $previewDir } else { 'off' })"
Write-Host ''

Push-Location $runBin
$previousProfile = $env:ASR_PROFILE_DIR
$env:ASR_PROFILE_DIR = Join-Path $RunDir 'profile'
try {
    if ($Previews) {
        if ($airspace) { & $testExe $airspace.FullName $previewDir '--previews' }
        else { & $testExe '' $previewDir '--previews' }
    } else {
        if ($airspace) { & $testExe $airspace.FullName $previewDir }
        else { & $testExe '' $previewDir }
    }
    $testExit = $LASTEXITCODE
} finally {
    $env:ASR_PROFILE_DIR = $previousProfile
    Pop-Location
}

if (-not $KeepRunDir) { Remove-Item $RunDir -Recurse -Force -ErrorAction SilentlyContinue }

exit $testExit

