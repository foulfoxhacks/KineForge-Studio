<#
.SYNOPSIS
  Packages the KineForge Creator Suite: VPM zip + repository listing (for VCC / vrc-get / ALCOM)
  and a standalone .unitypackage. Output goes to dist\.
.PARAMETER BaseUrl
  Where the VPM zip will be downloadable from. The listing points there. Default: the vpm folder
  of this project's GitHub Pages site (the gh-pages branch), next to index.json.
.PARAMETER ListingUrl
  Where index.json itself will be hosted (written into the listing's "url").
#>
# SPDX-License-Identifier: Apache-2.0
param([string]$BaseUrl = '', [string]$ListingUrl = 'https://foulfoxhacks.github.io/KineForge-Studio/vpm/index.json', [string]$OutDir = '')
. (Join-Path $PSScriptRoot 'common.ps1')
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$pkgDir = Join-Path $Root 'unity\dev.kineforge.creator-suite'
$manifest = Get-Content (Join-Path $pkgDir 'package.json') -Raw | ConvertFrom-Json
$version = Get-KfVersion
if ($manifest.version -ne $version) { throw "package.json has version $($manifest.version), KineForge is $version" }
if (-not $BaseUrl) { $BaseUrl = 'https://foulfoxhacks.github.io/KineForge-Studio/vpm' }
if (-not $OutDir) { $OutDir = $Dist }
$vpmDir = Join-Path $OutDir 'vpm'
New-Item -ItemType Directory -Force $vpmDir | Out-Null

# Every file must have a .meta, otherwise Unity would invent new GUIDs on each install.
$files = Get-ChildItem $pkgDir -Recurse -File | Where-Object { $_.Extension -ne '.meta' -and $_.FullName -notmatch '\\[^\\]+~\\' }
foreach ($f in $files) { if (-not (Test-Path "$($f.FullName).meta")) { throw "Missing .meta for $($f.FullName)" } }

# --- VPM zip: package.json at the root, forward slashes, fixed timestamps (reproducible hash).
$zipName = "$($manifest.name)-$version.zip"
$zipPath = Join-Path $vpmDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath }
$stamp = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$zip = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    Get-ChildItem $pkgDir -Recurse -File | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($pkgDir.Length + 1).Replace('\', '/')
        $e = $zip.CreateEntry($rel, 'Optimal')
        $e.LastWriteTime = $stamp
        $s = $e.Open(); $b = [IO.File]::ReadAllBytes($_.FullName); $s.Write($b, 0, $b.Length); $s.Close()
    }
} finally { $zip.Dispose() }
$sha = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()

# --- Listing (VPM repository format).
$entry = [ordered]@{}
foreach ($p in $manifest.PSObject.Properties) { $entry[$p.Name] = $p.Value }
$entry['url'] = "$($BaseUrl.TrimEnd('/'))/$zipName"
$entry['zipSHA256'] = $sha
$listing = [ordered]@{
    name = 'KineForge'; id = 'dev.kineforge.vpm'; author = 'KineForge contributors'; url = $ListingUrl
    packages = [ordered]@{ $manifest.name = [ordered]@{ versions = [ordered]@{ $version = $entry } } }
}
[IO.File]::WriteAllText((Join-Path $vpmDir 'index.json'), ($listing | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))

# --- .unitypackage: gzip tar of <guid>/{asset,asset.meta,pathname}, installed under Assets/KineForge/CreatorSuite.
$stage = Join-Path $Out 'unitypackage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
$items = @(Get-ChildItem $pkgDir -Recurse -Directory | Where-Object { $_.FullName -notmatch '~' }) + @($files)
foreach ($it in $items) {
    $meta = "$($it.FullName).meta"
    $guid = (Select-String -Path $meta -Pattern '^guid: ([0-9a-f]{32})').Matches[0].Groups[1].Value
    $rel = $it.FullName.Substring($pkgDir.Length + 1).Replace('\', '/')
    $d = New-Item -ItemType Directory (Join-Path $stage $guid)
    [IO.File]::WriteAllText((Join-Path $d 'pathname'), "Assets/KineForge/CreatorSuite/$rel")
    Copy-Item $meta (Join-Path $d 'asset.meta')
    if (-not $it.PSIsContainer) { Copy-Item $it.FullName (Join-Path $d 'asset') }
}
$unitypackage = Join-Path $OutDir "KineForge-CreatorSuite-$version.unitypackage"
Push-Location $stage
try { & "$env:SystemRoot\System32\tar.exe" -czf $unitypackage *; if ($LASTEXITCODE) { throw 'tar failed' } } finally { Pop-Location }
Remove-Item $stage -Recurse -Force
Write-Host "VPM zip:      $zipPath ($sha)"
Write-Host "VPM listing:  $(Join-Path $vpmDir 'index.json')"
Write-Host "unitypackage: $unitypackage"
