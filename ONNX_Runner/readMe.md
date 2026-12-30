# Tsubaki TTS Engine v1.0.12

[![C#](https://img.shields.io/badge/C%23-512BD4?style=flat)](https://learn.microsoft.com/dotnet/csharp/)
[![.NET 10](https://img.shields.io/badge/.NET%2010-512BD4?style=flat)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-512BD4?style=flat)](https://dotnet.microsoft.com/apps/aspnet)
[![JavaScript](https://img.shields.io/badge/JavaScript-9A6700?style=flat)](wwwroot/js)
[![ONNX Runtime](https://img.shields.io/badge/ONNX%20Runtime-356A9A?style=flat)](https://github.com/microsoft/onnxruntime)
[![Piper](https://img.shields.io/badge/Piper-465A72?style=flat)](https://github.com/rhasspy/piper)
[![OpenVoice V2](https://img.shields.io/badge/OpenVoice%20V2-465A72?style=flat)](https://github.com/myshell-ai/OpenVoice)
[![eSpeak NG](https://img.shields.io/badge/eSpeak%20NG-465A72?style=flat)](https://github.com/espeak-ng/espeak-ng)
[![Lingua](https://img.shields.io/badge/Lingua-465A72?style=flat)](https://github.com/searchpioneer/lingua-dotnet)

[![Local & Offline](https://img.shields.io/badge/Local%20%26%20Offline-267A68?style=flat)](#quick-start)
[![OpenAI-compatible TTS](https://img.shields.io/badge/OpenAI--compatible%20TTS-267A68?style=flat)](#openai-api-compatibility)
[![Voice Cloning](https://img.shields.io/badge/Voice%20Cloning-267A68?style=flat)](#voice-cloning-openvoice-v2)
[![Multilingual](https://img.shields.io/badge/Multilingual-267A68?style=flat)](#cross-language-pronunciation)
[![Real-Time Streaming](https://img.shields.io/badge/Real--Time%20Streaming-267A68?style=flat)](#real-time-streaming)
[![Built-in Web UI](https://img.shields.io/badge/Built--in%20Web%20UI-267A68?style=flat)](#web-dashboard)
[![Audio DSP](https://img.shields.io/badge/Audio%20DSP-267A68?style=flat)](#audio--dsp)
[![CPU / GPU](https://img.shields.io/badge/CPU%20%2F%20GPU-465A72?style=flat)](#download)
[![Windows / Linux](https://img.shields.io/badge/Windows%20%2F%20Linux-465A72?style=flat)](#download)

**Tsubaki is an open-source local text-to-speech (TTS) engine with zero-shot voice cloning and an OpenAI-compatible API.**

A Piper (VITS) model provides the base voice and its inventory of speech sounds. Tsubaki adds **interchangeable voices, cross-language pronunciation, and audio control** without replacing that model. Shape speech for a particular character, device, or environment.

Built with **C# (.NET 10)** and **ONNX Runtime**, Tsubaki runs locally on Windows and Linux with CPU or GPU acceleration. Packaged builds include the .NET runtime and need no Python environment or .NET SDK. Once the models and native dependencies are installed, speech synthesis and voice cloning work offline.

**[Download Tsubaki](https://github.com/MrHryhorii/SmartStack/releases)** · **[Quick Start](#quick-start)** · **[Connect a client](#openai-api-compatibility)** · **[Clone a voice](#voice-cloning-openvoice-v2)**

## Web Dashboard

![Dashboard preview](tsubaki-tts.png)

Open the built-in dashboard at [http://localhost:5045](http://localhost:5045) after startup. Try voices, pronunciation, pitch, volume, effects, and room acoustics, then stream the result in a supported format or save it. No separate client or API integration is needed.

## Key Features

- **Zero-shot voice cloning (OpenVoice V2)** — create a compact, reusable voice fingerprint from a clean [5–15 second WAV recording](#adding-a-voice), adjust the blend with the base voice, and select cloned voices without training or replacing the Piper model.
- **Cross-language pronunciation** — approximate speech in different languages with the same Piper model through [automatic or explicit language selection and phoneme adaptation](#cross-language-pronunciation). Use inline IPA or the [phonemization API](#phonemize-text) for additional pronunciation control.
- **Voice and spatial effects** — combine [character effects, room acoustics, and device equalizers](#audio--dsp) to shape the voice and its acoustic setting, with adjustable pitch and volume.
- **OpenAI-compatible speech API** — [connect existing TTS clients](#openai-api-compatibility) or use the [extended Tsubaki endpoint](#tsubaki-endpoint) to control pronunciation, synthesis, cloning, and effects per request.
- **Real-time streaming** — start playback before synthesis finishes using [HTTP streaming or Server-Sent Events (SSE)](#real-time-streaming) with supported response formats.
- **Hardware resource controls** — choose a [CPU, WebGPU, DirectML, or CUDA build](#download) and configure [concurrency and request limits](#resource-management) to reduce the risk of CPU or GPU resource exhaustion under load.

## Who Is This For?

Tsubaki is designed for AI agents, companions, chatbots, VTubers, game developers, and home voice servers. Use it with TTS-capable clients such as SillyTavern or local LLM frontends such as Open WebUI (including Ollama-based setups), or integrate the speech API into LangChain, AutoGen, and custom applications.

## Documentation

- **Get started** — [Quick Start](#quick-start) · [Choose a Build](#download) · [Dashboard](#web-dashboard) · [Essential Settings](#essential-settings)
- **Pronunciation** — [Cross-Language Pronunciation](#cross-language-pronunciation) · [Inline IPA](#inline-phoneme-input) · [Phonemize](#phonemize-text)
- **Connect a client** — [OpenAI](#openai-api-compatibility) · [Request Parameters](#standard-parameters) · [Tsubaki](#tsubaki-endpoint) · [Streaming](#real-time-streaming) · [API Endpoints](#api-endpoints) · [Server Status](#server-status) · [HTTP Errors](#http-errors)
- **Choose a voice** — [Cloning](#voice-cloning-openvoice-v2) · [Piper Voices](#piper-voice-models) · [Model Management](#installation--model-management)
- **Adjust the sound** — [DSP Defaults](#server-side-dsp-defaults) · [Pitch and Volume](#default-pitch-volume--sample-rate) · [Effects](#available-effects) · [Environments](#available-environments) · [Equalizers](#available-equalizer-profiles)
- **Configure the server** — [Settings Index](#server-configuration-appsettingsjson) · [Network](#network--access) · [Formats and Text Limits](#api-settings) · [Languages](#language-detection-configuration) · [Text Processing](#text-processing) · [Slots and Queues](#resource-management) · [Per-IP Limits](#per-ip-rate-limits)
- **Tune and deploy** — [ONNX Runtime](#onnx-runtime-optimization) · [Build From Source](#building-from-source) · [Tests](Tests/README.md) · [Docker and Linux](#docker--linux-deployment)

---

## Quick Start

### 1. Download the Release

Download the ZIP for your OS from [GitHub Releases](https://github.com/MrHryhorii/SmartStack/releases) and extract the entire archive. Start with **CPU** for basic speech or see [Download](#download) for GPU options.

### 2. Add a Piper Voice Model (Optional)

The release includes a default Piper voice. To use a different one, download its matching `.onnx` and `.onnx.json` files from [Piper voices](https://huggingface.co/rhasspy/piper-voices/tree/main). Keep just the intended pair in `Model/` next to the executable, or set [exact file paths](#option-c--exact-file-paths-advanced) if you keep the bundled voice too.

See [Fallback Model Settings](#fallback-model-settings) for download behavior when Tsubaki cannot load a local model.

### 3. Run the Server

With voice cloning enabled, startup prepares the voice fingerprints and downloads any missing OpenVoice models. If you only need Piper speech, set `ClonerSettings.EnableCloning` to `false` in `appsettings.json` before launching.

On Windows, open the extracted folder and double-click `TsubakiTTS.exe`.

On Linux, install eSpeak NG for pronunciation and LAME if your client uses MP3 or Base64 JSON. To install both on Debian or Ubuntu:

```bash
sudo apt-get update
sudo apt-get install -y espeak-ng libmp3lame0
```

On Arch Linux:

```bash
sudo pacman -Syu --needed espeak-ng lame
```

Then, from the extracted folder, run:

```bash
chmod +x ./TsubakiTTS
./TsubakiTTS
```

After startup and warm-up, Tsubaki opens the dashboard automatically when possible. You can also open `http://localhost:5045` yourself.

### 4. Test Speech Synthesis

Open the dashboard, select the base voice (`piper_base`), and set **Pronunciation** to **Auto**. Enter any text, or copy the full example below using its copy button and paste it into the text box. It mixes English, Spanish, French, and Ukrainian with punctuation and technical text:

```text
Maya checked config.prod.json—twice—and whispered, "No... esto no funciona; but maybe, demain, ça ira?", then added (almost laughing): Я перевірю ще раз — pero, please, don't restart https://example.com/api?v=2.3.1&mode=fast; if Dr. Smith replies, say "sí, d'accord", otherwise... wait.
```

Click **Generate**, then play the result or click **Download** to save it. Choose a specific language instead of **Auto** and generate the text again to hear the difference. See [Cross-Language Pronunciation](#cross-language-pronunciation) for language settings and limitations.

To try voice cloning, select an available bundled voice such as `alloy` and generate the same text again. To use your own recording, see [Adding a Voice](#adding-a-voice).

To use Tsubaki from another application, see [OpenAI API Compatibility](#openai-api-compatibility).

---

## Download

**[Tsubaki TTS Engine packaged builds (GitHub Releases)](https://github.com/MrHryhorii/SmartStack/releases)**

The Windows and Linux x64 packages include a Piper model and sample voices for cloning.

| Build | Platform | When to choose it |
| --- | --- | --- |
| CPU | Windows, Linux | Start with Piper speech. Voice cloning also works on the CPU but takes more processing time. |
| WebGPU | Windows, Linux | Accelerate OpenVoice cloning. Linux needs a working Vulkan driver. |
| DirectML | Windows | Use an alternative GPU backend for NVIDIA, AMD, or Intel hardware. |
| CUDA | Linux | Use an NVIDIA GPU on a host with the [required CUDA and cuDNN libraries](#bare-metal-linux-cuda-gpu--not-recommended). |

By default, Piper starts on the CPU even in GPU builds. To let it use the GPU too, see [`ForcePiperToCpu`](#resource-management).

---

## Essential Settings

The shipped configuration works without advanced tuning. To change defaults, edit `appsettings.json` next to the executable and restart Tsubaki. Merge the example blocks without removing other settings. [Server Status](#server-status) reports the active model, voices, audio settings, and formats.

| Goal | First setting to check |
| --- | --- |
| Use a different Piper voice | Put the matching model files in `Model/`, change [`ModelSettings.ModelDirectory`](#adding-a-piper-model) to use another folder, or select [exact paths](#option-c--exact-file-paths-advanced) to choose between several pairs. |
| Run Piper without OpenVoice | Set [`ClonerSettings.EnableCloning`](#fine-tuning-cloning-behavior) to `false` and use `"piper_base"`. |
| Choose pronunciation languages | Add expected languages to [`PhonemizerSettings.SupportedLanguages`](#language-detection-configuration), or use `[]` with detection enabled for lightweight script-based routing. Set [`PhonemizerSettings.UseLanguageDetector`](#language-detection-configuration) to `false` to use the model language by default. |
| Skip emoji | Set [`PhonemizerSettings.ReadEmojis`](#language-detection-configuration) to `false`. |
| Get a WAV file from a client that omits the format | Set [`ApiSettings.DefaultResponseFormat`](#api-settings) to `"wav"`. |
| Hear the first part sooner | Use a [streamable format](#audio-formats) with [`StreamSettings.EnableStreaming`](#streaming-settings) and [`ChunkerSettings.EarlySplit`](#text-processing) enabled. WAV waits for the complete file. |
| Adjust pauses between sentences | Change [`ChunkerSettings.SentencePauseSeconds`](#text-processing). |
| Change the sound for an OpenAI client | Try `"Telephone"` in [`EffectsSettings.DefaultEffect`](#default-equalizer-effects--environments) or adjust [`DspSettings.DefaultPitch` and `DefaultVolume`](#default-pitch-volume--sample-rate). |
| Bypass effects for all clients | Set [`EffectsSettings.EnableGlobalEffects`](#default-equalizer-effects--environments) to `false`. Pitch, volume, and the low-pass filter still work. |

See [Server Configuration](#server-configuration-appsettingsjson) for the settings index.

---

## Cross-Language Pronunciation

Use the same Piper model for multilingual dialogue, foreign names, or mixed-language AI responses. Tsubaki selects eSpeak NG rules for the intended language and adapts unsupported sounds to the model's phoneme inventory. This works with base and cloned voices; cloning does not expand that inventory.

`text → language selection → target-language phonemes → model phoneme adaptation → Piper`

> [!NOTE]
> This is pronunciation adaptation, not translation or native multilingual synthesis. Foreign speech may retain an accent or lose distinctions the model cannot produce. For a more natural pronunciation, choose a Piper model trained for the target language.

### Choosing the Language

- **Automatic:** select **Auto** in the dashboard's Pronunciation dropdown or leave the request language unset. The server uses its configured language routing. Use this for mixed-language text, such as the [Quick Start example](#4-test-speech-synthesis).
- **Explicit:** choose the intended language in the dashboard, or set `"language": "fr"` in a Tsubaki [speech request](#tsubaki-endpoint) or [phonemization request](#phonemize-text) to use French pronunciation rules. This changes pronunciation, not the selected voice. If a requested dialect is unavailable, Tsubaki tries a more general code for the same language.

The shipped statistical detection candidates are English, Spanish, French, and the loaded model's language. For other languages you expect in mixed-language text, add their codes to `PhonemizerSettings.SupportedLanguages` in `appsettings.json` and restart. For example, add `"uk"` for Ukrainian. Script-based routing can recognize Cyrillic, but script alone does not always identify the intended language. **Keep the candidate list focused on the languages you actually use.**

See [Language Detection Configuration](#language-detection-configuration) for the full settings and advanced tuning.

### Inline Phoneme Input

Use the International Phonetic Alphabet (IPA) directly in normal text when spelling alone cannot express the intended pronunciation, for example with names, unfamiliar words, or fictional languages.

- **`[[...]]` is an explicit raw-phoneme block.** Its contents are always treated as phonemes and bypass normal text phonemization and language detection. The phonemes are still validated against the active Piper model, so sounds that the model does not support are adapted to the closest available alternatives.
- **`[...]` and `/.../` are compatibility forms rather than strict commands.** They require clear IPA notation throughout the block and appropriate boundaries outside words or technical syntax. Letters shared with ordinary writing, such as `ø`, `æ`, or `ç`, are insufficient on their own. Use `[[...]]` for ambiguous phoneme input.

For example:

```text
The word is [[həˈloʊ]].
```

explicitly supplies phonemes, while:

```text
The word is [hello].
```

does not automatically bypass normal text pronunciation merely because brackets were used.

### Phonemize Text

Use `POST /tsbk/audio/phonemize` to inspect or reuse pronunciation without generating audio: test language detection, prepare phoneme input, or pass it to a compatible engine. Send an `input` string and optionally a `language` code to select pronunciation rules for a word or phrase. Omit `language` or set it to `"auto"` for configured language routing. It has its own [slots and queue](#resource-management). With Tsubaki running, use a Bash-compatible shell (such as Git Bash on Windows):

```bash
curl http://localhost:5045/tsbk/audio/phonemize \
  -H "Content-Type: application/json" \
  -d '{"input":"chat","language":"fr"}'
```

The response contains the `text` after applying [`MaxTextLength`](#api-settings) and the `phonemes` adapted to the active Piper model. To synthesize the returned phonemes in Tsubaki, wrap them in [`[[...]]`](#inline-phoneme-input) inside the speech request's `input`.

> [!NOTE]
> The phonemes describe pronunciation but do not preserve the full sentence context or all prosodic information. Other synthesis engines may use different phoneme inventories or punctuation conventions.

---

## OpenAI API Compatibility

In an OpenAI-compatible client such as SillyTavern or Open WebUI, select the OpenAI speech provider. Use the base URL if the client appends `/audio/speech`, otherwise use the full speech URL. Both routes use the same engine.

| Setting | Value |
| --- | --- |
| OpenAI | Base URL: `http://localhost:5045/v1`<br>Speech URL: `http://localhost:5045/v1/audio/speech` |
| Tsubaki | Base URL: `http://localhost:5045/tsbk`<br>Speech URL: `http://localhost:5045/tsbk/audio/speech` |
| API key | Leave empty, or enter `local` if required by the client. Tsubaki [does not authenticate clients](#network--access). |
| Model | `tts-1` |
| Voice | `piper_base` or a local voice ID. [Bundled voices](#voice-sources--attribution) include OpenAI-compatible names such as `alloy`, `echo`, and `nova`. List available IDs via `GET /tsbk/audio/voices` after startup. |

Use `/v1` if the client also queries `/models`. Tsubaki implements speech and model-discovery compatibility, not the complete OpenAI API. For per-request sound and pronunciation controls, see the [Tsubaki endpoint](#tsubaki-endpoint). For standard clients, configure [server sound defaults](#server-side-dsp-defaults) instead.

### Standard Request

With the server running, copy this command into a Bash-compatible shell to create `speech.wav`. The example uses the base Piper voice, so neither LAME nor voice cloning is required. The same request body works at `/tsbk/audio/speech`. To save MP3 instead, use `"response_format": "mp3"` and the filename `speech.mp3` (requires LAME).

```bash
curl --fail -o speech.wav http://localhost:5045/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{
    "model": "tts-1",
    "input": "Text to synthesize.",
    "voice": "piper_base",
    "response_format": "wav",
    "speed": 1.0
  }'
```

### Standard Parameters

Both speech endpoints accept these fields; only `input` is required. Examples show alternatives, not additional defaults. Tables list preferred JSON types: both routes also accept parseable numeric and boolean strings, clamp readable numbers to the listed ranges, and use defaults for unusable optional values. Unknown fields are ignored.

| Field | Type | If omitted | Purpose and examples |
| --- | --- | --- | --- |
| `model` | string | Active Piper model | Compatibility selector (e.g. `"tts-1"`); both routes ignore it and use the loaded Piper model. |
| `input` | string | Required | Text to synthesize, for example `"Hello world."`. Other non-null JSON values are read as JSON text; missing, null, or blank input is rejected. |
| `voice` | string or object | `"piper_base"` | Selects the base or a [loaded cloned voice](#adding-a-voice). `"piper_base"` selects the base Piper voice without cloning; `"alloy"` or `{ "id": "alloy" }` selects the bundled clone when available. Missing, unsupported, or unavailable voice selections fall back to the base Piper voice. |
| `response_format` | string | [`DefaultResponseFormat`](#api-settings) (validated) | Selects an [audio format or response representation](#audio-formats). Omitted or unrecognized values use the startup-validated default. WAV needs no LAME; explicit MP3 or Base64 JSON requests without LAME return HTTP `503`. |
| `instructions` | string | No effect | Accepted for compatibility but ignored: Piper and OpenVoice have no equivalent natural-language style-control input. Voice selection, server defaults, and Tsubaki request parameters provide sound controls instead. |
| `speed` | float | `1.0` | Speech speed from `0.25` to `4.0`: `1.0` preserves the model's speed, `0.9` slows it, and `1.2` speeds it up. |
| `stream_format` | string | `"audio"` | Response framing, independent of delivery timing: `"audio"` for binary audio or JSON, `"sse"` for Server-Sent Events. Unrecognized values use `"audio"`. |
| `stream` | bool | [`EnableStreaming`](#streaming-settings) | Controls delivery timing (Tsubaki extension). `true` starts delivery during synthesis for streamable formats; `false` waits for completion. WAV always waits for completion. See [streaming settings](#streaming-settings). |

#### Audio Formats

Both speech endpoints produce mono audio. The following content types apply to successful responses with `"stream_format": "audio"`.

| `response_format` | Content-Type | Audio data |
| --- | --- | --- |
| `wav` | `audio/wav` | WAVE file containing signed 16-bit PCM. |
| `mp3` | `audio/mpeg` | MP3 bitstream (requires LAME). |
| `opus` | `audio/ogg; codecs=opus` | Opus audio in an Ogg container. |
| `flac` | `audio/flac` | Losslessly compressed 16-bit audio. |
| `aac` | `audio/aac` | AAC-LC audio with ADTS framing. |
| `pcm` | `audio/pcm` | Raw signed 16-bit little-endian PCM, without a file header. |
| `b64_json` | `application/json` | [Base64-encoded MP3 in JSON](#base64-json-response) (requires LAME). |

**Sample rates:** For explicit output rates, WAV, PCM, and FLAC use the requested rate within the allowed range. MP3, AAC, Opus, and the MP3 inside `b64_json` use the nearest supported encoder rate. An explicit output-rate override is applied after effects and voice cloning; processing may also use a codec-compatible rate earlier. Lower rates reduce high-frequency detail; increasing the rate does not restore it.

**Response headers:** Successful speech responses include `X-Audio-Codec` (the format name, except `b64_json` reports `mp3`) and `X-Audio-Sample-Rate` in Hz. Use the latter to play raw PCM at the correct rate. Ogg Opus always reports `48000`.

> [!NOTE]
> For MP3 (including `b64_json`), when automatic sample-rate selection is used (`samplerate: 0` or an inherited rate of `0`), the sample-rate header reports the rate supplied to LAME, which may differ from the encoded MP3 rate. Read the MP3 frame headers if the exact rate is required.

With `"stream_format": "sse"`, the content type is `text/event-stream`; the audio format is unchanged. See [Real-Time Streaming](#real-time-streaming) for event framing and delivery.

#### Base64 JSON Response

Set `"response_format": "b64_json"` when a client needs audio embedded in JSON instead of a binary audio response.

```json
{
  "audioContent": "<base64-encoded MP3>"
}
```

`b64_json` is a response representation, not a separate audio codec: Tsubaki Base64-encodes MP3 bytes in `audioContent` with either `"stream": false` or `"stream": true`. With the default `"stream_format": "audio"`, streaming sends one continuous JSON/Base64 response as audio becomes available. Whole-document JSON parsers must wait for the closing suffix.

With `"stream_format": "sse"`, `b64_json` uses SSE events instead of one continuous JSON document. Each `speech.audio.delta` event contains an independently Base64-encoded MP3 chunk in `audioContent`:

```text
data: {"type":"speech.audio.delta","audioContent":"<base64-encoded MP3 chunk>"}
```

Base64-decode each `audioContent` value separately and **concatenate the decoded MP3 bytes, not the Base64 strings**. The `stream` field controls when the events are sent, as described in [Real-Time Streaming](#real-time-streaming).

---

## Tsubaki Endpoint

Use `/tsbk/audio/speech` for per-utterance [effects](#dsp-effect-parameters), [pronunciation and synthesis](#synthesis-parameters), and [cloning controls](#cloning-parameters) alongside the [standard speech fields](#standard-parameters). The OpenAI route ignores these extensions. Only `input` is required. Omitted options inherit server or model defaults.

### First Tsubaki Request

With the server running and global effects enabled, run this command in a Bash-compatible shell to create a WAV file with an old intercom sound. The `Telephone` effect adds coloration, while an 8 kHz output rate limits high-frequency detail. The example uses the base Piper voice, so neither cloning nor LAME is required. The additional fields apply only to this request.

```bash
curl --fail -o speech.wav http://localhost:5045/tsbk/audio/speech \
  -H "Content-Type: application/json" \
  -d '{
    "input": "This message is coming from an old intercom.",
    "voice": "piper_base",
    "response_format": "wav",
    "samplerate": 8000,
    "effect": "Telephone",
    "effect_intensity": 0.8
  }'
```

### Full Request Example

This example combines the bundled `"alloy"` clone (when available), telephone effect, room acoustics, playback profiles, and an 8 kHz output rate. These are illustrative values, not defaults or a required combination. List available IDs with `GET /tsbk/audio/voices`; use `"piper_base"` without cloning. Without LAME, set `response_format` to `"wav"` and save to `speech.wav`.

```bash
curl --fail -o speech.mp3 http://localhost:5045/tsbk/audio/speech \
  -H "Content-Type: application/json" \
  -d '{
    "model": "tts-1",
    "input": "This message is coming from an old intercom.",
    "voice": "alloy",
    "response_format": "mp3",
    "samplerate": 8000,
    "speed": 1.0,
    "stream": true,
    "stream_format": "audio",
    "early_split": true,
    "language": "auto",

    "equalizer": ["handset-class-device", "telephony-class-application"],

    "effect": "Telephone",
    "effect_intensity": 0.8,

    "environment": "ConcreteHall",
    "environment_intensity": 0.3,
    "extend_reverb_tail": true,

    "pitch": 0.9,
    "volume": 1.5,

    "noise_scale": 0.667,
    "noise_w": 0.8,

    "clone_intensity": 0.85,
    "tone_temperature": 0.7,
    "low_pass_q_factor": 0.707
  }'
```

### DSP Effect Parameters

On `/tsbk/audio/speech`, omit a field or send `null` to inherit the corresponding default in [`EffectsSettings`](#default-equalizer-effects--environments). `EnableGlobalEffects: false` bypasses all three layers even when the request specifies effects.

| Parameter | Type | If omitted | Purpose and examples |
| --- | --- | --- | --- |
| `equalizer` | string[] | [`DefaultEqualizer`](#defaultequalizer) | Selects ordered [playback profiles](#available-equalizer-profiles). `["handset-class-device"]` adds phone-speaker coloration. Only the first 16 entries count; unknown IDs are skipped. `[]` bypasses EQ; a nonempty list with no recognized ID inherits the server preset. |
| `effect` | string | [`DefaultEffect`](#defaulteffect) | Selects a [character effect](#available-effects). `"Telephone"` adds a narrow telephone sound; `"None"` bypasses the effect for this request. |
| `effect_intensity` | float | [`DefaultIntensity`](#defaultintensity) | Controls character-effect strength: `0.0` is off, `1.0` is full strength, and `0.5` gives a milder effect. |
| `environment` | string | [`DefaultEnvironment`](#defaultenvironment) | Selects a [spatial environment](#available-environments). `"LivingRoom"` adds soft reflections; `"None"` bypasses this layer. |
| `environment_intensity` | float | [`DefaultEnvironmentIntensity`](#defaultenvironmentintensity) | Controls room strength: `0.0` is off, `1.0` is full strength, and `0.25` gives subtler reflections. |
| `extend_reverb_tail` | bool | [`ExtendReverbTailOnFinish`](#extendreverbtailonfinish) | [Reverb tail](#reverb-tail-extension) of an active environment. `true` lets reflections decay after speech, potentially lengthening audio; `false` omits the extra tail and may cut off reflections. Does not prolong character effects. |

### Synthesis Parameters

Noise defaults come from the active Piper model's JSON configuration. The other default names link to the corresponding server settings.

| Parameter | Type | If omitted | Purpose and examples |
| --- | --- | --- | --- |
| `samplerate` | int | [`DefaultSampleRate`](#defaultsamplerate) | Output rate in Hz: `24000` produces 24 kHz PCM; `0` restores the normal model/codec rate. Nonzero values are clamped to `8000`–`48000` and adjusted to [supported codec rates](#audio-formats); `null` inherits the server rate. |
| `early_split` | bool | [`EarlySplit`](#text-processing) | Optional first-clause split. `true` can reduce time to first audio but may affect the first sentence's rhythm or intonation; `false` uses normal chunking. Later chunks follow normal rules in either mode. |
| `language` | string | Automatic routing | Forces [pronunciation rules](#cross-language-pronunciation) for a language or eSpeak dialect without changing the selected voice. `"uk"` selects Ukrainian pronunciation, `"fr-be"` selects Belgian French, and `"auto"` restores configured automatic routing. |
| `pitch` | float | [`DefaultPitch`](#defaultpitch) | Controls pitch from `0.5` to `2.0`. For example, `0.9` lowers pitch and `1.1` raises it; `1.0` preserves the original pitch. |
| `volume` | float | [`DefaultVolume`](#defaultvolume) | Controls output gain from `0.0` to `4.0`. `0.0` mutes the output; `1.0` applies no extra volume gain. The server boost and final peak protection still apply. |
| `noise_scale` | float | `inference.noise_scale` | Controls pronunciation and intonation variation from `0.0` to `1.0`. Lower values (for example, `0.5`) reduce variation; `null` uses the model value (`0.667` in the [configured fallback model's JSON](https://huggingface.co/rhasspy/piper-voices/blob/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json)). |
| `noise_w` | float | `inference.noise_w` | Controls phoneme duration and rhythm variation from `0.0` to `1.0`. Lower values (for example, `0.5`) reduce variation; `null` uses the model value (`0.8` in the configured fallback model's JSON). |

### Cloning Parameters

Choose a [loaded voice](#adding-a-voice) other than `"piper_base"` to use these controls. OpenAI clients inherit the [`ClonerSettings`](#fine-tuning-cloning-behavior) and [`DspSettings`](#default-pitch-volume--sample-rate) defaults.

| Parameter | Type | If omitted | Purpose and examples |
| --- | --- | --- | --- |
| `clone_intensity` | float | `CloneIntensity` | Blend of base and target voice fingerprints: `0.0` skips cloning, `0.5` blends halfway, and `1.0` uses the target. Values above `1.0` up to `2.0` may exaggerate its character. |
| `tone_temperature` | float | `ToneTemperature` | Controls OpenVoice variation (`tau`) from `0.1` to `2.0`. If a clone warbles, try a lower value such as `0.5` first; the effect depends on the converter model. |
| `low_pass_q_factor` | float | [`LowPassQFactor`](#lowpassqfactor) | Shapes the cloned voice's [low-pass filter response](#lowpassqfactor) when enabled (range `0.1`–`1.0`). `0.577` attenuates more near the cutoff; `0.707` preserves a flatter passband. |

---

## Real-Time Streaming

Both speech endpoints support progressive HTTP delivery and Server-Sent Events (SSE), so playback can begin before synthesis finishes. Choose a [streamable format](#streaming-settings) such as `opus` or `pcm` and add this field to a speech request.

```json
{
  "stream": true
}
```

For an SSE client, add both fields.

```json
{
  "stream": true,
  "stream_format": "sse"
}
```

`stream` controls **when** audio is delivered, while `stream_format` controls **how** the response is framed. `"audio"` keeps the usual binary or JSON body. `"sse"` sends `speech.audio.delta` events with Base64-encoded audio in `audio` (or `audioContent` for [`b64_json`](#base64-json-response)), followed by `speech.audio.done` (its compatibility usage counters are zero; there is no token accounting). Decode each delta separately and concatenate the decoded bytes in order.

Set `stream` to `false` to generate the complete result before sending it using the chosen framing. See [HTTP Errors](#http-errors) for handling interrupted streams.

> [!NOTE]
> WAV is always buffered to write the final size into its header. SSE can frame a completed WAV, but does not enable progressive WAV delivery.

### Streaming Settings

`StreamSettings` in `appsettings.json` sets the default delivery timing for both speech routes. `mp3`, `opus`, `flac`, `aac`, `pcm`, and `b64_json` can stream progressively.

```json
"StreamSettings": {
  "EnableStreaming": true,
  "FlushAfterEachSentence": true,
  "MinChunkSizeKb": 8
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `EnableStreaming` | `true` | Controls default delivery timing. `false` buffers the audio until synthesis finishes. A request's `stream` takes precedence; WAV always waits for completion. |
| `FlushAfterEachSentence` | `true` | Controls whether encoded data is flushed after each internal chunk, including the first [early split](#text-processing). `false` reduces forced flushes at boundaries, which may delay playback. |
| `MinChunkSizeKb` | `8` | Sets the target encoded audio buffer size in KiB. A smaller target such as `4` can send smaller amounts more often; a larger target can reduce dispatch frequency at the cost of longer buffering. An end-of-chunk flush may send less. For buffered SSE, this also sets the maximum audio payload per delta (before Base64 encoding) after synthesis. `0` uses a minimum-sized buffer. |

---

## Voice Cloning (OpenVoice V2)

### Adding a Voice

1. Place a clean voice sample (`.wav`, preferably 5–15 seconds) that you have permission to use into the `Voices/` folder next to the executable. Create the folder if you do not have it.
2. The filename becomes the voice ID: `John.wav` → `"voice": "John"`. Choose a unique name (voice IDs are case-insensitive); `piper_base` is reserved for the original Piper voice.
3. Start or restart the server with voice cloning enabled. Tsubaki creates a missing `.voice` fingerprint next to the sample.
4. After successful extraction, the voice is available by that name in API requests and appears in the Web Dashboard voice list.

Set the voice ID in an existing request to either speech API:

```json
{
  "voice": "John"
}
```

For the base Piper voice without cloning: `"voice": "piper_base"`.

If `voice` is omitted or the requested cloned voice is unavailable, Tsubaki uses the base voice of the active Piper model. When a cloned voice is selected, Tsubaki first synthesizes speech with the active Piper model and then applies the cloned voice characteristics through OpenVoice V2.

### Managing Saved Voices

Voice files are processed at startup. Stop Tsubaki before editing `Voices/`, then restart it.

- **Keep a cloned voice:** once `John.voice` has been created, the matching `John.wav` can be moved out of the folder. Keep the recording elsewhere if you may need to regenerate the fingerprint later.
- **Update a cloned voice:** supply the new `John.wav` and move the old `John.voice` out of the folder (or delete it). Replacing the recording alone does not invalidate a compatible cached fingerprint.
- **Remove a cloned voice:** move or delete both `John.wav` and `John.voice`, if present. Leaving either file can cause the voice to be loaded again or regenerated.

Changes to [`ReferenceAudioTargetLufs`](#fine-tuning-cloning-behavior) or an outdated fingerprint format trigger regeneration when the matching WAV is available. Without the reference recording, a compatible fingerprint is loaded unchanged. Unreadable or incompatible fingerprints are skipped; if OpenVoice cannot initialize, Piper speech remains available.

### Recommended Sample Quality

- 5–15 seconds of clean speech
- minimal background noise
- no music, no reverb
- no clipping — clipped source audio has already lost waveform detail, and loudness normalization cannot restore it
- **Recommended peak level: around −6 to −3 dBFS** — leave headroom to avoid clipping

### OpenVoice Cloning Models

With voice cloning enabled, Tsubaki downloads missing OpenVoice ONNX model files from HuggingFace at startup.

If you prefer to download them manually:

**[Hinotsuba/OpenVoice-ONNX-v2 on HuggingFace](https://huggingface.co/Hinotsuba/OpenVoice-ONNX-v2)**

Place all three files into the `Cloner/` folder:

| File                | Description                                                                 |
| ------------------- | ---------------------------------------------------------------------------- |
| `tone_extract.onnx` | Extracts a 256-dimensional voice fingerprint from a reference audio sample  |
| `tone_color.onnx`   | Transfers the extracted voice characteristics onto the generated base audio |
| `tone_config.json`  | Hyperparameters and structural configuration for both models                |

These ONNX files are conversions of the **OpenVoice V2** models by MyShell; Tsubaki does not claim authorship of the original models. They are distributed under the **MIT License** and are free for commercial use.

### Fine-Tuning Cloning Behavior

`ClonerSettings` in `appsettings.json` controls voice loading and cloning defaults for both routes. Restart after editing. Override blend and variation per request with [cloning parameters](#cloning-parameters); for CPU tuning, see [Concurrency & CPU Bottlenecks](#concurrency--cpu-bottlenecks).

```json
"ClonerSettings": {
  "EnableCloning": true,
  "ParallelChunks": false,
  "CloneIntensity": 1.0,
  "ToneTemperature": 0.7,
  "ReferenceAudioTargetLufs": -23.0
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `EnableCloning` | `true` | Enables OpenVoice and voice initialization from `Voices/` at startup. `false` runs Piper only, skipping OpenVoice downloads, loading, and fingerprint processing. |
| `ParallelChunks` | `false` | Allows one request to use multiple free [global cloning slots](#resource-management). `true` clones chunks in parallel, potentially shortening total processing of multi-chunk text but delaying first audio or other requests; a single chunk cannot use extra cloning slots. With `false`, each request clones sequentially and cloning slots are capped by synthesis capacity. |
| `CloneIntensity` | `1.0` | Default blend of base and target voice fingerprints: `0.0` skips cloning, `0.5` blends halfway, and `1.0` uses the target. Values above `1.0` up to `2.0` may exaggerate its character. |
| `ToneTemperature` | `0.7` | Controls OpenVoice variation (`tau`, range `0.1`–`2.0`), not emotion. If a clone warbles, try a lower value such as `0.5` first. Higher values can add variation or artifacts depending on the model. |
| `ReferenceAudioTargetLufs` | `-23.0` | Sets the integrated loudness target for user recordings and Piper's base reference before fingerprinting. For example, `-20.0` requests a 3 LU higher reference target than the shipped `-23.0`. Change this to recalibrate reference loudness; doing so rebuilds fingerprints at startup where the WAV is available. For playback loudness instead, see [Cloned Voice Volume](#cloned-voice-volume). |

### Cloned Voice Volume

Before extracting a fingerprint, Tsubaki measures integrated loudness in LUFS and normalizes the recording to `ReferenceAudioTargetLufs`. The shipped target of −23 LUFS follows the EBU R128 broadcast reference. The loudness measurement uses silence gating; the audio itself is not trimmed. Normalization cannot repair clipping.

Normalization gives recordings a common starting level, but microphones, acoustics, dynamics, pitch, and conversion still affect timbre and loudness.

If the cloned voice is still too quiet, adjust `DefaultVolume` or `VolumeBoosterDb` in [`DspSettings`](#default-pitch-volume--sample-rate), or add these fields to a speech request at `/tsbk/audio/speech` to adjust one utterance:

```json
{
  "voice": "John",
  "volume": 2.0
}
```

Output volume is adjusted after effects and output resampling, with final peak protection before encoding. The cloning model itself always works from the natural, un-boosted waveform.

---

## Piper Voice Models

### Finding Voice Models

The Piper voice collection is available on HuggingFace:

**[rhasspy/piper-voices on HuggingFace](https://huggingface.co/rhasspy/piper-voices/tree/main)**

Voices are organized by language folder (`en`, `de`, `fr`, `uk`, etc.), then by locale, voice, and quality.

### What to Download

For each voice you need to download exactly **2 files**:

| File          | Extension    | Description                                  |
| ------------- | ------------ | ---------------------------------------------- |
| Model weights | `.onnx`      | The neural network — this is the large file    |
| Model config  | `.onnx.json` | Metadata: sample rate, phonemes, speaker IDs  |

> [!IMPORTANT]
> Tsubaki supports eSpeak-based Piper models (`"phoneme_type": "espeak"`). An incompatible phonemizer type is reported and rejected at startup before model session initialization.

#### How to Download a Voice

1. Browse to your language folder, e.g. [`/en`](https://huggingface.co/rhasspy/piper-voices/tree/main/en)
2. Open a voice and quality folder, for example [`en_US/lessac/medium/`](https://huggingface.co/rhasspy/piper-voices/tree/main/en/en_US/lessac/medium).
3. Download both files: `en_US-lessac-medium.onnx` and `en_US-lessac-medium.onnx.json`
4. Place both files into the `Model/` folder next to the executable. Keep only the intended pair there or [select exact file paths](#option-c--exact-file-paths-advanced) to choose between several models.

### Available Quality Tiers

Quality tiers, file sizes, and native sample rates vary by voice. A higher tier need not mean a larger file or better results for every use.

| Quality | When to choose it |
| --- | --- |
| `x_low` | Prioritize a lightweight model where one is offered. |
| `low` | Try for basic speech on limited hardware. |
| `medium` | A good starting point for general speech and voice cloning. |
| `high` | Try for higher-fidelity speech if the voice provides this tier. |

Check the model's actual file size and listen to its samples before downloading. For example, both the [low](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/lessac/low/en_US-lessac-low.onnx) and [medium](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/lessac/medium/en_US-lessac-medium.onnx) Lessac weights are about 63 MB each.

> [!TIP]
> For voice cloning, prefer a **22,050 Hz model**. Sample rate depends on the specific voice, not only its quality tier. The [configured fallback `hfc_female/medium` model](https://huggingface.co/rhasspy/piper-voices/blob/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json) is 22,050 Hz. Check the voice model card or `.onnx.json` before choosing a model. At lower sample rates, cloning may produce more audible artifacts.

---

## Installation & Model Management

### Adding a Piper Model

Tsubaki loads one Piper model and its JSON configuration at startup. Choose a folder or select the files by path in `appsettings.json`, then restart Tsubaki.

```json
"ModelSettings": {
  "ModelDirectory": "Model",
  "ExactModelFilePath": "",
  "ExactConfigFilePath": "",
  "FallbackModelUrl": "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx",
  "FallbackConfigUrl": "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json",
  "AutoDownloadFallbackModel": false,
  "DownloadTimeoutSeconds": 180,
  "Speaker": ""
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `ModelDirectory` | `"Model"` | Directory searched for Piper model and JSON files, e.g. `"Models/Piper"` ([alternative directory](#option-b--change-directory)). Relative paths start at the executable directory. |
| `ExactModelFilePath` | `""` | Exact ONNX file, e.g. `"Models/Piper/en_US-lessac-medium.onnx"` ([Lessac pair](#option-c--exact-file-paths-advanced)). Both exact paths must be nonempty; otherwise directory discovery is used. |
| `ExactConfigFilePath` | `""` | Selects the matching JSON for `ExactModelFilePath`, for example `"Models/Piper/en_US-lessac-medium.onnx.json"`. Both exact files must exist. |
| `FallbackModelUrl` | [`hfc_female` ONNX](https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx) | Sets the direct download URL for the [fallback model](#fallback-model-settings). Both URLs must point to matching files when selecting another compatible eSpeak Piper voice. |
| `FallbackConfigUrl` | [`hfc_female` JSON](https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json) | Sets the direct download URL for the fallback model's matching JSON. Both URLs are required for downloads; an empty value (`""`) for either disables fallback downloads. |
| `AutoDownloadFallbackModel` | `false` | Controls unattended fallback downloads. `true` downloads missing files automatically; `false` prompts during interactive launches. Docker enables it. |
| `DownloadTimeoutSeconds` | `180` | Sets the timeout in seconds for download response headers or body inactivity for Piper fallback and OpenVoice files. A longer timeout such as `300` allows more time on a slow connection; `0` or less disables it. |
| `Speaker` | `""` | Selects one speaker in a multi-speaker Piper model. The value is a key from the loaded model's `speaker_id_map`, not the numeric ID. For example, a map entry `"3922": 0` corresponds to `"Speaker": "3922"`. Empty or invalid values select a valid `default_speaker_id`, then the lowest valid mapped ID, then `0`. Single-speaker models ignore it. |

#### Option A — Out of the Box (Recommended)

Place your model files in `Model/` next to the executable. Directory discovery picks the first ONNX file it finds and looks for `voice.onnx.json`, then `voice.json`. As a last resort it uses the first JSON file and logs a warning. Keep the intended pair together or use exact paths to select a specific pair.

#### Option B — Change Directory

To store models elsewhere, create `Models/Piper/` next to the executable, move your matching model and JSON files there, and merge these keys into the existing `ModelSettings` block. The relative path works on Windows and Linux.

```json
"ModelSettings": {
  "ModelDirectory": "Models/Piper",
  "ExactModelFilePath": "",
  "ExactConfigFilePath": ""
}
```

You can also use an existing absolute directory: on Windows, `"D:\\AI_Models\\Piper"` in JSON; on Linux, for example, `"/home/alex/piper"` if that is where your files actually live. These are examples, not required or default paths. Tsubaki can create a missing model directory at startup, but you still need to place a matching model pair there. Keep the other model settings unchanged.

#### Option C — Exact File Paths (Advanced)

If you downloaded the Lessac pair above and placed it in `Models/Piper/` next to the executable, select it explicitly with these keys. Both files must exist and belong to the same model. When both paths are nonempty, Tsubaki uses them instead of directory discovery. Missing files, unreadable configurations, or failed model initialization trigger fallback rather than scanning for another primary model. An explicitly unsupported phonemizer type is rejected at startup.

```json
"ModelSettings": {
  "ExactModelFilePath": "Models/Piper/en_US-lessac-medium.onnx",
  "ExactConfigFilePath": "Models/Piper/en_US-lessac-medium.onnx.json"
}
```

Exact paths can also point to different folders or custom filenames. Relative exact paths are resolved from the executable directory in a single-file release, or from the working directory when running a regular build. For absolute Windows paths in JSON, use double backslashes (`\\`).

### Fallback Model Settings

Tsubaki tries the [fallback pair in `ModelSettings`](#adding-a-piper-model) if the primary pair is missing, cannot be read, or fails to initialize. An existing pair under `ModelDirectory/Fallback/` is reused, and missing files can be downloaded individually. Changing a URL does not replace a cached file. Move both cached files out of this directory to fetch a new matching pair. With redirected input, automatic downloading must be enabled before missing files can be fetched.

The fallback pair must also use a [compatible Piper model](#what-to-download). If no model can be initialized, the server can run in a [degraded state](#health-and-readiness); an unsupported phonemizer type stops startup.

---

## Server-Side DSP Defaults

Set sound defaults for all clients in `appsettings.json`: [`EffectsSettings`](#default-equalizer-effects--environments) for effects and rooms, [`DspSettings`](#default-pitch-volume--sample-rate) for pitch, volume, and sample rate, and [`ClonerSettings`](#fine-tuning-cloning-behavior) for cloning. Standard OpenAI clients inherit these defaults; Tsubaki requests can override supported settings.

### Default Equalizer, Effects & Environments

Both routes inherit unspecified sound settings from `EffectsSettings`. Processing is enabled by default, with no effect, equalizer, or environment selected. Restart after editing; see [DSP Effect Parameters](#dsp-effect-parameters) for request overrides.

```json
"EffectsSettings": {
  "EnableGlobalEffects": true,
  "DefaultEqualizer": [],
  "DefaultEffect": "None",
  "DefaultIntensity": 1.0,
  "DefaultEnvironment": "None",
  "DefaultEnvironmentIntensity": 0.25,
  "ExtendReverbTailOnFinish": true,
  "ReverbTailSilenceFloor": 0.005
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `EnableGlobalEffects` | `true` | Controls all three sound layers (equalizer, character effect, environment) and their reverb tails. `false` bypasses them for every client, even when a request asks for effects. Pitch, gain, volume, resampling, and low-pass filtering still work. |
| <a name="defaultequalizer"></a>`DefaultEqualizer` | `[]` | Sets ordered [playback profiles](#available-equalizer-profiles) for requests without an EQ override. `["handset-class-device"]` adds phone-speaker coloration; `["telephony-class-application"]` limits bandwidth to a telephone-line range. Only the first 16 entries count; unknown IDs are skipped. `[]` or `null` disables the server preset.<br>A request list with a recognized ID replaces the preset; a nonempty list with none inherits it. `[]` bypasses it (the dashboard sends `[]` when no profiles are selected). |
| <a name="defaulteffect"></a>`DefaultEffect` | `"None"` | Default [character effect](#available-effects). With global effects enabled, `"Telephone"` adds telephone coloration to all speech unless a Tsubaki request overrides it. `"LoFiTape"` adds cassette coloration and can simulate playback in a room with the handset profile and `"LivingRoom"`. `"None"` disables only the default character effect. |
| <a name="defaultintensity"></a>`DefaultIntensity` | `1.0` | Default character-effect strength: `0.0` off, `1.0` full. An active `"Telephone"` effect is less pronounced at `0.8` than at `1.0`. Has no effect without a selected effect. |
| <a name="defaultenvironment"></a>`DefaultEnvironment` | `"None"` | Default [spatial environment](#available-environments) for requests without an override. With global effects enabled, `"LivingRoom"` adds soft reflections and `"ConcreteHall"` longer reverb. `"None"` disables only the default environment. |
| <a name="defaultenvironmentintensity"></a>`DefaultEnvironmentIntensity` | `0.25` | Default room strength: `0.0` off, `1.0` full. With an environment selected, `0.1` gives subtler reflections than `0.25`. Has no effect without a selected environment. |
| <a name="extendreverbtailonfinish"></a>`ExtendReverbTailOnFinish` | `true` | Default [reverb tail extension](#reverb-tail-extension). `true` lets spatial reflections decay after speech, potentially lengthening audio; `false` omits the extra tail and may cut off reflections. Override per request with `extend_reverb_tail`. |
| `ReverbTailSilenceFloor` | `0.005` | Sets the linear peak amplitude threshold below which the spatial tail can end (`0.0`–`1.0`, server only). The default is about −46 dBFS. A higher value such as `0.01` can end the fade sooner; a lower value such as `0.001` lets quieter reflections continue. `0.0` allows the tail to run to the environment's time limit. |

#### Reverb Tail Extension

An enabled spatial tail ends after the peak stays below `ReverbTailSilenceFloor` for the required quiet interval, or at the environment's time limit. The peak is measured after EQ and gain scaling, before final peak protection. Duration depends on the environment, intensity, signal level, and silence floor; `Hangar` and `Cathedral` can noticeably lengthen audio.

For continuous speech, sending the complete turn as one request preserves spatial state across internal chunks, with any enabled tail extended only once, at the request's end. Separate requests have independent state, so each tail can increase total playback duration when clips are played in sequence. Tail extension changes neither sentence pauses nor character effects such as `Telephone` or `LoFiTape`.

> [!TIP]
> If a shorter result is preferred while retaining a natural fade, lower environment intensity or a shorter-decay environment such as `LivingRoom` can help.

---

### Default Pitch, Volume & Sample Rate

`DspSettings` in `appsettings.json` sets pitch, loudness, and output rate for both routes. Restart after editing. OpenAI clients inherit these values; [Tsubaki requests](#synthesis-parameters) can override supported fields. The low-pass filter applies only to clones. Volume and boost follow effects, EQ, and resampling, with peak protection before encoding. [Server Status](#server-status) reports the boost and combined default gain.

```json
"DspSettings": {
  "DefaultSampleRate": 0,
  "EnableLowPassFilter": true,
  "LowPassCutoffFrequency": 11000.0,
  "LowPassQFactor": 0.577,
  "DefaultPitch": 1.0,
  "DefaultVolume": 1.0,
  "VolumeBoosterDb": 8.0
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| <a name="defaultsamplerate"></a>`DefaultSampleRate` | `0` | Sets the default output sample rate in Hz. For example, `24000` suits a client expecting 24 kHz PCM; `0` retains the normal model/codec rate. Nonzero values are clamped to `8000`–`48000` and adjusted to [supported codec rates](#audio-formats). A Tsubaki request with `"samplerate": 0` restores the normal rate for that request. |
| `EnableLowPassFilter` | `true` | Controls the filter used to reduce high-frequency artifacts from cloning. `false` leaves the cloned voice without this filter. |
| `LowPassCutoffFrequency` | `11000.0` | Low-pass cutoff in Hz for cloned speech; must be positive. A lower value such as `7500` can reduce high-frequency noise but also soften the voice. |
| <a name="lowpassqfactor"></a>`LowPassQFactor` | `0.577` | Shapes the cutoff response of the low-pass filter. `0.577` (Bessel) gives a smooth response without a resonant peak; `0.707` (Butterworth) keeps more energy below the cutoff and has a sharper transition near it, which may leave more high-frequency artifacts audible. The difference is often subtle; compare the same voice and utterance with both settings when fine-tuning metallic high-frequency noise. Range `0.1`–`1.0`. Request field `low_pass_q_factor`. |
| <a name="defaultpitch"></a>`DefaultPitch` | `1.0` | Sets the default pitch multiplier. For example, `0.9` lowers pitch slightly; `1.0` preserves the original pitch. The limits `0.5` and `2.0` shift the voice down and up one octave. Request field `pitch`. |
| <a name="defaultvolume"></a>`DefaultVolume` | `1.0` | Sets the default output volume multiplier, independently of `VolumeBoosterDb`. `1.0` applies no extra volume gain; `0.0` mutes, `0.5` gives about −6 dB, `2.0` about +6 dB, and `4.0` about +12 dB before the fixed boost and peak protection. Request field `volume`. |
| <a name="volumeboosterdb"></a>`VolumeBoosterDb` | `8.0` | Sets baseline output gain in dB, including requests with their own `volume`. The shipped `8.0` compensates for quiet output; `0` disables this correction. Server only; use it for engine-wide calibration and `volume` for per-request loudness. |

---

### Audio & DSP

#### Available Effects

Select one value in [`EffectsSettings.DefaultEffect`](#default-equalizer-effects--environments) for the server or in the [`effect`](#dsp-effect-parameters) field of a `/tsbk/audio/speech` request.

| Value | Description |
| --- | --- |
| `None` | No character effect; other enabled processing still applies. |
| `Telephone` | Narrow, vintage telephone sound with light grit and line noise. |
| `Overdrive` | Warm saturation that adds a rough, driven edge to the voice. |
| `Bitcrusher` | Progressively rougher digital sound with reduced detail and metallic artifacts. |
| `RingModulator` | Pulsing tremolo at moderate strength, becoming a metallic Dalek-style voice. |
| `Harmonizer` | Three-voice harmony that adds a fuller, chord-like sound. |
| `Robot` | Synthetic, robotic speech with a regular electronic pulse. |
| `Flanger` | A sweeping, hollow or jet-like sound from a moving short delay. |
| `Chorus` | A fuller ensemble sound, as if several voices were speaking together. |
| `DecoderGlitch` | Intermittent stutters and repeated fragments, like damaged digital playback. |
| `TacticalRadio` | Rough, compressed two-way radio sound with a sharp, barking character. |
| `LoFiTape` | Cassette warmth, pitch wobble and hiss; stronger settings suggest a worn tape. |
| `FmRadio` | Voice-radio coloration with focused mids and a softened high end. |
| `G711MuLaw` | G.711 mu-law telephone sound with narrow bandwidth and digital coloration. |
| `G711ALaw` | G.711 A-law telephone sound with a slightly different digital texture. |

Lower intensity brings the voice closer to its original sound; higher intensity makes the chosen character more pronounced. Each effect develops differently: cassette wear grows, while decoder glitches become more frequent and longer.

#### Available Environments

Select one value in [`EffectsSettings.DefaultEnvironment`](#default-equalizer-effects--environments) for the server or in the [`environment`](#dsp-effect-parameters) field of a `/tsbk/audio/speech` request.

| Value | Description |
| --- | --- |
| `None` | No spatial effect. |
| `Room` | Small room with short, clear reflections. |
| `LivingRoom` | Furnished room with short, soft reflections and a warm, muted sound. |
| `Bathroom` | Small tiled room with bright, close reflections. |
| `Stage` | Wooden performance hall with warm, delayed reflections. |
| `ConcreteHall` | Large hall with long, dense reverberation. |
| `Hangar` | Vast empty enclosure with a long, dark, booming tail. |
| `Cathedral` | Vast domed interior with distant reflections and lingering reverberation. |
| `Stadium` | Large empty stadium with distant reflections and a sustained low-end tail. |
| `Dungeon` | Compact stone chamber with close, dense reflections. |
| `Tunnel` | Enclosed tunnel with delayed, hollow reflections. |
| `Cave` | Rocky cavern with broad reflections and a long, resonant tail. |
| `SewerPipe` | Hollow sewer pipe with strong, close reflections and a dark tail. |
| `Alley` | Narrow outdoor passage with scattered, clear reflections. |
| `Forest` | Scattered, softened outdoor echoes with distinct delayed returns. |
| `Canyon` | Distant canyon echoes with a broader, lingering decay. |
| `SwimmingPool` | Indoor pool with bright, ringing reflections above the water. |
| `Underwater` | Muffled voice with wavering, watery reflections. |
| `DeepWater` | Deeply muffled underwater sound with darkened reflections. |
| `Muffled` | Muted voice as if heard through a wall or earplugs, without echoes. |
| `InnerVoice` | Close, dark inner monologue with a soft, subtle tail. |
| `Reverb` | Dense, neutral reverberation without a specific location. |
| `Echo` | Regularly spaced repeats that become quieter and darker. |
| `DualEcho` | Two distinct echoes followed by a fading, repeating pattern. |

#### Available Equalizer Profiles

Supply a list of these IDs in [`EffectsSettings.DefaultEqualizer`](#default-equalizer-effects--environments) for the server or in the [`equalizer`](#dsp-effect-parameters) field of a `/tsbk/audio/speech` request.

Tsubaki applies profiles in order after cloning, character effects, and spatial processing, including reverb tails. Repeating an ID applies that profile again. Only the first 16 entries count, including unknown IDs and `null` entries. Final gain and output resampling follow equalization.

| Profile ID | Playback device | Filter settings |
| --- | --- | --- |
| `wearable-class-device` | Wearable speaker | HP 350 Hz; LP 5 kHz; 2.5 kHz +3 dB |
| `handset-class-device` | Phone speaker | HP 180 Hz; LP 8 kHz; 400 Hz -2 dB; 1.5 kHz +3 dB |
| `headphone-class-device` | Headphones | HP 40 Hz; LP 18 kHz; 120 Hz +1.5 dB; 4.5 kHz +1.5 dB |
| `small-bluetooth-speaker-class-device` | Small Bluetooth speaker | HP 120 Hz; LP 10 kHz; 250 Hz +3 dB; 800 Hz -2 dB |
| `medium-bluetooth-speaker-class-device` | Medium Bluetooth speaker | HP 70 Hz; LP 14 kHz; 180 Hz +2 dB; 4 kHz +1 dB |
| `large-home-entertainment-class-device` | Home entertainment system | HP 30 Hz; LP 20 kHz; 100 Hz +2 dB; 900 Hz -1.5 dB; 6 kHz +2 dB |
| `large-automotive-class-device` | Car speakers | HP 90 Hz; LP 12 kHz; 180 Hz +3 dB; 3 kHz -2 dB |
| `telephony-class-application` | Telephone line | HP 300 Hz; LP 3.4 kHz; 1 kHz +3 dB |

HP/LP are high-pass/low-pass cutoff frequencies; the other values are tonal-band centers and gain. Settings adapt to the available frequency range of the audio.

These IDs match Google's public audio-profile names; the filters are Tsubaki's own device approximations. Usually select one profile. Use `GET /tsbk/audio/equalizers` to list the IDs available on a running server.

---

## API Endpoints

Paths are relative to the server URL (`http://localhost:5045` by default).

**OpenAI-compatible routes**

| Method | Endpoint          | Description                     |
| ------ | ----------------- | -------------------------------- |
| `POST` | `/v1/audio/speech` | Synthesize speech using the [OpenAI request format](#standard-request) |
| `GET`  | `/v1/models`       | OpenAI-compatible model listing  |
| `GET`  | `/v1/models/{id}`  | OpenAI-compatible model by ID    |
| `GET`  | `/v1/health`       | [Liveness, version, and synthesis readiness](#health-and-readiness) |

**Tsubaki routes**

| Method | Endpoint                   | Description                                        |
| ------ | -------------------------- | --------------------------------------------------- |
| `POST` | `/tsbk/audio/speech`       | Synthesize speech with [per-request DSP, language, and cloning options](#full-request-example) |
| `POST` | `/tsbk/audio/phonemize`    | [Adapt text pronunciation](#phonemize-text) to the active model's phoneme inventory |
| `GET`  | `/tsbk/audio/voices`       | List available voices                               |
| `GET`  | `/tsbk/audio/equalizers`   | List available playback-profile IDs                 |
| `GET`  | `/tsbk/audio/effects`      | List available DSP effects                          |
| `GET`  | `/tsbk/audio/environments` | List available acoustic environments                |
| `GET`  | `/tsbk/server/status`      | [Version, initialized capabilities, and current defaults](#server-status) |
| `GET`  | `/health`                  | [Liveness, version, and synthesis readiness](#health-and-readiness) |

### Server Status

After startup, open [`GET /tsbk/server/status`](http://localhost:5045/tsbk/server/status) to see which settings took effect and which features are ready.

| Field | Meaning |
| --- | --- |
| `service`<br>`version` | Engine name and compiled version. Health and status use the version declared in `ONNX_Runner.csproj`. |
| `status`<br>`synthesisReady` | `ready` / `true` when the base Piper and phonemizer pipeline is initialized; otherwise `degraded` / `false`. A degraded process can answer HTTP requests but cannot synthesize. |
| `model.baseVoiceDialect`<br>`model.sampleRateHz` | The Piper voice's eSpeak dialect and native rate. `model` is `null` when no model is loaded. |
| `voiceCloning.enabled`<br>`voiceCloning.available` | Requested configuration versus an initialized cloning pipeline with its base fingerprint. Use `available` when deciding whether to offer cloning. |
| `voiceCloning.parallelChunks`<br>`voiceCloning.defaults` | Parallel chunk setting, default `cloneIntensity` and `toneTemperature`. |
| `availableVoices` | Voices loaded and usable at startup. Empty without a synthesis pipeline; only `piper_base` when cloning is unavailable. `/tsbk/audio/voices` uses the same list. Adding a fingerprint requires a restart. |
| `language.autoDetectEnabled`<br>`language.detectionMode` | Configured routing switch and actual mode: `lingua`, `model_script`, `disabled`, or `unavailable`. `model_script` means automatic script routing without statistical comparison. |
| `language.supportedLanguages`<br>`language.detectionLanguages` | Configured extra candidates versus distinct recognized runtime candidates, including the model language. Aliases and dialect duplicates count once. Script fallbacks can still handle scripts outside this candidate list. |
| `language.tuning` | The nine effective detector tuning values, using camelCase field names. Their effects are explained under [Language Detection Configuration](#language-detection-configuration). |
| `chunking` | Effective `earlySplit`, `maxChunkLength`, and `sentencePauseSeconds` defaults. |
| `dsp.defaultSampleRate` | Configured output sample rate in Hz; `0` keeps the normal model/codec rate. See [Audio Formats](#audio-formats) for interpreting the response sample-rate header. |
| `dsp.defaultPitch`<br>`dsp.defaultVolume` | Pitch and volume multipliers inherited by OpenAI-compatible clients. |
| `dsp.lowPassFilterEnabled`<br>`dsp.lowPassCutoffHz`<br>`dsp.lowPassQFactor` | Filter settings for cloned speech. |
| `dsp.volumeBoosterDb`<br>`dsp.defaultTotalGainDb` | Configured gain boost and combined default gain in dB; the latter is `null` when default volume is muted. |
| `effects.defaultEqualizer` | Configured server-default profile array. `[]` or `null` disables the default equalizer. |
| `effects.enabled` | Master switch for equalizer profiles, character and spatial effects. |
| `effects.defaultEffect`<br>`effects.defaultIntensity` | Character effect and strength. Check these and `effects.enabled` after changing the default sound. |
| `effects.defaultEnvironment`<br>`effects.defaultEnvironmentIntensity`<br>`effects.extendReverbTailOnFinish` | Room, strength, and whether echoes fade after speech ends. |
| `effects.available`<br>`effects.availableEnvironments`<br>`effects.availableEqualizerProfiles` | Effect names, environments, and playback profile IDs recognized by this build. |
| `streaming`<br>`formats` | Streaming defaults and currently available output formats. WAV remains buffered. |
| `limits.maxTextLength`<br>`limits.rateLimit` | Input length setting (`null` for the shipped `0`) and [per-IP quota](#per-ip-rate-limits). The server-wide waiting limits are in [`HardwareSettings`](#resource-management). |

### Health and Readiness

Both `GET /health` and `GET /v1/health` return HTTP `200` with `status: "ok"` while the process responds, even when no model is loaded. Check `synthesisReady` before sending speech requests. The response also includes `service`, `version`, and a UTC `timestamp`.

### HTTP Errors

Check the HTTP status before reading the response as audio or phonemes. The main API error responses are:

| Status | Cause and resolution |
| --- | --- |
| `400 Bad Request` | Invalid JSON, invalid request body, or missing or empty input (including after text truncation). Correct the request and try again. |
| `404 Not Found` | Unknown endpoint or model ID. Use `GET /v1/models/tts-1` to look up the supported model. |
| `415 Unsupported Media Type` | Incorrect or missing JSON content type on a POST request. Send `Content-Type: application/json`. |
| `429 Too Many Requests` | The [per-IP rate limit](#per-ip-rate-limits) has been exceeded and its queue is full, or a [server-wide request queue](#resource-management) is full. Wait before retrying. |
| `500 Internal Server Error` | The synthesis model is not loaded or processing has failed. Check [readiness](#health-and-readiness) and the server log. |
| `503 Service Unavailable` | The requested MP3 or `b64_json` format requires LAME, which is unavailable. Use another [audio format](#audio-formats) or install LAME. |

Error bodies are not uniform: request validation can return JSON with an `error` field, processing failures can return `application/problem+json`, and queue rejections may have an empty body.

> [!IMPORTANT]
> An HTTP `200` response does not guarantee that a progressive speech stream will finish. If synthesis fails after the response starts, the server interrupts the connection instead of changing the HTTP status. Treat interrupted delivery as incomplete audio. For SSE, also require the `speech.audio.done` event before accepting the response as complete.

### Swagger UI

With the server running in the Development environment, open [Swagger UI](http://localhost:5045/swagger) to inspect the request schema, including pitch, volume, noise scales, and clone intensity. The OpenAPI document is at [`/openapi/v1.json`](http://localhost:5045/openapi/v1.json).

---

## Server Configuration (appsettings.json)

Edit `appsettings.json` next to the executable and restart Tsubaki. The index follows config-file order. **Default** shows the shipped value; settings omitted from the server configuration use the same built-in defaults unless noted otherwise.

> [!IMPORTANT]
> JSON examples are blocks inside the existing file; keep the other settings intact. Use the documented ranges: invalid configured values can prevent startup, and the startup log identifies the invalid setting.

| Configuration block | What it controls |
| --- | --- |
| [`Kestrel`](#listening-address) | Network address, port, and HTTP transport scheduling |
| [`StartupSettings`](#dashboard-startup) | Whether the dashboard opens automatically |
| [`ModelSettings`](#adding-a-piper-model) | Piper files, speaker selection, fallback model, and download timeout |
| [`CorsSettings`](#browser-origins) | Websites allowed to call the server from a browser |
| [`ApiSettings`](#api-settings) | Default audio format and maximum input length |
| [`PhonemizerSettings`](#language-detection-configuration) | Pronunciation languages, emoji reading, and detection thresholds |
| [`ChunkerSettings`](#text-processing) | Long sentences, early audio, and pauses |
| [`HardwareSettings`](#resource-management) | Device selection, active slots, and queues shared by all clients |
| [`OnnxSettings`](#onnx-runtime-optimization) | Inference threads and memory on CPU and GPU |
| [`DspSettings`](#default-pitch-volume--sample-rate) | Pitch, volume, gain, output rate, and filtering |
| [`StreamSettings`](#streaming-settings) | Progressive delivery and buffer size |
| [`EffectsSettings`](#default-equalizer-effects--environments) | Voice effects, playback profiles, rooms, and final echoes |
| [`ClonerSettings`](#fine-tuning-cloning-behavior) | Cloning strength, parallel processing, and reference loudness |
| [`RateLimitSettings`](#per-ip-rate-limits) | Request quotas and waiting per IP address |

---

### Network & Access

> [!WARNING]
> Tsubaki does not authenticate clients. For public deployments, restrict access with a reverse proxy or firewall, and use authentication and network-level abuse protection as appropriate.

#### Listening Address

Use `Kestrel` to configure the listening address, port, and HTTP transport scheduling. The shipped address allows local-network clients to connect; use the loopback alternative below for local-only access.

```json
"Kestrel": {
  "UnsafePreferInlineScheduling": true,
  "SocketInlineCompletions": true,
  "Endpoints": {
    "Http": {
      "Url": "http://+:5045"
    }
  }
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `UnsafePreferInlineScheduling` | `true` | Allows Kestrel to execute transport and application continuations on I/O threads instead of dispatching them to the thread pool. |
| `SocketInlineCompletions` | `true` | Allows .NET socket continuations to execute directly on the socket event thread. In .NET 10, this setting applies to Unix socket I/O. |
| `Endpoints.Http.Url` | `"http://+:5045"` | Sets the listening address and port. `"http://+:5045"` listens on every interface; `"http://127.0.0.1:5045"` restricts access to this machine. A change of port also requires updating client URLs. |

> [!NOTE]
> **Advanced transport scheduling:** These are server-wide startup options, normally disabled in ASP.NET Core/.NET. Tsubaki enables both to reduce HTTP response delays under concurrent workloads. Microsoft [recommends using them together](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.server.kestrel.transport.sockets.sockettransportoptions.unsafepreferinlinescheduling?view=aspnetcore-10.0). Change them as a pair and test with your actual workload: running application code on I/O threads can also reduce performance. These options do not reserve HTTP threads or replace [slots and queues](#resource-management).
>
> To restore standard scheduling, set both to `false` in `appsettings.json` and restart Tsubaki. If neither option is configured, the framework defaults apply. `SocketInlineCompletions` maps to the [runtime environment variable](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/networking#socket-inline-completions) `DOTNET_SYSTEM_NET_SOCKETS_INLINE_COMPLETIONS` (`1` enabled, `0` disabled). An externally supplied value takes precedence, so leave it unset or set it to `0` when disabling both.

#### Dashboard Startup

`StartupSettings` controls whether Tsubaki opens a browser after warm-up. The dashboard is also available at `http://localhost:5045` with the shipped listening address.

```json
"StartupSettings": {
  "OpenBrowserOnStart": true
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `OpenBrowserOnStart` | `true` | Opens the dashboard automatically after startup. `false` is useful for unattended services: open it manually. Linux skips opening without a graphical session. Docker sets `false`. |

#### Browser Origins

`CorsSettings` controls cross-origin calls from browsers. Direct HTTP clients can still reach an exposed server regardless of CORS. Use the [listening address](#listening-address) to restrict the server to this machine.

```json
"CorsSettings": {
  "AllowAnyOrigin": true,
  "AllowedOrigins": [
    "http://localhost:3000", "http://127.0.0.1:3000",
    "http://localhost:8000", "http://127.0.0.1:8000",
    "http://localhost:5001", "http://127.0.0.1:5001",
    "http://localhost:11434", "http://127.0.0.1:11434",
    "http://localhost:7860", "http://127.0.0.1:7860",
    "http://localhost:1234", "http://127.0.0.1:1234",
    "http://localhost:8080", "http://127.0.0.1:8080",
    "http://localhost:3001", "http://127.0.0.1:3001",
    "http://localhost:3210", "http://127.0.0.1:3210",
    "http://localhost:1337", "http://127.0.0.1:1337",
    "http://localhost:5173", "http://127.0.0.1:5173",
    "https://hoppscotch.io",
    "https://chat.openai.com"
  ]
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `AllowAnyOrigin` | `true` | Controls whether any browser origin may access the server. `false` restricts cross-origin browser access to `AllowedOrigins`. |
| `AllowedOrigins` | List in the example | Lists permitted browser origins when `AllowAnyOrigin` is `false`. For example, `["http://localhost:3000"]` permits one frontend with that exact scheme, hostname, and port. An explicit `[]` permits no cross-origin browser requests in this mode. |

### API Settings

Use `ApiSettings` to choose a format for clients that omit `response_format` and to limit the total text in a request. For shorter pieces of audio without losing text, change [`MaxChunkLength`](#text-processing) instead.

```json
"ApiSettings": {
  "DefaultResponseFormat": "mp3",
  "MaxTextLength": 0
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `DefaultResponseFormat` | `"mp3"` | Default for missing or unrecognized `response_format`. `"wav"` selects buffered audio without LAME; `"opus"` selects streamable Opus. Invalid or unavailable defaults fall back to WAV at startup. Explicit [supported formats](#audio-formats) take precedence; `mp3` or `b64_json` without LAME returns HTTP `503`. Clients can retry with another available format. |
| `MaxTextLength` | `0` | Total input limit for synthesis and phonemization in Unicode text elements (graphemes). `2000` truncates after at most 2,000 graphemes without breaking combined emoji. `0` or less disables the limit (suitable for trusted personal use). |

---

### Phonemizer & Language Settings

For language selection, inline IPA, and extraction examples, see [Cross-Language Pronunciation](#cross-language-pronunciation).

#### Language Detection Configuration

Use `PhonemizerSettings` in `appsettings.json` to choose the languages Tsubaki should expect and whether to read emoji aloud. Start with the first three keys. The remaining nine tune statistical detection and have no effect when Lingua is inactive.

```json
"PhonemizerSettings": {
  "SupportedLanguages": ["en", "es", "fr"],
  "UseLanguageDetector": true,
  "ReadEmojis": true,
  "LocalWinnerProbabilityFloor": 0.50,
  "LocalWinnerMarginFloor": 0.08,
  "ReliabilityProbabilityThreshold": 0.50,
  "MaxBonusMultiplier": 0.60,
  "BonusMinLetterCount": 8,
  "BonusMaxLetterCount": 32,
  "ForeignValidationMaxLetters": 5,
  "MixedLanguageOverrideThreshold": 0.85,
  "MinSentenceLengthForOverride": 20
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `SupportedLanguages` | `["en", "es", "fr"]` | Sets extra candidate languages for statistical detection; the model language is included when supported. For an English model reading English and Ukrainian, `["uk"]` adds only Ukrainian to the model language. A shorter candidate list can reduce ambiguity. Set `[]` with detection enabled for lightweight routing by script and letter hints without loading Lingua language models. |
| `UseLanguageDetector` | `true` | Controls automatic language routing. With at least two distinct recognized languages, it uses Lingua; otherwise it uses model-language and script rules. `false` disables both statistical and automatic script routing; the model language is used unless a Tsubaki request supplies `language`. |
| `ReadEmojis` | `true` | Controls whether supported emoji names are spoken in the model's language and dialect. `false` skips emoji even inside technical text. |

Use base codes such as `"en"`, `"uk"`, and `"fr"` or eSpeak dialects such as `"en-us"` and `"fr-be"`. Only languages supported by both eSpeak NG and Lingua are counted, with aliases and duplicates counted once. With detection enabled but no Lingua, compatible scripts use the model language and other scripts use letter hints and script defaults. In both automatic modes, Han routes to Mandarin and Hiragana/Katakana to Japanese.

<details>
<summary><strong>Advanced: How language detection works and how to tune it</strong></summary>

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `LocalWinnerProbabilityFloor` | `0.50` | Sets the minimum raw winner confidence (`>=`). Raising the floor to `0.65`, for example, requires stronger independent local evidence. |
| `LocalWinnerMarginFloor` | `0.08` | Sets the minimum raw winner confidence minus runner-up confidence (`>=`). A higher floor such as `0.15` rejects closer contests. |
| `ReliabilityProbabilityThreshold` | `0.50` | Sets the confidence gate for an ambiguous winner to supply neighboring technical context (raw confidence must be strictly greater than this value). A higher threshold such as `0.65` requires stronger evidence for inheritance; it does not change the selected prose language. |
| `MaxBonusMultiplier` | `0.60` | Sets the maximum model-language score bonus: `0.60` means up to ×1.6. A lower bonus such as `0.30` weakens the preference, allowing more foreign switches. |
| `BonusMinLetterCount` | `8` | Sets the maximum letter count for receiving the full model-language bonus. A larger limit such as `12` extends the full bonus to longer fragments. |
| `BonusMaxLetterCount` | `32` | Sets the letter count at or above which the model-language bonus is zero; the bonus decreases linearly between the two limits. A larger limit such as `40` extends the bonus tail and sentence-override eligibility. |
| `ForeignValidationMaxLetters` | `5` | Sets the maximum length for extra validation of foreign winners against the model's boosted score. A higher limit such as `8` also checks longer foreign fragments; `0` disables this check while the final scoring bonus remains active. |
| `MixedLanguageOverrideThreshold` | `0.85` | Sets the minimum whole-sentence confidence for overriding an ambiguous compatible phrase. A higher threshold such as `0.90` makes overrides stricter; above `1.0` disables them. |
| `MinSentenceLengthForOverride` | `20` | Sets the minimum whole-sentence letter count before sentence context is evaluated. For example, `30` requires longer context, whereas `15` permits shorter sentences to influence ambiguous fragments. |

Within the same script, detection works on phrases rather than individual words, using punctuation and quotes as possible boundaries. A change of script can split a phrase even without punctuation. Ordinary text around technical spans shares the same analysis phrase; technical syntax adds no statistical votes.

With Lingua available, a local winner must pass the raw confidence and margin floors, plus short-foreign validation when applicable. Accepted local evidence takes priority. Otherwise, compatible sentence context may resolve a short phrase; remaining ambiguity uses scoring with the model-language bonus.

The model-language bonus and short-foreign validation require a compatible script.

The margin is an absolute difference: `0.53 - 0.44 = 0.09` passes the default floors; `0.51 - 0.49 = 0.02` does not. Lowering either floor accepts weaker local evidence; raising it sends more fragments to sentence context or adjusted scoring. Neither direction guarantees the model language will win. Probability and margin floors normally range from `0.0` to `1.0`; either floor above `1.0` disables authoritative local acceptance. A reliability threshold of `1.0` or higher blocks inheritance from ambiguous winners; authoritative, sentence-context, forced-language, and script-capability results keep their reliable status.

Sentence overrides require phrases shorter than `BonusMaxLetterCount` and compatible scripts. Quoted phrases use independent local evidence. Technical-only phrases can inherit reliable same-script context within the current allowed boundary. Statistical tuning has no effect when Lingua is absent; ordinary model/script fallbacks do not report statistical confidence.

Numbers do not cast independent language-detection votes. A separate numeric fragment uses the request's explicit `language` first, then the nearest preceding pronunciation within the permitted boundary, then confident sentence context, and finally the Piper model's language. It copies the neighboring choice without increasing its confidence, including script-based choices made without Lingua. Early and emergency audio cuts preserve this context; real sentence and quote boundaries limit inheritance. Leading numbers can use confident sentence context when available. An isolated number uses the model language without inventing statistical confidence. Native numeric syntax and model-language technical symbol names retain their existing reading rules.

##### Tuning by symptom

| Observed behavior | Adjustment | Trade-off |
| --- | --- | --- |
| Short ordinary text switches to another language too often. | Increase `MaxBonusMultiplier`; increase `ForeignValidationMaxLetters` if short foreign winners bypass final scoring. | Genuine short foreign phrases may also stay in the model language. |
| Local winners with close scores cause unwanted switches. | Raise `LocalWinnerMarginFloor` or `LocalWinnerProbabilityFloor`. | More fragments depend on sentence context or adjusted scoring. |
| An intended foreign phrase inherits the surrounding sentence's language. | Raise `MixedLanguageOverrideThreshold`. If local evidence narrowly misses acceptance, lowering its floors can instead protect that phrase. | Less context correction for ambiguous names; lower floors can introduce false switches. |
| A short sentence supplies unreliable context. | Raise `MinSentenceLengthForOverride` or `MixedLanguageOverrideThreshold`. | Short sentences receive less stabilization. |
| A technical-only fragment inherits a weak neighboring language decision. | Raise `ReliabilityProbabilityThreshold`; lower it only when weaker neighboring results should be inherited. | Stricter inheritance uses model/script fallback more often. |

`ReliabilityProbabilityThreshold` applies to ambiguous neighboring results, not technical parts inside a phrase that already contains ordinary prose. Those parts share the phrase's language; tune its local evidence or sentence context instead.

##### Numerical examples

These scores illustrate the rules; they are not fixed outputs for particular words.

- **Bonus length:** with defaults, a fragment of 8 letters or fewer receives ×1.6, a 20-letter fragment receives ×1.3, and one of 32 letters or more receives ×1.0. Counts refer to letters in the analysis text. Keep `0 <= BonusMinLetterCount < BonusMaxLetterCount`; lowering the limits narrows the bonus range.
- **Short foreign validation:** a 4-letter foreign winner with raw confidence `0.55`, versus `0.45` for the model language, passes both local floors. The default model bonus produces a competing score of `0.45 × 1.6 = 0.72`, so short-foreign validation prevents direct local acceptance. Without applicable sentence context, adjusted scoring selects the model language. Reducing `MaxBonusMultiplier` to `0.20` gives `0.45 × 1.2 = 0.54`, allowing the foreign winner to pass. Setting `ForeignValidationMaxLetters` to `0` also removes this extra local check.
- **Reliability:** an ambiguous selected winner with raw confidence `0.50` cannot supply neighboring technical context at the default threshold; `0.51` can. This gate does not change the ordinary phrase's selected language.

Set `Logging.LogLevel.ONNX_Runner` to `"Debug"` in `appsettings.json` and inspect `LANG-DEBUG` lines: `LOCAL DETECTOR` means accepted local evidence, `SENTENCE OVERRIDE` means sentence inheritance, and `AMBIGUOUS LOCAL` means adjusted scoring. Start with defaults, change one parameter at a time, restart, and repeat the same ordinary and foreign examples. An accepted local winner is unaffected by sentence tuning; the model bonus affects it only through short-foreign validation when that check applies.

A script does not uniquely identify a language. Without statistical comparison, same-script prose uses the model language, and romaji remains Latin rather than automatically becoming Japanese. Short names and mixed-language phrases can remain ambiguous; pass `language` when it is known.

> **Tip:**
> If you prefer to rely on Piper for text written in the model's native script, keep `SupportedLanguages` empty and `UseLanguageDetector` enabled. This preserves automatic routing for other supported scripts while avoiding unexpected language switching caused by shared or borrowed words.

</details>

---

### Text Processing

`ChunkerSettings` controls how Tsubaki divides text for synthesis. It normally splits at sentence boundaries and keeps the text accepted under [`MaxTextLength`](#api-settings); shortening chunks does not truncate input.

```json
"ChunkerSettings": {
  "MaxChunkLength": 200,
  "EarlySplit": true,
  "SentencePauseSeconds": 0.3
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `MaxChunkLength` | `200` | Emergency chunk length for unusually long sentences, in graphemes. A smaller target such as `150` can reduce the text processed per chunk but may introduce more cuts and affect speech rhythm. Splits favor pauses or word boundaries; oversized technical and IPA blocks retain their interpretation, and indivisible units may exceed the target. Values below `1` use `200`. |
| `EarlySplit` | `true` | Controls one early clause break to reduce time to first audio. `false` avoids the extra split and its possible effect on rhythm or intonation; buffered output gains little from early splitting. Later chunks follow normal rules. Override with `early_split` on `/tsbk/audio/speech`. |
| `SentencePauseSeconds` | `0.3` | Sets added silence after sentences and ordered-list markers in seconds. For example, `0.15` shortens transitions and `0` disables added silence. Pauses scale with reading speed; early and emergency cuts add no pause. |

Tsubaki reads supported symbols by name in identifiers, URLs, emails, paths, and attached operators. Ordinary punctuation and numbers keep their normal reading. [`ReadEmojis`](#language-detection-configuration) controls emoji reading. Unsupported emoji are skipped without losing nearby punctuation. Emoji do not trigger sentence breaks or language changes.

> [!NOTE]
> Symbol and emoji names follow the model's language and dialect even when a request specifies another language.

<details>
<summary><strong>Advanced: Add custom abbreviation and punctuation rules</strong></summary>

#### Sentence boundaries

Unknown single lowercase letters in cased writing systems can end a sentence after a
period, including decomposed accented letters. This single-letter exception does not
apply to the final letter of a longer word. Registered abbreviations retain their
category-specific protection. Uppercase initials, dotted initialisms, and initials in
uncased writing systems remain conservative. Georgian Mkhedruli has no ordinary sentence-initial
capitalization and is handled separately. Explicit newlines override abbreviation
protection. Thai endings `๚` and `๛` are recognized both as boundaries and as period
semantics when the loaded model requires punctuation fallback.

These rules analyze visible text structure, not grammar. For example, `A. Smith` and
`Plan A. Tomorrow` can be structurally indistinguishable. Uppercase initials remain
attached in these cases; lowercase personal initials may instead produce a boundary.
A sender can use explicit line boundaries when that distinction matters. Ordered-list
markers such as `1. Open the report.` deliberately become `1.` followed by the item
text, preserving the configured pause after the marker.

The regression projects and run commands are documented in [Tests/README.md](Tests/README.md).
They include shared-rule preprocessing checks up to the native eSpeak boundary, Unicode
emergency-split invariants, optional JSON edge cases, and managed allocation budgets.
Whole-input sentence chunks reuse the input string; slices still own their result strings.

#### Custom rules

`Models/Text/TextChunkerRules.cs` is the shared, immutable catalog for abbreviation categories,
punctuation roles, and model-normalization semantics. The chunker, language tokenizer,
punctuation mapper, and technical recognizer use the same catalog. All additions are resolved once at startup.

`TextChunkerRules.json` is optional. If it does not exist, the complete built-in rules
remain active and no file is created. To extend a category, copy
`TextChunkerRules.example.json` to `TextChunkerRules.json` in the application content
root and populate the appropriate arrays. Only the optional active JSON is copied to
build and publish output when present. Restart Tsubaki after editing it.

```json
{
  "AdditionalNameBindingAbbreviations": ["customtitle."],
  "AdditionalNumberBindingAbbreviations": ["eqn."],
  "AdditionalIntroductoryAbbreviations": ["i.ex."]
}
```

General abbreviations, capitalized prefixes, name-binding abbreviations, numbered
references, and introductory expressions have distinct categories. Case-insensitive
entries are deduplicated, and trailing period-like marks are removed. Additions extend
the built-in entries; they do not replace them. Invalid JSON, unknown fields, invalid
entries, and conflicting punctuation roles produce an explicit startup error.

`AdditionalAbbreviations` does not force attachment to a following capitalized word:
`etc. Next...` can end a sentence. Use `AdditionalNameBindingAbbreviations` for lowercase
prefixes before names, such as `id. Kovács`.

`AdditionalSentenceTerminators` adds hard period-style endings. Use
`AdditionalPeriodLikeMarks` for marks requiring abbreviation and initial checks,
`AdditionalEllipsisMarks` for contextual ellipses, and `AdditionalQuestionMarks` or
`AdditionalExclamationMarks` for the corresponding normalization semantics. Clause,
pause, and closing punctuation have separate extension arrays. Custom punctuation
entries currently accept individual BMP punctuation marks or line boundaries.

#### Technical symbol rules

Technical recognition uses structural heuristics and also works with `UseLanguageDetector: false`.
Unicode symbols prefer dictionary descriptions; punctuation uses literal character names.
Underscores and dollar signs are spoken despite their structural role in Piper.
Standalone decimals, versions, clock times, and IPv4 addresses keep normal eSpeak reading.

`AdditionalTechnicalTokenMarkers` adds structural markers for technical-token recognition,
for example `["§"]`. Entries must be individual BMP punctuation or symbol characters.
Within a recognized technical token, BMP punctuation and symbols are read by name;
letters, digits, and combining marks stay on the ordinary phonemization path. Spoken
names do not contribute language-detection votes.
Unicode operators, currencies, and connector punctuation are structural evidence;
other Unicode symbols become evidence when attached to text or numbers. File globs
and pointers are recognized without treating wrapped Markdown emphasis as technical.
A lexical hyphen or apostrophe alone does not classify a word as technical.
Ordinary slash-separated words such as `High-fantasy/sci-fi` remain prose unless
other structural markers indicate technical syntax. Non-emoji supplementary symbols
and whitespace-separated code constructs are outside this character-name heuristic.

</details>

---

### Resource Management

`HardwareSettings` in `appsettings.json` configures devices, active slots, and queues across clients. Start with the shipped settings for personal use. Each active request occupies one slot; when all are busy, new requests wait in arrival order. Positive queue limits bound the waiting backlog under shared load without changing active capacity. Speech and standalone phonemization use separate slots and queues. The active Piper device determines speech capacity independently of OpenVoice. Cloning has its own shared chunk budget; [`ClonerSettings.ParallelChunks`](#fine-tuning-cloning-behavior) determines whether one request can use multiple cloning slots.

```json
"HardwareSettings": {
  "MaxConcurrentGpuRequests": 3,
  "MaxConcurrentCpuRequests": 2,
  "PiperGpuDeviceId": 0,
  "OpenVoiceGpuDeviceId": 0,
  "ForcePiperToCpu": true,
  "PhonemizeSlots": 2,
  "PhonemizeQueueLimit": 0,
  "SynthesisQueueLimit": 0
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `MaxConcurrentGpuRequests` | `3` | Limits simultaneous GPU synthesis requests and, separately, GPU cloning chunks. A limit of `1` can reduce VRAM use with DirectML or WebGPU session pools; increasing their size requires more VRAM. CUDA uses shared sessions. Values below `1` give one slot. |
| `MaxConcurrentCpuRequests` | `2` | Limits simultaneous CPU synthesis requests and, separately, CPU cloning chunks. A limit of `1` permits one active CPU synthesis request. Positive values are capped by logical processors; `0` or less divides logical processors by [`IntraOpNumThreads`](#onnx-runtime-optimization), rounds down, and allows at least one slot. Automatic threads (`0`) give one automatic slot. |
| `PiperGpuDeviceId` | `0` | Selects the GPU device for Piper when GPU execution is enabled. `0` selects the first device; `1` selects the second if available. |
| `OpenVoiceGpuDeviceId` | `0` | Selects the GPU device for OpenVoice cloning. `0` selects the first device; `1` selects the second if available. See the WebGPU restriction below. |
| `ForcePiperToCpu` | `true` | Controls whether Piper is restricted to CPU execution. `true` keeps Piper on the CPU, leaving GPU resources available for OpenVoice cloning. `false` allows GPU speech synthesis in a GPU-enabled build. |
| `PhonemizeSlots` | `2` | Active slots for `/tsbk/audio/phonemize` across all clients. Multiple slots allow concurrent text analysis, but native eSpeak operations remain serialized. `1` processes requests sequentially; lower values also give one slot. |
| `PhonemizeQueueLimit` | `0` | Waiting requests for `/tsbk/audio/phonemize` across clients. With `16` and two active slots, new requests receive HTTP `429` when 2 are running and 16 are waiting. `0` or less disables the limit. |
| `SynthesisQueueLimit` | `0` | Waiting requests across both speech endpoints, e.g. `64` allows 64 waiting requests. New requests needing to wait return HTTP `429` if the queue is full. `0` or less disables the limit. |

Missing or invalid values for `PhonemizeSlots` and the two queue limits use the defaults above. [Per-IP limits](#per-ip-rate-limits) apply independently, even when both queues are uncapped.

> [!NOTE]
> **WebGPU:** Models running on WebGPU share one GPU within a server process. If cloning is enabled and their configured GPU IDs differ, Piper runs on CPU with a startup warning; OpenVoice keeps its configured GPU selection. WebGPU's adapter order may differ from DirectML.

### Per-IP Rate Limits

`RateLimitSettings` limits bursts from one IP before requests compete for [server slots](#resource-management). Each IP gets two independent quotas with the same settings. One covers `/tsbk/audio/phonemize`. The other covers both speech routes, models, voices, effects, environments, equalizers, and server status. Neither health route uses a quota. These quotas throttle requests, not network-level denial-of-service attacks; see [Network & Access](#network--access) for public deployments.

```json
"RateLimitSettings": {
  "PermitLimit": 20,
  "WindowSeconds": 10,
  "QueueLimit": 5
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `PermitLimit` | `20` | Requests allowed per IP in each group per window. For example, `10` allows ten per group before queuing. Must be positive. |
| `WindowSeconds` | `10` | Duration of each fixed window. A value of `60` gives a one-minute window. Must be positive. |
| `QueueLimit` | `5` | Caps excess requests waiting per IP and group for a new rate-limit window. `0` rejects excess requests immediately. A full queue returns HTTP `429`; negative values are invalid. |

---

## ONNX Runtime Optimization

`OnnxSettings` configures graph optimization and separate CPU/GPU inference profiles for Piper and OpenVoice. Change defaults only when measuring latency, memory, or contention.

```json
"OnnxSettings": {
  "EnableGraphOptimization": true,
  "Cpu": {
    "ExecutionMode": "Sequential",
    "IntraOpNumThreads": 4,
    "InterOpNumThreads": 1,
    "EnableMemoryPattern": true,
    "EnableCpuMemArena": true
  },
  "Gpu": {
    "ExecutionMode": "Sequential",
    "IntraOpNumThreads": 1,
    "InterOpNumThreads": 1,
    "EnableMemoryPattern": true,
    "EnableCpuMemArena": false
  }
}
```

| Parameter | Default | Purpose and examples |
| --- | --- | --- |
| `EnableGraphOptimization` | `true` | Controls whether ONNX Runtime optimizes the model graph. `false` disables graph optimization, which can be useful for diagnostic comparisons. |
| `Cpu` | CPU profile above | CPU threading and memory profile, balancing request latency and concurrency. |
| `Gpu` | GPU profile above | GPU threading and memory profile, subject to provider requirements. |

Each profile uses the same fields.

| Profile parameter | CPU default | GPU default | Purpose and examples |
| --- | --- | --- | --- |
| `ExecutionMode` | `"Sequential"` | `"Sequential"` | ONNX graph execution mode. `"Parallel"` allows independent nodes to run in parallel on providers that support it. Sequential mode is the tested choice for Piper and OpenVoice. |
| `IntraOpNumThreads` | `4` | `1` | Threads used within a single graph node. `0` lets ONNX Runtime choose. The CPU default balances request speed with concurrency. |
| `InterOpNumThreads` | `1` | `1` | Thread budget across nodes. Higher values mainly affect parallel graph execution and can add contention. `0` lets ONNX Runtime choose. |
| `EnableMemoryPattern` | `true` | `true` | Reuses a memory allocation plan for compatible input shapes to reduce allocation overhead. `false` disables this optimization and can be used for diagnostic comparisons. DirectML always disables it for GPU sessions. |
| `EnableCpuMemArena` | `true` | `false` | Lets ONNX Runtime reuse CPU memory for tensors to reduce repeated allocations. `false` disables its arena; compare both values when investigating memory use and allocation overhead. Tsubaki manages its C# buffers separately. |

Thread counts are capped by the available logical processors. DirectML and WebGPU run the graph sequentially within each session and can run several pooled sessions concurrently.

### Concurrency & CPU Bottlenecks

`OnnxSettings.Cpu.IntraOpNumThreads` controls threads within each operation. [`HardwareSettings.MaxConcurrentCpuRequests`](#resource-management) limits simultaneous CPU requests. Tune them together and measure latency with your own text.

Voice cloning is substantially heavier than base Piper synthesis. Increasing `IntraOpNumThreads` can reduce CPU cloning latency; the shipped value leaves CPU time for other applications.

| Goal | `IntraOpNumThreads` | `MaxConcurrentCpuRequests` |
| --- | --- | --- |
| Start with the home-use preset | `4` | `2` |
| Prioritize one request | Try different thread counts and measure time to first audio | `1` |
| Serve more users at once | Try `1` or `2` to reduce contention | Raise the cap or use `0` for automatic sizing |

For GPU tuning, use `OnnxSettings.Gpu` and [`MaxConcurrentGpuRequests`](#resource-management).

---

## Building From Source

To use Tsubaki without compiling it, download a [packaged release](#download). Building from source requires Git, the [.NET 10 SDK](https://dotnet.microsoft.com/download), and access to NuGet packages during restore.

The repository includes voice fingerprints and phoneme data, not the large Piper and OpenVoice weights. To include models in your build, place a [Piper model pair](#what-to-download) in `Model/` and optional [OpenVoice files](#openvoice-cloning-models) in `Cloner/` before publishing. Alternatively, add them afterward or permit downloads of the fallback Piper model and missing OpenVoice weights at startup.

### Clone Only the ONNX_Runner Folder (Recommended)

```bash
git clone --filter=blob:none --sparse https://github.com/MrHryhorii/SmartStack.git
cd SmartStack
git sparse-checkout set ONNX_Runner
cd ONNX_Runner
```

Alternatively, clone the full SmartStack monorepo:

```bash
git clone https://github.com/MrHryhorii/SmartStack.git
cd SmartStack/ONNX_Runner
```

### Compiling the Server

Build or publish `ONNX_Runner.csproj` for the server. Building `ONNX_Runner.sln` also compiles the separate test runners. See
[Tests/README.md](Tests/README.md) for their purpose, prerequisites, and commands.
Tests are excluded from the server's compiled and published files.

The Windows and Linux publish commands bundle managed libraries into the
`TsubakiTTS` executable and include the .NET runtime. Native libraries, models,
configuration, and web assets remain alongside it. Use a fresh output directory
when switching from an older publish layout.

[Choose the backend](#download) for your platform, then run the corresponding command from `ONNX_Runner`. GPU builds can accelerate OpenVoice while Piper stays on the CPU by default. Set [`ForcePiperToCpu`](#resource-management) to `false` to allow GPU synthesis too.

#### 1. Windows (WebGPU + CPU) — Recommended for Voice Cloning

```bash
dotnet publish ONNX_Runner.csproj -c Release -r win-x64 -p:UseWebGpu=true --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-windows-x64-webgpu
```

#### 2. Windows (DirectML + CPU)

Alternative Windows GPU acceleration with support for NVIDIA, AMD, and Intel GPUs.

```bash
dotnet publish ONNX_Runner.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-windows-x64-directml
```

#### 3. Windows (Lightweight: CPU Only) — Recommended for Base TTS

```bash
dotnet publish ONNX_Runner.csproj -c Release -r win-x64 -p:CpuOnly=true --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-windows-x64-cpu
```

#### 4. Linux (WebGPU + CPU) — Recommended for Voice Cloning

WebGPU requires a working Vulkan driver on Linux. If GPU initialization fails, Tsubaki attempts to run the affected model on the CPU.

```bash
dotnet publish ONNX_Runner.csproj -c Release -r linux-x64 -p:UseWebGpu=true --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-linux-x64-webgpu
```

#### 5. Linux (Lightweight: CPU Only) — Recommended for Base TTS

```bash
dotnet publish ONNX_Runner.csproj -c Release -r linux-x64 -p:CpuOnly=true --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-linux-x64-cpu
```

#### 6. Linux (CUDA + CPU) — Advanced Users Only

Check the [NVIDIA driver, CUDA, and cuDNN requirements](#bare-metal-linux-cuda-gpu--not-recommended) before building.

```bash
dotnet publish ONNX_Runner.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-linux-x64-cuda
```

#### 7. Docker (Lightweight CPU)

For a CPU container, use the provided `Dockerfile` and [Docker Compose command](#docker-recommended-for-servers). Compose also mounts the model and voice folders.

### Running the Published Build

Open the output directory specified by `-o` in your publish command (for example, `bin/publish/tsubaki-tts-engine-windows-x64-cpu/`). Any models added after publishing must go into the appropriate folders in that output directory, and server settings must be changed in its `appsettings.json`.

Follow [Run the Server](#3-run-the-server) to install any required Linux libraries and launch the executable. A self-contained published build does not require the .NET SDK on the target machine.

### Packaging a Binary Release

For distributing binaries with license notices and corresponding source materials, use the release packaging script instead of a plain publish. It requires the .NET SDK, PowerShell, Git, and `tar`, with network access to obtain missing packages and upstream sources.

Before running it, place at least one Piper model and its matching configuration in the source project's `Model/` folder. Keep the PHOIBLE data and its license, the release notices, and the OpenVoice models if cloning is enabled in the shipped configuration. Run the script from `ONNX_Runner`:

Windows:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\tools\Publish-WithLicenses.ps1 -Variant All
```

Linux (PowerShell 7):

```bash
pwsh -File ./tools/Publish-WithLicenses.ps1 -Variant All
```

`All` builds all six CPU, DirectML, CUDA, and WebGPU variants. To build one,
use `-Variant Windows-CPU`, `Windows-DML`, `Windows-WebGPU`, `Linux-CPU`,
`Linux-CUDA`, or `Linux-WebGPU`. The binary ZIPs and one separate
`Tsubaki-Corresponding-Sources-*.tar.gz` package are written to
`Publish-Licensed/<timestamp>/`. The script checks the required assets and notices before publishing and prepares or reuses the corresponding-source cache as needed.

> [!IMPORTANT]
> Upload the corresponding-source package once alongside the binary ZIPs. It is kept separate so the same source archive is not duplicated inside every build.

---

## Docker & Linux Deployment

### Docker (Recommended for Servers)

With Docker and its Compose plugin installed, run this from `ONNX_Runner`. The included `docker-compose.yml` and `Dockerfile` build a CPU-only image with native dependencies.

```bash
docker compose up --build -d
```

Open [http://localhost:5045](http://localhost:5045) after startup. Use `docker compose logs -f tts-server` to follow the startup log and `docker compose down` to stop the server.

Compose mounts project directories `Model/`, `Cloner/`, and `Voices/`, preserving downloaded models and voices across container recreations. The image sets `ModelSettings__AutoDownloadFallbackModel=true` for unattended fallback downloads and disables `StartupSettings__OpenBrowserOnStart` to avoid launching a browser.

> [!WARNING]
> The included Compose configuration publishes port 5045 on all host interfaces and uses the Development environment. For local-only access, change the port mapping to `127.0.0.1:5045:5045`. For a production deployment, set `ASPNETCORE_ENVIRONMENT=Production` and review [Network & Access](#network--access).

### Bare-Metal Linux (CPU)

All native Linux builds (CPU, WebGPU, and CUDA) require **eSpeak NG** for phonemization. LAME is optional and only needed for `mp3` and `b64_json`; without it, `wav`, `flac`, `opus`, `aac`, and `pcm` remain available. On Debian or Ubuntu:

```bash
sudo apt-get update
sudo apt-get install -y espeak-ng
sudo apt-get install -y libmp3lame0   # optional, but recommended for MP3 client compatibility
```

See [Run the Server](#3-run-the-server) for Arch Linux and launch instructions. Tsubaki checks LAME at startup; the [server status endpoint](#server-status) reports the supported audio formats.

### Bare-Metal Linux (CUDA GPU) — Not Recommended

Tsubaki supports NVIDIA CUDA acceleration on Linux. For a first deployment, use CPU-only for base Piper synthesis or WebGPU for GPU-accelerated cloning. CUDA is an advanced option for hosts with a compatible NVIDIA runtime stack.

- **Larger Runtime Bundle:** The CUDA provider adds native libraries; the size difference depends on the ONNX Runtime version and release contents.
- **Host Dependencies:** The matching NVIDIA driver, CUDA, and cuDNN runtimes must be installed separately. Performance and power use depend on the workload and hardware.

For the current CUDA build, install the following host dependencies, matching the bundled ONNX Runtime GPU package. See the [ONNX Runtime CUDA requirements](https://onnxruntime.ai/docs/execution-providers/CUDA-ExecutionProvider.html) for version compatibility:

- NVIDIA Linux driver with CUDA 13.x support
- NVIDIA CUDA 13.x runtime libraries / CUDA Toolkit 13.x
- NVIDIA cuDNN 9.x for CUDA 13

CUDA and cuDNN libraries must also be discoverable by the Linux dynamic linker, typically through the system library path or `LD_LIBRARY_PATH`.

> [!IMPORTANT]
> If the CUDA provider cannot initialize, Tsubaki attempts CPU execution. Missing or incompatible native libraries can still prevent startup; use the CPU-only build if the required GPU dependencies cannot be installed.

---

## Why Tsubaki Instead of Python TTS Stacks?

Tsubaki combines its inference backends, voice cloning, and audio processing in one self-contained local application. CPU, DirectML, and WebGPU builds do not require CUDA. Other TTS servers can offer similar features; the exact comparison depends on their implementation.

| Tsubaki | Typical Python TTS setup |
| --- | --- |
| Self-contained release | Python environment and packages |
| OpenAI-compatible API, DSP, and streaming included | API, audio processing, and streaming depend on the chosen server |
| CPU, WebGPU, DirectML, or CUDA builds | Available backends depend on the engine and installed runtime |
| Shared CPU/CUDA sessions and fixed DirectML/WebGPU pools | Concurrency depends on the engine and worker configuration |

---

## Open Source Credits & Acknowledgements

Tsubaki TTS Engine stands on the shoulders of giants. A massive thank you to the authors of the original models and open-source libraries that made this possible.

### AI Models & Datasets

- [**Piper TTS**](https://github.com/rhasspy/piper) — The core VITS neural network architecture by Rhasspy.
- [**OpenVoice V2**](https://github.com/myshell-ai/OpenVoice) — The tone-color voice cloning architecture by MyShell.
- [**PHOIBLE 2.0**](https://phoible.org/) — Cross-linguistic phonological data used for fallback phoneme matching. Edited by Steven Moran and Daniel McCloy; CC BY-SA 3.0.

### C# / .NET Libraries

- [**Microsoft.ML.OnnxRuntime**](https://github.com/microsoft/onnxruntime) — CPU and GPU neural network inference.
- [**NAudio**](https://github.com/naudio/NAudio) and [**NAudio.Lame**](https://github.com/Corey-M/NAudio.Lame) — Audio processing and the .NET LAME integration.
- [**Concentus**](https://github.com/lostromb/concentus) — Pure C# Opus encoding.
- [**SoundTouch.Net**](https://github.com/owoudenberg/soundtouch.net) — High-quality pitch and tempo shifting (WSOLA algorithm).
- [**SignalsmithStretch-CS**](https://github.com/Estrol/signalsmith-stretch-cs) — Pitch-shifted harmony voices for Harmonizer.
- [**SearchPioneer.Lingua**](https://github.com/searchpioneer/lingua-dotnet) — Fast, offline language detection for foreign word pronunciation.

### Native Components

- [**eSpeak NG**](https://github.com/espeak-ng/espeak-ng) — Phonemization and language/dialect pronunciation rules.
- [**LAME**](https://lame.sourceforge.io/) — MP3 encoding backend used through NAudio.Lame.

Additional third-party license and attribution information is listed in `THIRD_PARTY_NOTICES.txt`.

### Voice Sources & Attribution

The 13 named voice fingerprints (`alloy`, `ash`, `ballad`, `cedar`,
`coral`, `echo`, `fable`, `marin`, `nova`, `onyx`, `sage`, `shimmer`, and `verse`)
come from **LibriTTS-R** recordings. Their original speaker IDs were not
retained, so attribution is given to the corpus:

> Yuma Koizumi, Heiga Zen, Shigeki Karita, Yifan Ding, Kohei Yatabe,
> Nobuyuki Morioka, Michiel Bacchiani, Yu Zhang, Wei Han, Ankur Bapna.
> *"LibriTTS-R: A Restored Multi-Speaker Text-to-Speech Corpus"*, Interspeech 2023.
> Source: http://www.openslr.org/141/
> License: [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)

The remaining two bundled voices use CC0 recordings: `female` from
[vero.marengere](https://freesound.org/people/vero.marengere/sounds/514877/)
and `male` from [aarongbuk](https://freesound.org/people/aarongbuk/sounds/222599/).
Packaged builds include the original WAV samples and generated `.voice`
fingerprints in `Voices/`. The source repository stores the fingerprints;
the original WAVs are supplied with the builds.
File hashes and further provenance are in `VOICE_PROVENANCE.txt`.

No audio, model output, or vocal characteristics from a commercial TTS
provider were used to create these fingerprints.

#### A note on voice naming

Some bundled voice names (e.g. `alloy`, `echo`, `nova`) intentionally match
names used by OpenAI's text-to-speech API. This is purely a **compatibility
convenience** for clients that only accept a fixed voice list and don't
allow a custom voice name to be entered — not a claim that these are
OpenAI's voices, or that Tsubaki is affiliated with, endorsed by, or
sponsored by OpenAI. The actual vocal characteristics behind each of these
names come entirely from LibriTTS-R speakers (see Attribution above) and
will sound different from OpenAI's official voices.

---

## License & Usage

Tsubaki TTS Engine's original code is licensed under **GPL-3.0-or-later**;
see [LICENSE](LICENSE). Bundled components and voices retain their own licenses and
attribution, listed in [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) and [VOICE_PROVENANCE.txt](VOICE_PROVENANCE.txt).

The bundled `hfc_female` Piper model has separate [provenance documentation](Model/MODEL_PROVENANCE.txt), which records the noncommercial terms of its training data. See [Packaging a Binary Release](#packaging-a-binary-release) for including notices and making corresponding source materials available when distributing binaries.

A link [back](https://github.com/MrHryhorii/SmartStack/tree/main/ONNX_Runner) to the original repository in your credits is appreciated.
