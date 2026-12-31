# SPDX-License-Identifier: GPL-3.0-only
<#
.SYNOPSIS
    One-click wrapper to build the CurveTamer bilingual (ZH / EN) Windows installer.
.EXAMPLE
    .\scripts\pack_installer.ps1
    .\scripts\pack_installer.ps1 -FromDir dist\AMD-Ryzen-CurveAlign-1.0.1-FMax-win-x64 -Version 1.0.1
    .\scripts\pack_installer.ps1 -SkipVerify
#>
[CmdletBinding()]
param(
    [string]$FromZip,
    [string]$FromDir,
    [string]$Version,
    [string]$OutputDir,
    [string]$Name,
    [string]$Iscc,
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'

function Find-Python {
    foreach ($cmd in @('python', 'py', 'python3')) {
        $found = Get-Command $cmd -ErrorAction SilentlyContinue
        if ($found -and $found.Source -notlike '*\WindowsApps\*') {
            return $found.Source
        }
    }
    $regPaths = @(
        'HKCU:\Software\Python\PythonCore\*\InstallPath',
        'HKLM:\Software\Python\PythonCore\*\InstallPath'
    )
    foreach ($pattern in $regPaths) {
        $items = Get-ItemProperty $pattern -ErrorAction SilentlyContinue | Sort-Object PSPath -Descending
        foreach ($item in $items) {
            if ($item.ExecutablePath -and (Test-Path $item.ExecutablePath)) {
                return $item.ExecutablePath
            }
        }
    }
    throw 'Python 3.10+ not found. Please install Python 3 or add it to PATH.'
}

$python = Find-Python
$repoRoot = Split-Path -Parent $PSScriptRoot
$script = Join-Path $PSScriptRoot 'build_installer.py'

$pyArgs = @($script)
if ($FromZip)   { $pyArgs += @('--from-zip', $FromZip) }
if ($FromDir)   { $pyArgs += @('--from-dir', $FromDir) }
if ($Version)   { $pyArgs += @('--version', $Version) }
if ($OutputDir) { $pyArgs += @('--output-dir', $OutputDir) }
if ($Name)      { $pyArgs += @('--name', $Name) }
if ($Iscc)      { $pyArgs += @('--iscc', $Iscc) }
if ($SkipVerify){ $pyArgs += '--skip-verify' }

Push-Location $repoRoot
try {
    & $python @pyArgs
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
} finally {
    Pop-Location
}
