<#
.SYNOPSIS
  Builds a KineForge release: dist\KineForge-Setup-x64.exe, dist\KineForge-Portable-x64.zip,
  the Creator Suite VPM package + listing and .unitypackage, and dist\checksums.txt.
.EXAMPLE
  .\scripts\build-installer.ps1              # build everything, test, package
  .\scripts\build-installer.ps1 -SkipBuild   # package what out\ already contains
#>
# SPDX-License-Identifier: Apache-2.0
param([switch]$SkipBuild, [switch]$SkipTests, [switch]$SkipVision, [string]$VpmBaseUrl = '',
      # Also build out\KineForge-Setup-x64-test.exe: same files, own AppId/shortcuts, for install tests next to a real KineForge.
      [switch]$TestInstaller)
. (Join-Path $PSScriptRoot 'common.ps1')
$version = Get-KfVersion
Write-Host "Packaging KineForge $version"
if (-not $SkipBuild) {
    if ($SkipTests) { & (Join-Path $PSScriptRoot 'build.ps1') } else { & (Join-Path $PSScriptRoot 'build.ps1') -Test }
    if (-not $SkipVision) { & (Join-Path $PSScriptRoot 'build-vision.ps1') }
}
$iscc = Find-Iscc
if (-not $iscc) { throw 'Inno Setup 6 not found. Run scripts\prerequisites.ps1.' }

# --- Stage the installed layout.
$stage = Join-Path $Out 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
foreach ($proj in @('apps\desktop\KineForge.Studio\KineForge.Studio.csproj', 'apps\presence-host\KineForge.Presence\KineForge.Presence.csproj', 'apps\overlay-host\KineForge.Spatial\KineForge.Spatial.csproj', 'apps\browser\KineForge.Browser\KineForge.Browser.csproj', 'apps\speech-host\KineForge.Speech\KineForge.Speech.csproj')) {
    Invoke-Native dotnet @('publish', (Join-Path $Root $proj), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishReadyToRun=false', '-p:DebugType=none', '-o', $stage, '-v', 'q', '-nologo')
}
$native = Join-Path $Out 'native'
foreach ($f in @('KineForge.Engine.exe', 'openvr_api.dll')) { Copy-Item (Join-Path $native $f) $stage }
$drv = Join-Path $stage 'drivers\kineforge'
Copy-Item (Join-Path $Root 'drivers\steamvr\kineforge') $drv -Recurse
New-Item -ItemType Directory (Join-Path $drv 'bin\win64') -Force | Out-Null
Copy-Item (Join-Path $native 'driver_kineforge.dll') (Join-Path $drv 'bin\win64')
$vision = Join-Path $Out 'vision\KineForge.Vision'
if (Test-Path (Join-Path $vision 'KineForge.Vision.exe')) { Copy-Item $vision (Join-Path $stage 'vision') -Recurse }
else { Write-Warning 'KineForge.Vision.exe not built: camera tracking is NOT included in this package' }
foreach ($d in @('profiles', 'schemas', 'docs')) { Copy-Item (Join-Path $Root $d) (Join-Path $stage $d) -Recurse }
foreach ($f in @('LICENSE', 'THIRD_PARTY_NOTICES.md', 'RELEASE_NOTES.md')) { Copy-Item (Join-Path $Root $f) $stage }
Copy-Item (Join-Path $Root 'README.md') $stage
Get-ChildItem $stage -Recurse -Include '*.pdb' | Remove-Item

# License texts of bundled native and Python components (see THIRD_PARTY_NOTICES.md).
$lic = Join-Path $stage 'licenses'
New-Item -ItemType Directory $lic | Out-Null
$deps = Join-Path $native '_deps'
New-Item -ItemType Directory "$lic\openvr", "$lic\nlohmann-json" | Out-Null
Copy-Item (Get-ChildItem $deps -Recurse -Filter LICENSE | Where-Object { $_.DirectoryName -like '*openvr*' } | Select-Object -First 1).FullName "$lic\openvr\LICENSE"
Copy-Item (Get-ChildItem $deps -Recurse -Filter 'LICENSE.MIT' | Select-Object -First 1).FullName "$lic\nlohmann-json\LICENSE.MIT"
$site = Join-Path $Root 'fbs-buildenv\camvenv\Lib\site-packages'
if (Test-Path (Join-Path $stage 'vision')) {
    $buildOnly = 'pip', 'setuptools', 'pefile', 'altgraph', 'pywin32_ctypes', 'pyinstaller_hooks_contrib', 'sounddevice'
    foreach ($d in Get-ChildItem $site -Directory -Filter '*.dist-info') {
        $name = ($d.Name -replace '-[0-9].*$', '')
        if ($buildOnly -contains $name) { continue }
        $files = Get-ChildItem $d.FullName -Recurse -File | Where-Object { $_.Name -match '^(LICEN[CS]E|COPYING|NOTICE|AUTHORS)' }
        if ($files) { $t = New-Item -ItemType Directory (Join-Path $lic $name) -Force; $files | Copy-Item -Destination $t }
    }
    New-Item -ItemType Directory "$lic\opencv" -Force | Out-Null
    Copy-Item "$site\cv2\LICENSE*.txt" "$lic\opencv"
    $pyHome = (Get-Content (Join-Path $Root 'fbs-buildenv\camvenv\pyvenv.cfg') | Where-Object { $_ -match '^home\s*=' } | ForEach-Object { ($_ -split '=', 2)[1].Trim() } | Select-Object -First 1)
    $pylic = Get-Item (Join-Path $pyHome 'LICENSE.txt') -ErrorAction SilentlyContinue
    if ($pylic) { New-Item -ItemType Directory "$lic\python" -Force | Out-Null; Copy-Item $pylic.FullName "$lic\python\LICENSE.txt" }
}

# Smoke test of the staged engine and its offline tools.
$v = & (Join-Path $stage 'KineForge.Engine.exe') --version
if ($v -notmatch [regex]::Escape($version)) { throw "Staged engine reports '$v', expected $version" }

New-Item -ItemType Directory $Dist -Force | Out-Null
foreach ($old in @('KineForge-Setup-x64.exe', 'KineForge-Portable-x64.zip', 'checksums.txt')) { $p = Join-Path $Dist $old; if (Test-Path $p) { Remove-Item $p } }

# --- Installer.
Invoke-Native $iscc @('/Q', "/DAppVersion=$version", "/DStageDir=$stage", "/DOutDir=$Dist", (Join-Path $Root 'installer\kineforge.iss'))
if ($TestInstaller) { Invoke-Native $iscc @('/Q', '/DTestBuild', "/DAppVersion=$version", "/DStageDir=$stage", "/DOutDir=$Out", (Join-Path $Root 'installer\kineforge.iss')) }

# --- Portable zip: same files plus portable.flag (data then lives in .\data next to the program).
$portable = Join-Path $Out 'portable\KineForge'
if (Test-Path (Split-Path $portable)) { Remove-Item (Split-Path $portable) -Recurse -Force }
New-Item -ItemType Directory $portable -Force | Out-Null
Copy-Item "$stage\*" $portable -Recurse
Set-Content (Join-Path $portable 'portable.flag') 'KineForge keeps its data in the data folder next to this file.' -Encoding ascii
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory((Split-Path $portable), (Join-Path $Dist 'KineForge-Portable-x64.zip'), 'Optimal', $false)

# --- Creator Suite packages.
$pkgArgs = @{}; if ($VpmBaseUrl) { $pkgArgs.BaseUrl = $VpmBaseUrl }
& (Join-Path $PSScriptRoot 'build-unity-packages.ps1') @pkgArgs

# --- Checksums of everything a user downloads.
$files = @('KineForge-Setup-x64.exe', 'KineForge-Portable-x64.zip', "KineForge-CreatorSuite-$version.unitypackage", "vpm\dev.kineforge.creator-suite-$version.zip", 'vpm\index.json')
$lines = foreach ($f in $files) { "$((Get-FileHash (Join-Path $Dist $f) -Algorithm SHA256).Hash.ToLowerInvariant())  $($f.Replace('\', '/'))" }
[IO.File]::WriteAllLines((Join-Path $Dist 'checksums.txt'), $lines)
Copy-Item (Join-Path $Root 'RELEASE_NOTES.md') $Dist
Get-ChildItem $Dist -Recurse -File | ForEach-Object { '{0,10:N1} MB  {1}' -f ($_.Length / 1MB), $_.FullName.Substring($Dist.Length + 1) }
