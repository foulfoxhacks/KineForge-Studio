<#
.SYNOPSIS
  Builds dist\KineForge-x64.msi (per-machine, WiX Toolset 5) from out\stage.
  Run scripts\build-installer.ps1 first: it builds and stages the program files.
.EXAMPLE
  .\scripts\build-msi.ps1
#>
# SPDX-License-Identifier: Apache-2.0
param()
. (Join-Path $PSScriptRoot 'common.ps1')
$version = Get-KfVersion
$stage = Join-Path $Out 'stage'
if (-not (Test-Path (Join-Path $stage 'KineForge.exe'))) { throw "No staged build in $stage. Run scripts\build-installer.ps1 first." }
$staged = & (Join-Path $stage 'KineForge.Engine.exe') --version
if ($staged -notmatch [regex]::Escape($version)) { throw "out\stage holds '$staged', expected $version. Run scripts\build-installer.ps1 again." }

# The MSI license page needs RTF: convert LICENSE (plain text) with escaping.
$msiOut = Join-Path $Out 'msi'
New-Item -ItemType Directory $msiOut -Force | Out-Null
$text = Get-Content (Join-Path $Root 'LICENSE') -Raw
$sb = [Text.StringBuilder]::new('{\rtf1\ansi\deff0{\fonttbl{\f0 Consolas;}}\fs16 ')
foreach ($ch in $text.ToCharArray()) {
    switch ($ch) {
        '\' { [void]$sb.Append('\\') } '{' { [void]$sb.Append('\{') } '}' { [void]$sb.Append('\}') }
        "`r" { } "`n" { [void]$sb.Append("\par`n") }
        default { if ([int]$ch -gt 127) { [void]$sb.Append("\u$([int]$ch)?") } else { [void]$sb.Append($ch) } }
    }
}
[void]$sb.Append('}')
$rtf = Join-Path $msiOut 'License.rtf'
[IO.File]::WriteAllText($rtf, $sb.ToString(), [Text.Encoding]::ASCII)

$bin = Join-Path $msiOut 'bin'
if (Test-Path $bin) { Remove-Item $bin -Recurse -Force }
Invoke-Native dotnet @('build', (Join-Path $Root 'installer\msi\KineForge.Msi.wixproj'), '-c', 'Release', '-nologo', '-v', 'q',
    "-p:StageDir=$stage", "-p:ProductVersion=$version", "-p:LicenseRtf=$rtf", "-p:OutputPath=$bin\")
$msi = Get-ChildItem $bin -Recurse -Filter 'KineForge-x64.msi' | Select-Object -First 1
if (-not $msi) { throw 'The MSI build reported success but produced no KineForge-x64.msi' }
New-Item -ItemType Directory $Dist -Force | Out-Null
Copy-Item $msi.FullName (Join-Path $Dist 'KineForge-x64.msi') -Force
'{0:N1} MB  dist\KineForge-x64.msi' -f ((Get-Item (Join-Path $Dist 'KineForge-x64.msi')).Length / 1MB)
