<#
    Removes the "downloaded from another computer" mark (Zone.Identifier / MOTW) from the plugin
    files, so vatSys can load them.

    Why this is needed: vatSys.exe.config does not enable <loadFromRemoteSources>, so a plugin DLL
    that still carries the Internet zone mark fails with
        Could not load file or assembly ... Operation is not supported. (HRESULT: 0x80131515)
    Copying files out of a ZIP that Windows tagged (or from a network share) re-applies the mark,
    so run this after every extraction/copy.

    Usage:
        powershell -ExecutionPolicy Bypass -File .\unblock.ps1
        powershell -ExecutionPolicy Bypass -File .\unblock.ps1 -Path "C:\...\Plugins\AirportRunways"
        powershell -ExecutionPolicy Bypass -File .\unblock.ps1 -Path "C:\...\Profiles" -RecurseAll
#>
[CmdletBinding()]
param(
    [string[]]$Path,
    [switch]$RecurseAll
)

$ErrorActionPreference = 'Stop'

if (-not $Path -or $Path.Count -eq 0) { $Path = @(Split-Path -Parent $MyInvocation.MyCommand.Path) }

function Get-ZoneMark {
    param([string]$File)
    try {
        $streams = Get-Item -LiteralPath $File -Stream * -ErrorAction Stop
        return ($streams | Where-Object { $_.Stream -eq 'Zone.Identifier' } | Select-Object -First 1)
    } catch {
        return $null
    }
}

$total = 0
$unblocked = 0

foreach ($root in $Path) {
    if (-not (Test-Path -LiteralPath $root)) { Write-Warning "not found: $root"; continue }

    $item = Get-Item -LiteralPath $root
    if ($item.PSIsContainer) {
        $files = Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue
    } else {
        $files = @($item)
    }

    foreach ($file in $files) {
        $total++
        $mark = Get-ZoneMark -File $file.FullName
        if ($mark) {
            Unblock-File -LiteralPath $file.FullName
            $unblocked++
            Write-Host ("unblocked  " + $file.FullName)
        }
    }
}

Write-Host ''
if ($unblocked -eq 0) {
    Write-Host "Nothing to do: no file carried the zone mark ($total file(s) checked)."
} else {
    Write-Host "$unblocked of $total file(s) were blocked and are now unblocked."
}

