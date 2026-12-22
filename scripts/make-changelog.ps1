<#
.SYNOPSIS
  Writes a broken-down changelog of this release from git history: dist\CHANGELOG-<version>.md.
.DESCRIPTION
  Compares HEAD with the previous release and lists:
    - a summary (commit, dates, counts of commits, files and lines),
    - the highlights, "not in this release" and known limitations from RELEASE_NOTES.md,
    - a table of changes per area (Spatial, Studio, engine, installer, tests, docs, ...),
    - every commit with its description, grouped by the area it changed most,
    - every changed file per area with its status and line counts.
  The previous release is, in this order: -Since; the newest v* tag that is not this version;
  the commit that set the previous version in Directory.Build.props.
.EXAMPLE
  .\scripts\make-changelog.ps1
  .\scripts\make-changelog.ps1 -Since v0.2.0 -OutFile notes.md
#>
# SPDX-License-Identifier: Apache-2.0
param([string]$Since = '', [string]$OutFile = '')
. (Join-Path $PSScriptRoot 'common.ps1')
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$version = Get-KfVersion

function Invoke-Git([string[]]$GitArgs) {
    $r = & git.exe -C $Root -c core.quotepath=off -c i18n.logOutputEncoding=utf-8 @GitArgs
    if ($LASTEXITCODE -ne 0) { throw "git $($GitArgs -join ' ') failed with exit code $LASTEXITCODE" }
    $r
}

function Get-VersionAt([string]$Commit) {
    $props = (Invoke-Git @('show', "${Commit}:Directory.Build.props")) -join "`n"
    if ($props -match '<Version>([^<]+)</Version>') { $Matches[1] } else { '' }
}

# --- Find the previous release.
$baseLabel = ''
if ($Since) { $base = (Invoke-Git @('rev-parse', '--verify', "$Since^{commit}")); $baseLabel = $Since }
else {
    $tag = Invoke-Git @('tag', '--list', 'v*', '--merged', 'HEAD', '--sort=-version:refname') | Where-Object { $_ -ne "v$version" } | Select-Object -First 1
    if ($tag) { $base = Invoke-Git @('rev-parse', "$tag^{commit}"); $baseLabel = $tag }
    else {
        $base = $null
        foreach ($c in Invoke-Git @('log', '--format=%H', 'HEAD', '--', 'Directory.Build.props')) {
            $v = Get-VersionAt $c
            if ($v -and $v -ne $version) { $base = $c; $baseLabel = "KineForge $v"; break }
        }
        if (-not $base) { $base = (Invoke-Git @('rev-list', '--max-parents=0', 'HEAD') | Select-Object -Last 1); $baseLabel = 'first commit' }
    }
}
$base = "$base".Trim()
$head = (Invoke-Git @('rev-parse', 'HEAD')).Trim()
$branch = (Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD')).Trim()
$short = { param($h) $h.Substring(0, 7) }

# --- Areas: first matching path prefix wins.
$areas = [ordered]@{
    'Spatial overlay'                    = @('apps/overlay-host/', 'apps/shared/KineForge.Spatial.Contracts/', 'third_party/openvr/openvr_api.cs')
    'KineForge Browser'                  = @('apps/browser/')
    'Speech and dictation'               = @('apps/speech-host/')
    'OBS control'                        = @('integrations/obs/')
    'Media and audio'                    = @('integrations/media/')
    'VRChat'                             = @('integrations/vrchat/')
    'Notifications and local API'        = @('apps/shared/KineForge.Notifications/')
    'System telemetry'                   = @('apps/shared/KineForge.Telemetry/')
    'Studio (desktop app)'               = @('apps/desktop/')
    'Presence'                           = @('apps/presence-host/', 'integrations/discord/')
    'Shared libraries'                   = @('apps/shared/')
    'Tracking engine and SteamVR driver' = @('engine/', 'drivers/', 'third_party/')
    'Camera tracking (Vision)'           = @('vision/', 'apps/vision/', 'python/')
    'Creator Suite (Unity)'              = @('unity/')
    'Profiles and schemas'               = @('profiles/', 'schemas/')
    'Installer, build and packaging'     = @('installer/', 'scripts/', 'CMakeLists.txt', 'Directory.Build.props', 'KineForge.sln', '.gitignore', 'assets/')
    'Tests'                              = @('tests/')
    'Documentation'                      = @('docs/', 'README.md', 'RELEASE_NOTES.md', 'THIRD_PARTY_NOTICES.md', 'LICENSE')
}
$minor = @('Tests', 'Documentation')
function Get-Area([string]$Path) {
    foreach ($k in $areas.Keys) { foreach ($p in $areas[$k]) { if ($Path.StartsWith($p, [StringComparison]::OrdinalIgnoreCase)) { return $k } } }
    'Other'
}
function Get-NewPath([string]$Path) {
    # numstat shows renames as "dir/{old => new}/file" or "old => new".
    if ($Path -match '^(.*)\{(.*) => (.*)\}(.*)$') { return ($Matches[1] + $Matches[3] + $Matches[4]) -replace '//', '/' }
    if ($Path -match '^(.*) => (.*)$') { return $Matches[2] }
    $Path
}

# --- Files changed between the releases.
$files = [ordered]@{}
foreach ($l in Invoke-Git @('diff', '--name-status', '-M', $base, $head)) {
    $p = $l -split "`t"
    $st = $p[0].Substring(0, 1); $path = $p[-1]
    $files[$path] = [pscustomobject]@{ Path = $path; Status = $st; From = $(if ($p.Count -gt 2) { $p[1] } else { '' }); Added = 0; Removed = 0; Binary = $false; Area = (Get-Area $path) }
}
foreach ($l in Invoke-Git @('diff', '--numstat', '-M', $base, $head)) {
    $p = $l -split "`t", 3
    $f = $files[(Get-NewPath $p[2])]
    if (-not $f) { continue }
    if ($p[0] -eq '-') { $f.Binary = $true } else { $f.Added = [int]$p[0]; $f.Removed = [int]$p[1] }
}
$statusName = @{ A = 'added'; M = 'modified'; D = 'removed'; R = 'renamed'; C = 'copied'; T = 'type changed' }

# --- Commits (merges left out: their work is in the merged commits).
$sep = [char]0x1e; $end = [char]0x1f
$raw = (Invoke-Git @('log', '--no-merges', '--reverse', "--format=%H$sep%ad$sep%an$sep%s$sep%b$end", '--date=short', '--numstat', "$base..$head")) -join "`n"
$commits = @()
foreach ($chunk in ($raw -split [regex]::Escape([string]$end))) {
    $chunk = $chunk.Trim("`n", "`r")
    if (-not $chunk) { continue }
    # The numstat lines of a commit follow its record, so they land at the start of the next chunk.
    $lines = $chunk -split "`n"
    $stat = @(); $i = 0
    while ($i -lt $lines.Count -and $lines[$i] -match '^(\d+|-)\t(\d+|-)\t') { $stat += $lines[$i]; $i++ }
    if ($commits.Count -gt 0) { $commits[-1].Stat += $stat }
    if ($i -ge $lines.Count) { continue }
    $rest = ($lines[$i..($lines.Count - 1)] -join "`n").Trim("`n")
    if (-not $rest) { continue }
    $f = $rest -split [regex]::Escape([string]$sep), 5
    $commits += [pscustomobject]@{ Hash = $f[0].Trim(); Date = $f[1]; Author = $f[2]; Subject = $f[3]; Body = $(if ($f.Count -gt 4) { $f[4] } else { '' }); Stat = @() }
}
foreach ($c in $commits) {
    $weights = @{}
    foreach ($s in $c.Stat) {
        $p = $s -split "`t", 3
        $n = $(if ($p[0] -eq '-') { 1 } else { [int]$p[0] + [int]$p[1] })
        $a = Get-Area (Get-NewPath $p[2])
        $weights[$a] = $weights[$a] + $n
    }
    $main = $weights.GetEnumerator() | Where-Object { $minor -notcontains $_.Key } | Sort-Object Value -Descending | Select-Object -First 1
    if (-not $main) { $main = $weights.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 1 }
    $c | Add-Member Area $(if ($main) { $main.Key } else { 'Other' })
    $c | Add-Member Touches (@($weights.Keys | Where-Object { $_ -ne $c.Area } | Sort-Object { [array]::IndexOf(@($areas.Keys), $_) }))
}

# Commit description as markdown: keeps "- " bullets (joining wrapped lines), joins paragraphs,
# drops trailers such as Co-Authored-By.
function Format-Body([string]$Body) {
    $out = @(); $cur = ''
    foreach ($l in ($Body -split "`r?`n")) {
        if ($l -match '^[A-Za-z-]+-by: ' -or $l -match '^#') { continue }
        if ($l -match '^\s*$') { if ($cur) { $out += $cur; $cur = '' }; continue }
        if ($l -match '^\s*[-*] (.*)$') { if ($cur) { $out += $cur }; $cur = "- $($Matches[1].Trim())"; continue }
        if ($cur) { $cur += ' ' + $l.Trim() } else { $cur = $l.Trim() }
    }
    if ($cur) { $out += $cur }
    $out | ForEach-Object { if ($_.StartsWith('- ')) { "  $_" } else { "  - $_" } }
}

# --- Sections of RELEASE_NOTES.md for this version.
function Get-NotesSection([string]$Heading) {
    $notes = Get-Content (Join-Path $Root 'RELEASE_NOTES.md') -Encoding UTF8
    $inVersion = $false; $inSection = $false; $buf = @()
    foreach ($l in $notes) {
        if ($l -match '^# ') { if ($inVersion) { break }; $inVersion = ($l -match "^# KineForge $([regex]::Escape($version))\b"); continue }
        if (-not $inVersion) { continue }
        if ($l -match '^## ') { if ($inSection) { break }; $inSection = ($l -eq "## $Heading"); continue }
        if ($inSection) { $buf += $l }
    }
    ($buf -join "`n").Trim()
}

# --- Write it.
$dirty = @(Invoke-Git @('status', '--porcelain', '--untracked-files=no'))
$filesAll = @($files.Values)
$count = { param($s) @($filesAll | Where-Object Status -eq $s).Count }
$plus = ($filesAll | Measure-Object Added -Sum).Sum; $minus = ($filesAll | Measure-Object Removed -Sum).Sum
$md = [Collections.Generic.List[string]]::new()
$md.Add("# KineForge $version changelog"); $md.Add('')
$md.Add('| | |'); $md.Add('|---|---|')
$md.Add("| Version | $version |")
$md.Add("| Built from | ``$(& $short $head)`` on ``$branch``, $(Get-Date -Format 'yyyy-MM-dd HH:mm') |")
$md.Add("| Compared with | ``$(& $short $base)`` ($baseLabel) |")
$md.Add("| Commits | $($commits.Count) |")
$md.Add("| Files | $($filesAll.Count) changed: $(& $count 'A') added, $(& $count 'M') modified, $(& $count 'D') removed, $(& $count 'R') renamed |")
$md.Add("| Lines | +$plus / -$minus |")
if ($dirty.Count) { $md.Add("| Uncommitted changes | **$($dirty.Count) files** - this build includes changes that are in no commit and not listed below |") }
$md.Add('')

foreach ($h in @('Highlights', 'Not in this release', 'Known limitations')) {
    $s = Get-NotesSection $h
    if ($s) { $md.Add("## $h"); $md.Add(''); $md.Add($s); $md.Add('') }
}

$order = @($areas.Keys) + 'Other'
$md.Add('## Changes by area'); $md.Add('')
$md.Add('| Area | Commits | Files added | Files modified | Files removed | Lines + | Lines - |'); $md.Add('|---|---:|---:|---:|---:|---:|---:|')
foreach ($a in $order) {
    $fa = @($filesAll | Where-Object Area -eq $a)
    $ca = @($commits | Where-Object Area -eq $a)
    if (-not $fa.Count -and -not $ca.Count) { continue }
    $md.Add("| $a | $($ca.Count) | $(@($fa | Where-Object Status -eq 'A').Count) | $(@($fa | Where-Object { 'M','T' -contains $_.Status }).Count) | $(@($fa | Where-Object Status -eq 'D').Count) | $(($fa | Measure-Object Added -Sum).Sum + 0) | $(($fa | Measure-Object Removed -Sum).Sum + 0) |")
}
$md.Add('')

$md.Add('## What changed'); $md.Add('')
$md.Add('Each commit is listed once, under the area it changed most.'); $md.Add('')
foreach ($a in $order) {
    $ca = @($commits | Where-Object Area -eq $a)
    if (-not $ca.Count) { continue }
    $md.Add("### $a"); $md.Add('')
    foreach ($c in $ca) {
        $also = $(if ($c.Touches.Count) { " - also: $($c.Touches -join ', ')" } else { '' })
        $md.Add("- **$($c.Subject)** (``$(& $short $c.Hash)``, $($c.Date))$also")
        foreach ($b in (Format-Body $c.Body)) { $md.Add($b) }
    }
    $md.Add('')
}

$md.Add('## Files changed'); $md.Add('')
foreach ($a in $order) {
    $fa = @($filesAll | Where-Object Area -eq $a | Sort-Object Path)
    if (-not $fa.Count) { continue }
    $md.Add("<details><summary><b>$a</b> - $($fa.Count) files</summary>"); $md.Add('')
    $md.Add('| Change | File | + | - |'); $md.Add('|---|---|---:|---:|')
    foreach ($f in $fa) {
        $name = $(if ($f.From) { "``$($f.From)`` -> ``$($f.Path)``" } else { "``$($f.Path)``" })
        $n = $(if ($f.Binary) { 'binary', '' } else { $f.Added, $f.Removed })
        $md.Add("| $($statusName[$f.Status]) | $name | $($n[0]) | $($n[1]) |")
    }
    $md.Add(''); $md.Add('</details>'); $md.Add('')
}
if ($dirty.Count) {
    $md.Add('## Uncommitted changes in this build'); $md.Add('')
    foreach ($d in $dirty) { $md.Add("- ``$($d.Trim())``") }
    $md.Add('')
}

if (-not $OutFile) { New-Item -ItemType Directory $Dist -Force | Out-Null; $OutFile = Join-Path $Dist "CHANGELOG-$version.md" }
[IO.File]::WriteAllText($OutFile, ($md -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
"Changelog: $OutFile ($($commits.Count) commits, $($filesAll.Count) files, since $baseLabel)"
