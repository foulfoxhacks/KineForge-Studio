# KineForge Spatial: local speech (KB-05..KB-08)

Dictation for the Spatial keyboard, transcribed on this PC with whisper.cpp. No cloud service, no
account, no network traffic except a model download the user asks for.

Status: implemented and unit/integration tested on the development PC. **Live microphone capture has
not been tested** (see "What was and was not tested"). Not in a release.

## Parts

| Part | Location | What it does |
|---|---|---|
| `KineForge.Speech` (exe) | `apps/speech-host/KineForge.Speech` | Worker process: WASAPI capture, 16 kHz conversion, VAD, whisper.cpp inference through Whisper.net. Also `--bench` for measurements. |
| `KineForge.Speech.Client` | `apps/speech-host/KineForge.Speech.Client` | `SpeechClient : ISpeechProvider` for the Spatial host. Starts the worker on demand, talks to it over a named pipe, downloads and verifies models, restarts the worker after a crash. Never touches audio. |
| `KineForge.Speech.Core` | `apps/speech-host/KineForge.Speech.Core` | Shared: model catalog and store, pipe protocol, audio conversion, energy VAD, microphone enumeration, backoff. |
| Tests | `tests/dotnet/KineForge.Speech.Tests` | 41 tests; 6 of them run real whisper inference and are skipped unless a model and clip are provided (below). |
| Test clip script | `apps/speech-host/tools/make-test-clip.ps1` | Makes a speech WAV with the Windows speech synthesizer from public-domain text. |

### Process model

- The host creates `new SpeechClient()` (or with `SpeechClientOptions`) and calls `StartAsync(ct)`
  (module start). That only lists microphones and installed models; **no worker process runs and no
  microphone is open.**
- `StartAsync(SpeechOptions)` (push-to-talk down / "dictate" pressed) starts `KineForge.Speech.exe`
  if it is not running, connects to it over a named pipe, and sends `start`. The worker verifies the
  model hash, loads the model (kept loaded while the worker lives), then opens the microphone.
- `StopAsync(ct)` (push-to-talk up) closes the microphone, transcribes, raises the final
  `TranscriptReceived` (`Final = true`), then returns. `CancelAsync()` closes the microphone and drops
  the audio without transcribing.
- After `IdleSeconds` (default 120) without dictation the worker exits and the model's memory is
  released. The next dictation starts it again (model load cost again: see measurements).
- The worker also exits when the pipe closes or its parent (the host) exits.
- Module `StopAsync` (through `ISpatialModule`) ends dictation and the worker.

The contract has two `StopAsync(CancellationToken)` methods (`ISpatialModule`, returning `Task`, and
`ISpeechProvider`, returning `Task<CommandResult>`; the compiler warns CS0108). `SpeechClient`
implements the module one explicitly: calling `StopAsync` on an `ISpeechProvider` or `SpeechClient`
reference stops *listening*; calling it on an `ISpatialModule` reference stops the *module*. The
contract file was not changed.

### Pipe

- Name `KineForge.Speech.<host pid>.<16 random hex>`, created by the worker with
  `PipeOptions.CurrentUserOnly` (ACL for the current user only; the client checks the server's owner).
  One client per worker.
- Newline-delimited JSON, at most 256 KiB per message, protocol version checked at connect (`hello`).
- Requests: `start`, `stop`, `cancel`, `unload`, `ping`, `shutdown`. Worker messages: `hello`,
  `state`, `transcript`, `result`, `bye`.

### Crash handling (KB-08)

If the pipe closes without a `bye` (crash, killed process), the client sets `State = Error`,
`LastError` = "The speech worker stopped unexpectedly (exit code N)" and `Capability = Failed`, then
restarts the worker with exponential backoff (1 s, 2 s, 4 s, 8 s, 16 s; five attempts, capped at
30 s). A successful restart returns `Capability` to `Available` and `State` to `Idle`; the new worker
then idles out normally. **An interrupted dictation is not resumed** — the user starts again, so
nothing is recorded without a new explicit action. After five failed restarts `Capability` stays
`Failed` until the next `StartAsync`, which tries again once.

### Capability

| Situation | Capability |
|---|---|
| Module not started / stopped | `Disabled` |
| `KineForge.Speech.exe` missing | `Unsupported` |
| Worker crashed, restarting or given up | `Failed` (reason says which) |
| Windows denied microphone access (privacy switch) | `PermissionRequired` (reason names the setting) |
| No active capture device | `Unavailable` |
| No model installed | `Unavailable` |
| Otherwise | `Available` |

`Refresh()` re-reads devices and models (call it when the keyboard opens or on device change).

## Models

Not bundled. `InstallModelAsync(id)` downloads only when called (the UI must show the size first),
writes to `<file>.partial` while hashing, and moves the file into place only when size and SHA-256
match. A mismatched or cancelled download is deleted. Before each load the worker re-checks the hash;
the result is cached in `<model>.verified` (size + write time + hash), so the full hash runs once
per file change. `RemoveModelAsync` unloads the model in the worker first and refuses while dictating.

Folder: `%LOCALAPPDATA%\KineForge\models`, or `<KINEFORGE_DATA_DIR>\models` (also the old
`FBS_DATA_DIR`, and `data\models` beside the program in portable mode — same rules as
`KineForge.Common.AppPaths`).

Source: `https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/<file>`,
the official whisper.cpp model repository pinned to one commit. License: MIT (OpenAI Whisper weights,
MIT; ggml conversion by the whisper.cpp project, MIT; the repository's model card says `license: mit`).

Every file below was downloaded on 2026-12-22 from the pinned URL and hashed locally with
`sha256sum`; each size and hash matched the repository's Git LFS record.

| Id | File | Languages | Bytes | SHA-256 |
|---|---|---|---|---|
| tiny | ggml-tiny.bin | 99 | 77,691,713 | `be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21` |
| tiny.en | ggml-tiny.en.bin | English | 77,704,715 | `921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f` |
| tiny-q5_1 | ggml-tiny-q5_1.bin | 99 | 32,152,673 | `818710568da3ca15689e31a743197b520007872ff9576237bda97bd1b469c3d7` |
| base | ggml-base.bin | 99 | 147,951,465 | `60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe` |
| base.en | ggml-base.en.bin | English | 147,964,211 | `a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002` |
| base-q5_1 | ggml-base-q5_1.bin | 99 | 59,707,625 | `422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898` |
| small | ggml-small.bin | 99 | 487,601,967 | `1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b` |
| small.en | ggml-small.en.bin | English | 487,614,201 | `c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d` |
| small-q5_1 | ggml-small-q5_1.bin | 99 | 190,085,487 | `ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb` |

Medium and large models (0.5–3 GB) are left out: on a GTX 1660 Ti PC that is already running a VR
game and pose inference they cost too much RAM/VRAM for dictation.

English-only (`.en`) models: the client refuses a non-English language for them, and the worker
always runs them with `language = en` (with "auto" whisper reports a meaningless language id for
`.en` models — seen in testing as "sq" and "hr").

## Audio, privacy and what is kept

- Nothing is captured before `StartAsync(SpeechOptions)`. Module start, `Refresh()` and microphone
  listing only enumerate WASAPI endpoints; no capture stream is opened.
- The worker opens the device in WASAPI shared mode only after the model is verified and loaded,
  converts to 16 kHz mono floats in memory (at most 120 s per dictation; at the limit it stops and
  transcribes automatically), and **zeroes the buffer** after the final transcription or on cancel.
  Partial-transcription snapshots are zeroed after use too. Audio is never written to disk or sent
  anywhere.
- Transcripts go only to the `TranscriptReceived` event (over the pipe). The worker log
  (`<data>\logs\speech-worker.log`, 1 MB, one rollover) records state changes, timings and errors —
  never transcript text or audio. Neither the client nor the worker types, pastes or sends text:
  the caller decides.
- Optional VAD (`SpeechOptions.UseVad`): an energy detector (30 ms frames, speech = at least 10 dB
  above the clip's noise floor and above −45 dBFS, at least 150 ms in total). When it finds no speech
  the final transcript is empty and whisper is not run — whisper otherwise tends to invent text for
  silence. When it finds speech it trims leading/trailing silence (keeping 300 ms). Partial
  transcripts are skipped while no speech has been detected.
- whisper's non-speech markers (`[BLANK_AUDIO]`, `(music)` …) are removed from transcripts.
- Microphone: `SpeechOptions.MicrophoneId` is a `MicrophoneInfo.Id`; empty or `"default"` means the
  Windows default capture device at the moment dictation starts.
- Language: `SpeechOptions.Language` = null or "auto" lets whisper detect; "en-US" style codes are
  reduced to "en".
- Partial transcripts: every 1.5 s while listening, if at least 1 s of new audio arrived and the
  dictation is under 30 s, the worker transcribes the audio so far and sends it with `Final = false`.
  This is extra inference while the user speaks (see measurements); `SpeechClientOptions.Partials =
  false` turns it off.
- Windows' microphone privacy switch: access denied maps to `PermissionRequired` with the setting's
  path. A device that disappears mid-dictation ends capture; what was heard is still transcribed and
  the state message says the microphone was disconnected.

## CPU and GPU

CPU is the default (`SpeechOptions.PreferGpu = false`). Threads: half the logical processors, at most
4 (`SpeechClientOptions.Threads` overrides) — the VR game and pose inference need the rest.

`PreferGpu = true` restarts the worker with `--gpu`, which loads Whisper.net's **Vulkan** runtime
(falls back to CPU if Vulkan cannot load; the start result says `runtime=Vulkan` or `runtime=Cpu`).
CUDA was not used: Whisper.net's CUDA runtime needs the CUDA 12/13 runtime libraries installed or
shipped (hundreds of MB), and Vulkan works with the normal NVIDIA driver.

## Measurements (development PC, 2026-12-22)

PC: Intel Core i7-9750H (6 cores / 12 threads), 16 GB RAM, NVIDIA GeForce GTX 1660 Ti 6 GB (driver
621.47), Windows 11. Worker built in Release, `--bench` mode, 4 whisper threads unless noted.

Clip: `make-test-clip.ps1` output — the first two sentences of the Gettysburg Address (public domain)
spoken by the Windows "Microsoft David Desktop" voice, 16 kHz mono, **20.50 s**. Synthetic speech is
cleaner than a real microphone, so accuracy here is better than to expect live.

Each configuration ran 5 transcriptions of the whole clip in one process after one model load. RTF =
transcription time / 20.50 s (lower is faster; 0.10 means 2 s of waiting per 20 s of speech).
Language "auto" for multilingual models (detection included in the time), "en" for `.en` models.
Model files had been read shortly before, so load times are warm-cache times; a first load from a
cold disk was not measured.

### Round 2 — PC otherwise lightly loaded (about 15 % total CPU before the run)

| Model | Backend | Load | Transcription, median of 5 (range) | RTF median | Process memory after load: private / working set | Peak working set |
|---|---|---|---|---|---|---|
| tiny | CPU | 122 ms | 1.99 s (1.54–2.36) | 0.097 | 100 MB / 121 MB | 243 MB |
| tiny | CPU, 2 threads | 117 ms | 2.62 s (2.48–2.70) | 0.128 | 100 / 121 MB | 243 MB |
| tiny.en | CPU | 190 ms | 1.12 s (1.08–1.37) | 0.055 | 100 / 121 MB | 243 MB |
| tiny-q5_1 | CPU | 130 ms | 2.46 s (2.11–2.69) | 0.120 | 57 / 77 MB | 201 MB |
| base | CPU | 234 ms | 4.17 s (4.03–4.82) | 0.203 | 168 / 188 MB | 348 MB |
| base | CPU, 2 threads | 154 ms | 6.73 s (5.61–7.39) | 0.328 | 167 / 188 MB | 348 MB |
| base.en | CPU | 216 ms | 2.56 s (2.22–3.10) | 0.125 | 168 / 188 MB | 348 MB |
| base-q5_1 | CPU | 255 ms | 4.87 s (4.29–6.71) | 0.237 | 84 / 104 MB | 265 MB |
| small-q5_1 | CPU | 260 ms | 15.98 s (14.97–22.80) | 0.779 | 208 / 228 MB | 490 MB |
| small | CPU | 580 ms | 15.58 s (13.79–91.91) | 0.760 | 492 / 512 MB | 773 MB |
| tiny | Vulkan | 684 ms | 0.33 s (0.31–0.43) | 0.016 | 194 / 141 MB | 188 MB |
| tiny.en | Vulkan | 808 ms | 0.30 s (0.28–0.37) | 0.015 | 193 / 141 MB | 184 MB |
| base | Vulkan | 538 ms | 0.44 s (0.42–0.53) | 0.021 | 275 / 155 MB | 205 MB |
| base.en | Vulkan | 858 ms | 0.37 s (0.33–0.62) | 0.018 | 274 / 155 MB | 205 MB |
| small | Vulkan | 1119 ms | 0.82 s (0.80–0.89) | 0.040 | 626 / 182 MB | 290 MB |

GPU memory (whole GPU, `nvidia-smi` sampled every 100 ms; other programs' use moved by up to about
80 MiB during CPU-only runs, so treat these as approximate): tiny +268 MiB (376 → 644), tiny.en +296,
base +415 (318 → 733), base.en +437, small +810 (151 → 961).

Idle worker before any model is loaded: 8 MB private memory (measured by the client test right after
the worker connected).

Text produced (first run): tiny and tiny-q5_1 heard "our fathers" as "are fathers"; base and
base-q5_1 wrote "Four score and seven" as "4.4 and 7" / "4 score and 7"; tiny.en, base.en, small and
small-q5_1 were word-for-word correct apart from punctuation ("Four-score" for base.en). CPU and
Vulkan produced the same text for the same model.

The 91.9 s first run of `small` on CPU (the other four took 13.8–16.4 s) was not explained; it
happened while other processes were active, and was not seen with any other model in round 2.

### Round 1 — PC under heavy load (about 100 % total CPU)

Run earlier the same day while Unity (about 2.5 cores), Microsoft Defender and C++ compilers from
other work were busy; GPU also in use by Unity. Same clip, 5 runs each:

| Model | Backend | Transcription runs | RTF range |
|---|---|---|---|
| tiny | CPU | 5.3, 8.7, 4.0, 5.1, 7.4 s | 0.19–0.42 |
| base | CPU | 9.3, 11.7, 8.1, 10.2, 9.6 s | 0.39–0.57 |
| tiny.en | CPU | 6.1, 8.1, 4.6, 9.7, 6.1 s | 0.23–0.47 |
| base.en | CPU | 28.5, 11.8, 164.1, 43.5, 9.7 s | 0.48–8.0 |
| tiny | Vulkan | 28.9, 1.0, 1.2, 14.4, 15.7 s | 0.05–1.41 |
| base | Vulkan | 1.1, 1.4, 0.8, 1.7, 1.8 s | 0.04–0.09 |
| tiny.en | Vulkan | 0.8, 2.2, 1.1, 0.6, 3.9 s | 0.03–0.19 |
| base.en | Vulkan | 1.0, 0.9, 0.8, 0.8, 1.2 s | 0.04–0.06 |

### What the numbers suggest

- On an idle CPU, tiny.en and base.en transcribe 20 s of speech in about 1–3 s; multilingual base in
  about 4 s. When the CPU is saturated (as with a VR game plus pose inference) the same work took
  2–9× longer and occasionally far longer (one 164 s outlier), so CPU dictation should prefer
  tiny/tiny.en/base.en, short utterances, and partial transcripts off if the game stutters.
- Vulkan was 4–19× faster than CPU and far less affected by CPU load, at the cost of 0.27–0.44 GB
  VRAM for tiny/base and 42.8 MB of install size. **It was not measured while a VR game was rendering**:
  whisper's GPU bursts could cost frames in the headset. It stays an opt-in (`PreferGpu`).
- The 5-bit (q5_1) models halve memory but were not faster on this CPU.
- small needs about 0.5 GB RAM and runs slower than real time on a loaded CPU; on Vulkan it is fast
  but uses about 0.8 GB VRAM. It is in the catalog for users with headroom, not as a default.
- Suggested defaults for the UI: tiny.en (English) or base (other languages) on CPU.

None of these numbers were taken with a VR game running; the loaded round is the closest
approximation measured.

## What was and was not tested

Tested on this PC (`dotnet test`, 41 tests, all passing; 6 need a model and the clip):

- Catalog, hashes, download with good/bad/short/cancelled bodies, sidecar cache and tamper detection.
- 16 kHz conversion (float/16/24-bit, channel mixdown, 8–48 kHz resampling, anti-aliasing), VAD,
  transcript cleanup, pipe protocol framing, backoff.
- Real worker process: start on demand, hash rejection before any capture, idle exit (not treated as
  a crash), crash → `Failed`/`Error` → automatic restart → `Available`, module stop ends the worker.
- Dictation session end to end with real whisper (tiny) and the clip played through a fake capture
  source: partials then final transcript, states Loading → Listening → Transcribing → Idle, capture
  closed and audio buffer gone afterwards; cancel discards without a transcript; VAD skips silence;
  microphone permission denial → `Denied` / `PermissionRequired`; device lost mid-dictation still
  transcribes what was heard.
- Microphone enumeration on this PC (lists endpoints; opens no stream).

Not tested:

- **Live microphone capture** (`MicCapture`, WASAPI shared mode). It was not exercised because doing so
  would record whoever is near the PC without their consent during an unattended run. The conversion
  code it uses is tested; the WASAPI wiring and device-format handling with real hardware are not.
  First thing to check by hand: start dictation with a real microphone and confirm the transcript.
- The Windows microphone privacy switch with real hardware (only the error mapping is tested).
- Vulkan on other GPUs, CUDA (not included), and any GPU run while a VR game renders.
- The Spatial host integration (keyboard UI, push-to-talk binding) — not built yet.

## Install size

Worker output (`out/dotnet/bin/KineForge.Speech/release`, framework-dependent, .NET 10 runtime not
counted): **46 MB**, of which 42.8 MB is the optional Vulkan backend (`ggml-vulkan-whisper.dll` alone
is 40.6 MB). CPU-only would be about 3.6 MB (managed assemblies 2.4 MB, CPU natives 2.2 MB). The
packages' natives for other platforms (about 100 MB) are pruned by a build target in
`KineForge.Speech.csproj`. Models are separate downloads (32 MB to 488 MB each, table above).

## Running the model tests and benchmark

```powershell
powershell -NoProfile -File apps\speech-host\tools\make-test-clip.ps1 -Out out\speech\gettysburg.wav
$env:KINEFORGE_SPEECH_TEST_MODEL = "C:\path\to\ggml-tiny.bin"   # downloaded yourself, hash as above
$env:KINEFORGE_SPEECH_TEST_WAV = "$PWD\out\speech\gettysburg.wav"
dotnet test tests\dotnet\KineForge.Speech.Tests -c Release
out\dotnet\bin\KineForge.Speech\release\KineForge.Speech.exe --bench --model $env:KINEFORGE_SPEECH_TEST_MODEL --wav $env:KINEFORGE_SPEECH_TEST_WAV --runs 5 [--gpu] [--threads 2]
```

Without the two variables the six model tests are reported as skipped; tests never download models.
