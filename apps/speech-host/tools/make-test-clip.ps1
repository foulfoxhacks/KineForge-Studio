# SPDX-License-Identifier: Apache-2.0
# Generates a speech test clip with the Windows built-in speech synthesizer (no microphone, no download).
# Text: opening of the Gettysburg Address (1863, public domain). The clip is a local test input only;
# it is not committed or shipped.
# Usage (Windows PowerShell 5.1, which has System.Speech):
#   powershell -NoProfile -File apps\speech-host\tools\make-test-clip.ps1 -Out out\speech\gettysburg.wav
param([Parameter(Mandatory = $true)][string]$Out)
Add-Type -AssemblyName System.Speech
$text = "Four score and seven years ago our fathers brought forth on this continent, a new nation, " +
        "conceived in Liberty, and dedicated to the proposition that all men are created equal. " +
        "Now we are engaged in a great civil war, testing whether that nation, or any nation so conceived " +
        "and so dedicated, can long endure."
$dir = Split-Path -Parent ([System.IO.Path]::GetFullPath($Out))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$s = New-Object System.Speech.Synthesis.SpeechSynthesizer
$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$s.SetOutputToWaveFile([System.IO.Path]::GetFullPath($Out), $fmt)
$s.Speak($text)
Write-Output "voice: $($s.Voice.Name)"
$s.Dispose()
