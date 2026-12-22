<#
.SYNOPSIS
  Checks the tools needed to build KineForge and creates the Python environment used to build
  KineForge.Vision. Installs nothing system-wide: it prints the command for anything missing.
.EXAMPLE
  .\scripts\prerequisites.ps1                 # check, and create the Python build environment if needed
  .\scripts\prerequisites.ps1 -CheckOnly      # check only
  .\scripts\prerequisites.ps1 -Python 'C:\Python312\python.exe'
#>
# SPDX-License-Identifier: Apache-2.0
param([switch]$CheckOnly, [string]$Python = '')
. (Join-Path $PSScriptRoot 'common.ps1')
$missing = 0
function Report([string]$Name, [bool]$Ok, [string]$Detail, [string]$Fix) {
    if ($Ok) { Write-Host ("  OK       {0,-28} {1}" -f $Name, $Detail) }
    else { Write-Host ("  MISSING  {0,-28} {1}" -f $Name, $Fix) -ForegroundColor Yellow; $script:missing++ }
}

Write-Host "KineForge build prerequisites"

# Visual Studio C++ (also provides cmake and ninja).
$vs = Find-VsDevCmd
Report 'Visual Studio C++ tools' ([bool]$vs) $vs `
    'Install Visual Studio 2022 or newer (Community is fine) with "Desktop development with C++": winget install Microsoft.VisualStudio.2022.Community --override "--add Microsoft.VisualStudio.Workload.NativeDesktop --includeRecommended"'
if ($vs) {
    Enter-VsEnvironment
    foreach ($t in 'cmake', 'ninja') {
        $c = Get-Command $t -ErrorAction SilentlyContinue
        Report $t ([bool]$c) ($(if ($c) { & $t --version | Select-Object -First 1 })) "Add the 'C++ CMake tools for Windows' component in the Visual Studio Installer"
    }
}

# .NET SDK 10.
$sdk = (Get-Command dotnet -ErrorAction SilentlyContinue) -and ((& dotnet --list-sdks) -match '^10\.')
Report '.NET SDK 10' ([bool]$sdk) ($(if ($sdk) { (& dotnet --list-sdks | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1) })) 'winget install Microsoft.DotNet.SDK.10'

# Inno Setup 6 (installer only).
$iscc = Find-Iscc
Report 'Inno Setup 6 (installer)' ([bool]$iscc) $iscc 'winget install JRSoftware.InnoSetup'

# Python 3.12 for KineForge.Vision and the Python tests.
$venv = Join-Path $Root 'fbs-buildenv\camvenv'
$venvPy = Join-Path $venv 'Scripts\python.exe'
if (-not $Python) {
    $launcher = Get-Command py -ErrorAction SilentlyContinue
    if ($launcher) { $Python = (& py -3.12 -c 'import sys; print(sys.executable)' 2>$null) }
}
$pyOk = $Python -and (Test-Path $Python)
Report 'Python 3.12 (64-bit)' ([bool]($pyOk -or (Test-Path $venvPy))) $(if ($pyOk) { $Python } else { $venvPy }) 'winget install Python.Python.3.12'

if (Test-Path $venvPy) {
    Report 'Vision build environment' $true $venv ''
} elseif ($CheckOnly) {
    Report 'Vision build environment' $false '' 'Run this script without -CheckOnly to create it'
} elseif ($pyOk) {
    Write-Host "Creating the Vision build environment in $venv"
    Invoke-Native $Python @('-m', 'venv', $venv)
    Invoke-Native $venvPy @('-m', 'pip', 'install', '--disable-pip-version-check', '-q', '-r', (Join-Path $Root 'apps\vision-host\requirements-build.txt'))
    Report 'Vision build environment' $true $venv ''
}

if (-not (Test-Path (Join-Path $Root 'assets\models\pose_landmarker_full.task'))) {
    Report 'MediaPipe pose model' $false '' 'assets\models\pose_landmarker_full.task is missing; restore it from the repository'
}

if ($missing) { Write-Host "$missing item(s) missing." -ForegroundColor Yellow; exit 1 }
Write-Host 'Everything needed is installed.'
