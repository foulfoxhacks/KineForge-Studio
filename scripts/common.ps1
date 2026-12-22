# KineForge - helpers shared by the build scripts. SPDX-License-Identifier: Apache-2.0
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Out = Join-Path $Root 'out'
$Dist = Join-Path $Root 'dist'

function Get-KfVersion {
    $m = Select-String -Path (Join-Path $Root 'CMakeLists.txt') -Pattern 'project\(KineForge VERSION ([0-9.]+)'
    $v = $m.Matches[0].Groups[1].Value
    [xml]$p = Get-Content (Join-Path $Root 'Directory.Build.props')
    $n = ($p.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
    if ("$n" -ne $v) { throw "Version mismatch: CMakeLists.txt has $v, Directory.Build.props has $n" }
    $v
}

# Runs a native program and stops the script when it fails.
function Invoke-Native([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($File)) failed with exit code $LASTEXITCODE" }
}

function Find-VsDevCmd {
    $where = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path $where)) { return $null }
    $vs = & $where -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { return $null }
    $bat = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
    if (Test-Path $bat) { $bat } else { $null }
}

# Imports the MSVC x64 environment (cl, cmake, ninja) into this process once.
function Enter-VsEnvironment {
    if ($env:KF_VS_READY) { return }
    $bat = Find-VsDevCmd
    if (-not $bat) { throw 'Visual Studio with the "Desktop development with C++" workload was not found. Run scripts\prerequisites.ps1.' }
    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    $env:PATH = "$installer;$env:PATH"
    cmd /c "`"$bat`" >nul && set" | ForEach-Object {
        if ($_ -match '^([^=]+)=(.*)$') { Set-Item -Path "Env:$($Matches[1])" -Value $Matches[2] }
    }
    $env:KF_VS_READY = '1'
}

function Find-Iscc {
    foreach ($p in @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe")) {
        if (Test-Path $p) { return $p }
    }
    $null
}
