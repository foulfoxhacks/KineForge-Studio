<#
.SYNOPSIS
  Builds KineForge.Vision.exe (PyInstaller, one folder) into out\vision\KineForge.Vision and
  runs its self-test (no camera is opened).
.PARAMETER Python
  Python with opencv-python, mediapipe, numpy and pyinstaller. Default: fbs-buildenv\camvenv.
#>
# SPDX-License-Identifier: Apache-2.0
param([string]$Python = '')
. (Join-Path $PSScriptRoot 'common.ps1')
if (-not $Python) { $Python = Join-Path $Root 'fbs-buildenv\camvenv\Scripts\python.exe' }
if (-not (Test-Path $Python)) { throw "Python environment not found: $Python. Run scripts\prerequisites.ps1." }
$work = Join-Path $Out 'vision-build'
Invoke-Native $Python @('-m', 'PyInstaller', '--noconfirm', '--clean', '--onedir', '--console', '--name', 'KineForge.Vision',
    '--icon', (Join-Path $Root 'assets\kineforge.ico'),
    '--distpath', (Join-Path $Out 'vision'), '--workpath', $work, '--specpath', $work,
    '--add-data', "$(Join-Path $Root 'assets\models\pose_landmarker_full.task');assets/models",
    '--collect-data', 'mediapipe', '--collect-binaries', 'mediapipe',
    # Not used by KineForge.Vision (MediaPipe's audio tasks and Tk backends). matplotlib stays: mediapipe imports it.
    '--exclude-module', 'tkinter', '--exclude-module', 'sounddevice',
    '--log-level', 'WARN', (Join-Path $Root 'apps\vision-host\kineforge_vision.py'))
$exe = Join-Path $Out 'vision\KineForge.Vision\KineForge.Vision.exe'
$r = & $exe --self-test | Select-Object -Last 1 | ConvertFrom-Json
if (-not $r.ok) { throw "Vision self-test failed: $r" }
Write-Host "Vision: $exe (self-test ok, inference $($r.inferenceMs) ms, mediapipe $($r.mediapipe))"
