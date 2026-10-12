<#
    Copies the AirportRunways plugin into one or more vatSys profiles and clears the download mark from
    the copied files (see unblock.ps1 for why that matters).

    Usage:
        powershell -ExecutionPolicy Bypass -File .\install.ps1
        powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai'
        powershell -ExecutionPolicy Bypass -File .\install.ps1 -ProfilePath 'C:\...\Profiles\ZSHA FIR Shanghai'
        powershell -ExecutionPolicy Bypass -File .\install.ps1 -AllProfiles
        powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai' -WhatIf

    Without -Profile/-ProfilePath/-AllProfiles it installs into 'ZSHA FIR Shanghai' when that profile
    exists, otherwise into the first profile found.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$VatSysFiles,
    [string]$Profile,
    [string]$ProfilePath,
    [switch]$AllProfiles,
    [string]$Source,
    [string]$FolderName = 'AirportRunways',
    [string]$DefaultProfile = 'ZSHA FIR Shanghai'
)

$ErrorActionPreference = 'Stop'
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not $Source) { $Source = Join-Path $scriptRoot 'dist' }
if (-not (Test-Path $Source)) { $Source = $scriptRoot }        # scripts shipped inside the plugin folder
if (-not $VatSysFiles) { $VatSysFiles = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'vatSys Files' }

$profilesRoot = Join-Path $VatSysFiles 'Profiles'
if (-not (Test-Path $profilesRoot)) { throw "vatSys profiles folder not found: $profilesRoot" }

# A profile is any folder that contains Profile.xml (top level, and one level down for the
# "PRC DEF\<FIR>" style grouping).
$profiles = Get-ChildItem -LiteralPath $profilesRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $top = $_
    if (Test-Path (Join-Path $top.FullName 'Profile.xml')) { $top }
    Get-ChildItem -LiteralPath $top.FullName -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName 'Profile.xml') }
}

if ($ProfilePath) {
    if (-not (Test-Path (Join-Path $ProfilePath 'Profile.xml'))) {
        throw "'$ProfilePath' is not a vatSys profile (no Profile.xml)"
    }
    $profiles = @(Get-Item -LiteralPath $ProfilePath)
} elseif ($Profile -and ($Profile -match '[\\/]' -or (Test-Path -LiteralPath $Profile))) {
    # -Profile was given a path (e.g. 'C:\...\Profiles\ZSHA FIR Shanghai')
    $resolved = (Resolve-Path -LiteralPath $Profile).Path
    if (-not (Test-Path (Join-Path $resolved 'Profile.xml'))) {
        throw "'$resolved' is not a vatSys profile (no Profile.xml)"
    }
    $profiles = @(Get-Item -LiteralPath $resolved)
} elseif ($Profile) {
    $profiles = $profiles | Where-Object { $_.Name -ieq $Profile }
    if (-not $profiles) { throw "no profile named '$Profile' under $profilesRoot" }
} elseif (-not $AllProfiles) {
    $preferred = $profiles | Where-Object { $_.Name -ieq $DefaultProfile }
    if ($preferred) {
        $profiles = @($preferred | Select-Object -First 1)
    } else {
        $profiles = @($profiles | Select-Object -First 1)
        Write-Host "No -Profile given and '$DefaultProfile' was not found: using '$($profiles[0].Name)'."
    }
    Write-Host "Installing into '$($profiles[0].Name)'. Use -AllProfiles to do every profile."
}

$files = Get-ChildItem -LiteralPath $Source -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.dll', '.pdb', '.ps1', '.cmd', '.md', '.config' }
if (-not $files) { throw "nothing to install from $Source (build first: .\build.ps1)" }

Write-Host "source : $Source"
Write-Host "files  : $(($files | Select-Object -ExpandProperty Name) -join ', ')"
Write-Host "targets: $(($profiles | ForEach-Object { $_.FullName }) -join ' | ')"
Write-Host ''

# Renders an absolute path as %USERPROFILE%\... when possible, so the printed Unblock-File command
# can be pasted verbatim.
function Format-UserPath {
    param([string]$Full)
    $profileRoot = [Environment]::GetFolderPath('UserProfile')
    if ($Full.StartsWith($profileRoot, [StringComparison]::OrdinalIgnoreCase)) {
        return '%USERPROFILE%' + $Full.Substring($profileRoot.Length)
    }
    return $Full
}

$unblockLines = New-Object System.Collections.Generic.List[string]

foreach ($target in $profiles) {
    $destination = Join-Path $target.FullName "Plugins\$FolderName"

    if (-not $PSCmdlet.ShouldProcess($destination, "install $FolderName")) { continue }

    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    # Only the files listed above are copied: a release archive kept next to them in dist\ must not end
    # up inside the plug-in folder (vatSys only loads *.dll from there, but it is clutter).
    foreach ($file in $files) { Copy-Item -LiteralPath $file.FullName -Destination $destination -Force }

    $unblocked = 0
    foreach ($file in (Get-ChildItem -LiteralPath $destination -File -Recurse)) {
        $streams = Get-Item -LiteralPath $file.FullName -Stream * -ErrorAction SilentlyContinue
        if ($streams | Where-Object { $_.Stream -eq 'Zone.Identifier' }) {
            Unblock-File -LiteralPath $file.FullName
            $unblocked++
        }
    }

    Write-Host ("installed -> " + $destination + "   (unblocked $unblocked file(s))")

    # Every copied file is unblocked above; these commands do the same thing by hand, in case a file
    # is ever copied in by hand.
    foreach ($name in ($files | Where-Object { $_.Extension -in '.dll', '.pdb', '.config' } | Select-Object -ExpandProperty Name)) {
        $shown = Format-UserPath (Join-Path $destination $name)
        $unblockLines.Add('powershell -NoProfile -Command "Unblock-File -LiteralPath ''' + $shown + '''"')
    }
}

if ($unblockLines.Count -gt 0) {
    Write-Host ''
    Write-Host 'Equivalent manual unblock command(s):'
    foreach ($line in $unblockLines) { Write-Host ("  " + $line) }
}

Write-Host ''
Write-Host 'Restart vatSys, then open the Main window or ASD window -> Tools -> Airport Runways.'

