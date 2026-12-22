<#
.SYNOPSIS
  Uninstalls KineForge for the current user. Your data (profiles, calibration, recordings, settings)
  is kept unless you pass -RemoveData, which asks for confirmation and makes a backup zip first.
.EXAMPLE
  .\scripts\uninstall.ps1                 # remove the program, keep your data
  .\scripts\uninstall.ps1 -RemoveData     # also delete %LOCALAPPDATA%\KineForge (after a backup)
#>
# SPDX-License-Identifier: Apache-2.0
param(
    [switch]$RemoveData,
    [switch]$Quiet,
    # The installer's AppId. Only change it to remove the side-by-side test build (build-installer.ps1 -TestInstaller).
    [string]$AppId = '{6E0C3F2B-8D4A-4F6E-9B1A-3C7D5E2F9A10}',
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'KineForge')
)
$ErrorActionPreference = 'Stop'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${AppId}_is1"
$entry = Get-ItemProperty $key -ErrorAction SilentlyContinue
if (-not $entry) {
    Write-Host "KineForge is not installed for this user (no uninstall entry $AppId)."
} else {
    $exe = ($entry.UninstallString -replace '^"|"$', '')
    if (-not (Test-Path $exe)) { throw "The uninstaller '$exe' is missing. Remove the folder $($entry.InstallLocation) by hand." }
    Write-Host "Uninstalling $($entry.DisplayName) from $($entry.InstallLocation)"
    # The uninstaller stops the SteamVR driver registration that points into the program folder,
    # removes shortcuts and the Start-with-Windows entry, and never touches the data folder.
    $p = Start-Process $exe -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    # Inno's uninstaller copies itself to %TEMP% and returns before it has finished.
    for ($i = 0; $i -lt 120 -and (Test-Path $key); $i++) { Start-Sleep -Milliseconds 500 }
    if (Test-Path $key) { throw "Uninstall did not finish (exit code $($p.ExitCode))." }
    Write-Host 'Program removed.'
}

if (-not $RemoveData) {
    if (Test-Path $DataDir) { Write-Host "Your data was kept in $DataDir" }
    return
}
if (-not (Test-Path $DataDir)) { Write-Host "No data folder at $DataDir"; return }
if (-not $Quiet) {
    $answer = Read-Host "Delete all KineForge data in $DataDir (a backup zip is made first)? Type DELETE to confirm"
    if ($answer -ne 'DELETE') { Write-Host 'Data kept.'; return }
}
$backup = Join-Path ([Environment]::GetFolderPath('MyDocuments')) ("KineForge-data-backup-{0:yyyyMMdd-HHmmss}.zip" -f (Get-Date))
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($DataDir, $backup, 'Optimal', $true)
$zip = [System.IO.Compression.ZipFile]::OpenRead($backup)
$count = $zip.Entries.Count; $zip.Dispose()
$files = @(Get-ChildItem $DataDir -Recurse -File).Count
if ($count -lt $files) { throw "The backup has $count entries but the folder has $files files; data NOT deleted. Backup: $backup" }
Remove-Item $DataDir -Recurse -Force
Write-Host "Data deleted. Backup: $backup"
