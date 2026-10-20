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

$pluginDll = Join-Path $root 'dist\AirportSurveillanceRadar.dll'
if (-not (Test-Path $pluginDll)) { throw "AirportSurveillanceRadar.dll not built yet. Run ..\build.ps1 first." }

Copy-Item $pluginDll (Join-Path $bin 'AirportSurveillanceRadar.dll') -Force
Copy-Item (Join-Path $VatSysBin 'vatSys.exe') (Join-Path $bin 'vatSys.exe') -Force
foreach ($extra in 'vatSys.exe.config', 'vatSys.xml') {
    $source = Join-Path $VatSysBin $extra
    if (Test-Path $source) { Copy-Item $source (Join-Path $bin $extra) -Force }
}

# vatSys' own dependencies have to sit next to the test binary, exactly as they sit next to vatSys.exe
# in the real installation: Assembly.GetType() returns null (or throws) for a type whose base type
# cannot be loaded, and ASDControlDX derives from SharpDX.Windows.RenderControl. Without SharpDX.* the
# reflection recipe looks broken although it is not. The huge native binaries and the voice stack are
# not needed, so they are skipped to keep the scratch folder small.
$skipDependencies = @(
    'libcef.dll', 'libEGL.dll', 'libGLESv2.dll', 'd3dcompiler_47.dll', 'chrome_elf.dll',
    'e_sqlite3.dll', 'GeoVR.Client.dll', 'CefSharp.Core.Runtime.dll'
)
$dependencyCount = 0
foreach ($dependency in (Get-ChildItem -LiteralPath $VatSysBin -Filter '*.dll' -File)) {
    if ($skipDependencies -contains $dependency.Name) { continue }
    Copy-Item $dependency.FullName (Join-Path $bin $dependency.Name) -Force
    $dependencyCount++
}
Write-Host "dependencies: $dependencyCount DLL(s) copied from $VatSysBin"

$references = @(
    (Join-Path $framework 'System.dll'),
    (Join-Path $framework 'System.Core.dll'),
    (Join-Path $framework 'System.Drawing.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $framework 'System.ComponentModel.Composition.dll'),
    (Join-Path $VatSysBin 'vatSys.exe'),
    (Join-Path $bin 'AirportSurveillanceRadar.dll')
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

foreach ($file in (Get-ChildItem -LiteralPath $bin -File)) {
    Copy-Item $file.FullName (Join-Path $runBin $file.Name) -Force
}

foreach ($file in (Get-ChildItem -LiteralPath $RunDir -Recurse -File)) {
    $streams = Get-Item -LiteralPath $file.FullName -Stream * -ErrorAction SilentlyContinue
    if ($streams | Where-Object { $_.Stream -eq 'Zone.Identifier' }) { Unblock-File -LiteralPath $file.FullName }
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
    Pop-Location
}

if (-not $KeepRunDir) { Remove-Item $RunDir -Recurse -Force -ErrorAction SilentlyContinue }

exit $testExit

