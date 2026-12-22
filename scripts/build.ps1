<#
.SYNOPSIS
  Builds KineForge from source: native engine and SteamVR driver (out\native) and the
  .NET applications (out\dotnet).
.EXAMPLE
  .\scripts\build.ps1            # build everything
  .\scripts\build.ps1 -Test      # build, then run native, .NET and engine integration tests
  .\scripts\build.ps1 -NativeOnly
#>
# SPDX-License-Identifier: Apache-2.0
param([ValidateSet('Release', 'Debug')][string]$Configuration = 'Release', [switch]$Test, [switch]$NativeOnly, [switch]$DotnetOnly)
. (Join-Path $PSScriptRoot 'common.ps1')
Write-Host "KineForge $(Get-KfVersion) ($Configuration)"
$native = Join-Path $Out 'native'

if (-not $DotnetOnly) {
    Enter-VsEnvironment
    Invoke-Native cmake @('-S', $Root, '-B', $native, '-G', 'Ninja', "-DCMAKE_BUILD_TYPE=$Configuration", '--log-level=WARNING')
    Invoke-Native cmake @('--build', $native)
}
if (-not $NativeOnly) {
    Invoke-Native dotnet @('build', (Join-Path $Root 'KineForge.sln'), '-c', $Configuration, '-v', 'q', '-nologo')
}
if ($Test) {
    # The engine test uses the engine's fixed pipe and shared-memory names; with KineForge running
    # it would talk to the user's own engine and change its settings. Refuse instead.
    $running = @(Get-Process -Name 'KineForge.Engine', 'KineForge.Spatial' -ErrorAction SilentlyContinue)
    if ($running) {
        $list = ($running | ForEach-Object { "$($_.Name) (process $($_.Id))" }) -join ', '
        throw "KineForge is running ($list). Close KineForge before running the tests: they use the same pipe names and would reach your running copy."
    }
    # The three suites are independent processes; run them side by side and report each result.
    $jobs = @()
    if (-not $DotnetOnly) {
        $jobs += Start-Job -Name 'native' -ArgumentList $native, $env:PATH { param($d, $p) $env:PATH = $p; ctest --test-dir $d --output-on-failure -j 8; if ($LASTEXITCODE) { throw 'native tests failed' } }
        $python = @('python', 'py') | Where-Object { Get-Command $_ -ErrorAction SilentlyContinue } | Select-Object -First 1
        if ($python) { $jobs += Start-Job -Name 'integration' -ArgumentList $python, $Root { param($py, $r) & $py "$r\tests\integration\test_engine_integration.py" "$r\out\native\KineForge.Engine.exe"; if ($LASTEXITCODE) { throw 'integration test failed' } } }
        else { Write-Warning 'Python not found: engine integration test SKIPPED' }
    }
    if (-not $NativeOnly) {
        $jobs += Start-Job -Name 'dotnet' -ArgumentList $Root, $Configuration { param($r, $c) dotnet test "$r\KineForge.sln" -c $c --no-build -nologo -v q; if ($LASTEXITCODE) { throw '.NET tests failed' } }
    }
    $failed = @()
    foreach ($j in $jobs) {
        Wait-Job $j | Out-Null
        $log = Join-Path $Out "test-$($j.Name).log"
        Receive-Job $j -ErrorAction SilentlyContinue 2>&1 | Out-File $log -Encoding utf8
        if ($j.State -eq 'Completed') { Write-Host "PASS  $($j.Name)  ($log)" }
        else { Write-Host "FAIL  $($j.Name)"; Get-Content $log -Tail 40; $failed += $j.Name }
        Remove-Job $j
    }
    if ($failed) { throw "Tests failed: $($failed -join ', ')" }
}
Write-Host 'Build finished.'
