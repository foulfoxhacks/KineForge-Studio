<#
.SYNOPSIS
  Builds a complete KineForge release from the current code in one step:
    dist\KineForge-Setup-x64.exe     per-user installer (no administrator rights)
    dist\KineForge-x64.msi           per-machine MSI (Program Files; for IT and managed installs)
    dist\KineForge-Portable-x64.zip  portable copy
    dist\KineForge-CreatorSuite-<v>.unitypackage, dist\vpm\...
    dist\CHANGELOG-<v>.md            broken-down changelog: areas, commits, every changed file
    dist\RELEASE_NOTES.md, dist\checksums.txt (SHA-256 of every download)
.DESCRIPTION
  Shows how the checkout compares with GitHub first (it never pulls or pushes), builds and tests
  everything with build-installer.ps1, builds the MSI, writes the changelog, and checks that
  every file in dist\ was made by this run.
.EXAMPLE
  .\scripts\release.ps1                  # full build with all tests
  .\scripts\release.ps1 -RequireClean    # refuse to build with uncommitted changes or behind GitHub
  .\scripts\release.ps1 -SkipBuild       # repackage what out\ already holds
  .\scripts\release.ps1 -Since v0.2.0    # changelog against a chosen tag or commit
#>
# SPDX-License-Identifier: Apache-2.0
param([switch]$SkipBuild, [switch]$SkipTests, [switch]$SkipVision, [switch]$RequireClean,
      [string]$Since = '', [string]$VpmBaseUrl = '')
. (Join-Path $PSScriptRoot 'common.ps1')
$started = Get-Date
$version = Get-KfVersion

function Step([string]$Text) { Write-Host ''; Write-Host "=== $Text" -ForegroundColor Cyan }

# --- 1. Where the code stands.
Step "KineForge $version release from $Root"
$head = (git -C $Root rev-parse --short HEAD).Trim()
$branch = (git -C $Root rev-parse --abbrev-ref HEAD).Trim()
$dirty = @(git -C $Root status --porcelain --untracked-files=no)
Write-Host "Commit $head on $branch"
git -C $Root fetch --quiet origin 2>$null
if ($LASTEXITCODE -eq 0) {
    $behind = [int](git -C $Root rev-list --count "HEAD..origin/main")
    $ahead = [int](git -C $Root rev-list --count "origin/main..HEAD")
    Write-Host "Compared with GitHub main: $ahead commit(s) ahead, $behind behind"
    if ($behind -gt 0) {
        $msg = "This checkout is $behind commit(s) behind GitHub main: the build would not be the newest code. Run 'git pull' first."
        if ($RequireClean) { throw $msg } else { Write-Warning $msg }
    }
} else { Write-Warning 'Could not reach GitHub to compare; building the local code as it is.' }
if ($dirty.Count) {
    $msg = "$($dirty.Count) uncommitted change(s) will be in this build (they are listed at the end of the changelog)."
    if ($RequireClean) { throw "$msg Commit or stash them first, or leave out -RequireClean." } else { Write-Warning $msg }
}

# Tests use the engine's fixed pipe names: with KineForge open they would reach the running copy.
if (-not $SkipBuild -and -not $SkipTests) {
    $running = @(Get-Process -Name 'KineForge.Engine', 'KineForge.Spatial' -ErrorAction SilentlyContinue)
    if ($running) { throw "KineForge is running ($(($running | ForEach-Object { $_.Name }) -join ', ')). Close KineForge first: the tests would reach your running copy." }
}

# Old outputs of this script, so nothing stale can be mistaken for this build.
foreach ($old in @('KineForge-x64.msi', "CHANGELOG-$version.md")) { $p = Join-Path $Dist $old; if (Test-Path $p) { Remove-Item $p } }

# --- 2. Build, test, stage; installer exe, portable zip, Creator Suite.
Step 'Build, test and package (installer, portable, Creator Suite)'
$ib = @{}
if ($SkipBuild) { $ib.SkipBuild = $true }
if ($SkipTests) { $ib.SkipTests = $true }
if ($SkipVision) { $ib.SkipVision = $true }
if ($VpmBaseUrl) { $ib.VpmBaseUrl = $VpmBaseUrl }
& (Join-Path $PSScriptRoot 'build-installer.ps1') @ib

# --- 3. MSI.
Step 'MSI'
& (Join-Path $PSScriptRoot 'build-msi.ps1')

# --- 4. Changelog.
Step 'Changelog'
$cl = @{}; if ($Since) { $cl.Since = $Since }
& (Join-Path $PSScriptRoot 'make-changelog.ps1') @cl

# --- 5. Checksums of every download, MSI included.
Step 'Checksums'
$downloads = @('KineForge-Setup-x64.exe', 'KineForge-x64.msi', 'KineForge-Portable-x64.zip', "KineForge-CreatorSuite-$version.unitypackage",
               "vpm\dev.kineforge.creator-suite-$version.zip", 'vpm\index.json')
$lines = foreach ($f in $downloads) { "$((Get-FileHash (Join-Path $Dist $f) -Algorithm SHA256).Hash.ToLowerInvariant())  $($f.Replace('\', '/'))" }
[IO.File]::WriteAllLines((Join-Path $Dist 'checksums.txt'), $lines)

# --- 6. Everything is from this run.
Step 'Check'
$expected = $downloads + @("CHANGELOG-$version.md", 'RELEASE_NOTES.md', 'checksums.txt')
$problems = @()
foreach ($f in $expected) {
    $p = Join-Path $Dist $f
    if (-not (Test-Path $p)) { $problems += "missing: $f" }
    elseif ($f -eq 'RELEASE_NOTES.md') {
        # A copy keeps the source's date, so compare the content instead.
        if ((Get-FileHash $p).Hash -ne (Get-FileHash (Join-Path $Root $f)).Hash) { $problems += "out of date: $f" }
    }
    elseif ((Get-Item $p).LastWriteTime -lt $started.AddSeconds(-2)) { $problems += "not rebuilt by this run: $f" }
}
foreach ($l in Get-Content (Join-Path $Dist 'checksums.txt')) {
    $hash, $name = $l -split '  ', 2
    if ((Get-FileHash (Join-Path $Dist $name) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $hash) { $problems += "checksum mismatch: $name" }
}
$exeVer = (Get-Item (Join-Path $Dist 'KineForge-Setup-x64.exe')).VersionInfo.ProductVersion
if ("$exeVer" -notlike "$version*") { $problems += "installer reports version '$exeVer', expected $version" }
if ($problems.Count) { $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }; throw "Release check failed ($($problems.Count) problem(s))." }

$elapsed = (Get-Date) - $started
Write-Host ''
Write-Host "KineForge $version built from $head$(if ($dirty.Count) { ' (with uncommitted changes)' }) in $([int]$elapsed.TotalMinutes) min $($elapsed.Seconds) s" -ForegroundColor Green
foreach ($f in $expected) {
    $len = (Get-Item (Join-Path $Dist $f)).Length
    $size = $(if ($len -ge 1MB) { '{0:N1} MB' -f ($len / 1MB) } else { '{0:N0} KB' -f [Math]::Ceiling($len / 1KB) })
    '{0,10}  dist\{1}' -f $size, $f
}
