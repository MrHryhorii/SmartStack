# Tsubaki TTS Engine v1.0.12

Production-grade local Text-to-Speech engine for AI agents, companions, VTubers, and OpenAI-compatible applications.

Piper is fast, lightweight, and easy to run, but its voices are tied to the model you choose. Tsubaki is a standalone engine built around **Piper (VITS) voice models** that keeps Piper's efficiency while adding the missing layer: **voice freedom, cross-language pronunciation, and audio control**.

Use standard Piper models locally, then add zero-shot voice cloning, interchangeable voices, pitch and volume control, DSP effects, spatial environments, streaming, and per-request audio control. Even a single-language Piper voice can pronounce text in other configured languages: Tsubaki detects or follows the requested language, generates the appropriate phonemes, and adapts sounds the model does not support to the closest ones it can produce.

Built with **C# (.NET 10)** and **ONNX Runtime**, Tsubaki runs locally on Windows and Linux with CPU or GPU acceleration.

- Piper model engine — run standard Piper models locally
- Voice Freedom — use different voices without replacing the underlying Piper model
- Cross-Language Pronunciation — use one Piper voice to approximate speech in other configured languages without replacing the base model
- Zero-shot voice cloning via OpenVoice V2
- WebGPU acceleration, including Vulkan on Linux
- OpenAI-compatible API — works with existing OpenAI TTS clients and tools
- Dedicated Tsubaki API for detailed audio control
- Real-time streaming (Chunked Transfer Encoding and SSE)
- Studio-grade DSP effects and spatial environments
- No Python, no CUDA dependency hell
- Windows and Linux support

**Start here**

- [Quick Start](#quick-start)
- [Essential Settings](#essential-settings)
- [Web Dashboard](#web-dashboard)

**Reference**

- [API Endpoints](#api-endpoints)
- [Available Effects](#available-effects)
- [Available Environments](#available-environments)
- [Equalizer Profiles](#available-equalizer-profiles)
- [Voice Cloning](#voice-cloning-openvoice-v2)
- [DSP Defaults](#server-side-dsp-defaults)
- [Model Management](#installation--model-management)
- [Server Configuration](#server-configuration-appsettingsjson)
- [Language Tuning](#language-detection-configuration)
- [Text Processing](#text-processing)
- [Building and Tests](#building-from-source)

---

## Web Dashboard

![Dashboard preview](tsubaki-tts.png)

Built-in web interface for testing voices and DSP effects, available after the server finishes startup.

Dashboard features:

- voice selection and testing
- DSP effects and spatial environments
- real-time streaming playback
- pitch and volume control
- voice cloning validation

---

## Download

**[Tsubaki TTS Engine packaged builds (GitHub Releases)](https://github.com/MrHryhorii/SmartStack/releases)**

Direct Plug-and-Play binary downloads for Windows and Linux. Includes pre-configured base models and cloneable voices.

---

## Why Tsubaki Instead of Python TTS Stacks?

Most modern open-source TTS engines are written in Python. This often leads to "dependency hell": CUDA version conflicts, gigabytes of PyTorch libraries, and virtual environment nightmares.

Tsubaki is built with an engineering-first approach to distribution:

- **No Python Required:** Runs purely on compiled C# and `Microsoft.ML.OnnxRuntime`.
- **Portable (Self-Contained):** Download the release ZIP, extract it, and run the included executable. No .NET SDK is needed.
- **Hardware Acceleration:** Runs on CPU or uses WebGPU, DirectML, or CUDA acceleration, depending on the selected build and hardware configuration.
- **Memory Protection (OOM Guard):** Built-in request gating and provider-specific concurrency limits reduce the risk of exhausting CPU/GPU resources under heavy load.
- **True Concurrency:** On CPU and CUDA, concurrent requests share the same loaded model instead of requiring a full model/runtime copy per request. DirectML and WebGPU use fixed-size pools of independent sessions; see `HardwareSettings` for details.

| Tsubaki                               | Typical Python TTS                    |
| ------------------------------------- | ------------------------------------- |
| Self-contained release                | Python virtual environments           |
| OpenAI-compatible out of the box      | API support varies by server          |
| DirectML support (NVIDIA, AMD, Intel) | GPU backends vary by engine           |
| Built-in DSP effects                  | External audio processing chains      |
| Real-time streaming                   | Streaming support varies by engine    |
| CPU-first deployment                  | GPU dependency pressure               |
| Portable self-contained builds        | Fragile installations                 |
| Shared CPU/CUDA sessions; GPU pools   | Concurrency depends on engine/workers |

---

## Key Features

| Feature                    | Description                                                                                                                                                        |
| -------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| OpenAI API Compatible      | Exposes a `/v1/audio/speech` endpoint compatible with the official OpenAI API. Compatible with SillyTavern, LangChain, AutoGen, and other clients that use the standard OpenAI TTS request fields. |
| Zero-Shot Voice Cloning    | Integrated with the OpenVoice V2 architecture. Clone any voice instantly by dropping a clean 10-second `.wav` file into the `Voices` folder.                       |
| Cross-Language Pronunciation | Detects configured languages automatically or follows an explicit language override, then adapts their pronunciation to the phoneme inventory of the active Piper model. This enables accented cross-language speech without requiring a multilingual base model. |
| Studio-Grade DSP Effects   | Real-time audio effects (Telephone, Overdrive, Reverb, etc.), pitch and volume shifting.                                                                           |
| Real-Time Streaming        | Supports Chunked Transfer Encoding and SSE — listen to audio before generation is complete.                                                                        |
| Built-in Web Dashboard     | Sleek, user-friendly web interface available out-of-the-box for testing voices and effects.                                                                        |
| OOM Guard                  | Built-in request gating and provider-specific concurrency limits reduce the risk of resource exhaustion under heavy load.                                           |
| No Python Required         | Pure C# and ONNX Runtime. Choose a CPU, WebGPU, DirectML, or CUDA build.                                                                                           |

---

## Who Is This For?

Tsubaki is designed for:

- AI companions and chatbots
- SillyTavern users
- AI VTubers
- local LLM stacks (Open WebUI, Ollama frontends)
- LangChain / AutoGen pipelines
- home AI servers
- any OpenAI-compatible application that needs local TTS

---

## Quick Start

### 1. Download the Release

Download the build for your OS from:

[GitHub Releases](https://github.com/MrHryhorii/SmartStack/releases)

Extract the complete ZIP. For a first run, the CPU build is the simplest choice.

---

### 2. Add a Piper Voice Model (Optional)

The release includes a default Piper voice model. If no usable Piper model is available, Tsubaki can use the configured fallback model; normal interactive launches ask before downloading it unless automatic fallback downloading is enabled. If you want to use a different voice, download its `.onnx` and `.onnx.json` files from [Piper voices](https://huggingface.co/rhasspy/piper-voices/tree/main) and put both in the `Model/` folder next to the executable. See *Piper Voice Models* below for details.

---

### 3. Run the Server

On Windows, open the extracted folder and double-click `TsubakiTTS.exe`.

On Linux, install eSpeak NG and the MP3 library. On Debian or Ubuntu:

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

Tsubaki opens the browser dashboard automatically when possible. You can also open it at `http://localhost:5045`.

---

### 4. Test Speech Synthesis

Type some text in the dashboard and click **Generate**. You can play the result there or click **Download** to save it. No terminal command is needed for this first test.

For a quick mixed-language test, paste this into the text box:

```text
Maya checked config.prod.json—twice—and whispered, "No... esto no funciona; but maybe, demain, ça ira?", then added (almost laughing): Я перевірю ще раз — pero, please, don't restart https://example.com/api?v=2.3.1&mode=fast; if Dr. Smith replies, say "sí, d'accord", otherwise... wait.
```

It mixes English, Spanish, French, and Ukrainian. In the dashboard's
**Pronunciation** selector, choose **Auto** to detect the language or select
a language yourself. Try both to hear the difference.

---

## Essential Settings

Edit `appsettings.json` next to the executable and restart the server. The shipped
configuration works without tuning. Start with these controls; use
[Server Configuration](#server-configuration-appsettingsjson) for advanced routing
and [ONNX Runtime Optimization](#onnx-runtime-optimization) for execution settings.

| Section / setting | When to change it |
| --- | --- |
| `ModelSettings.ModelDirectory` | Select the folder containing a matching Piper `.onnx` and `.onnx.json` pair. The default is `Model`. |
| `PhonemizerSettings.SupportedLanguages` | Add languages expected in your text. The model language is included automatically; a shorter candidate list reduces same-script ambiguity. |
| `PhonemizerSettings.UseLanguageDetector` | Keep `true` for automatic routing; use `false` for the model language by default. A request's `language` still overrides pronunciation. |
| `PhonemizerSettings.ReadEmojis` | Defaults to `true`: read supported emoji names using the model's language and dialect. Set `false` to skip emoji, including inside technical text. |
| `ClonerSettings.EnableCloning` | Set `false` for base Piper TTS only. This skips OpenVoice model loading/downloading and voice fingerprint processing. Use `piper_base` in requests. |
| `DspSettings.DefaultPitch` / `DefaultVolume` | Adjust the default voice pitch or loudness; `1.0` preserves the original scale. The shipped `VolumeBoosterDb: 8.0` adds gain separately. |
| `ChunkerSettings.SentencePauseSeconds` | Adjust sentence pacing. The default `0.3` seconds scales with reading speed. |
| `StreamSettings.EnableStreaming` | Enable progressive output for supported formats. WAV is always buffered. |
| `EffectsSettings.EnableGlobalEffects` | Set `false` to bypass equalizer profiles, character effects, spatial environments, and their reverb tails. Pitch, volume, and the low-pass filter still work. |

To inspect the running build and its actual capabilities, open
`http://localhost:5045/tsbk/server/status` after starting the server.

---

## OpenAI API Compatibility

Tsubaki mimics the standard OpenAI `/v1/audio/speech` endpoint. Clients that use the standard OpenAI TTS request fields can usually connect to Tsubaki by changing only the base URL.

Use `http://localhost:5045/v1` as the base URL in OpenAI-shaped clients that append `/audio/speech`. If a client requires an API key, a placeholder such as `local` is sufficient; Tsubaki itself does not require an OpenAI key.

Both API surfaces use the same synthesis engine. Server-side cloning, DSP, pitch, volume, and reverb defaults still apply to `/v1/audio/speech`; the dedicated `/tsbk/...` endpoint simply adds per-request control over Tsubaki-specific settings.

Compatible with:

- SillyTavern
- Open WebUI
- LangChain
- AutoGen
- any custom OpenAI client

### Standard Request

```bash
curl -o speech.mp3 http://localhost:5045/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{
    "model": "tts-1",
    "input": "Text to synthesize.",
    "voice": "piper_base",
    "response_format": "mp3",
    "speed": 1.0
  }'
```

### Standard Parameters

| Field             | Type          | Description |
| ----------------- | ------------- | ----------- |
| `model`           | string        | Any value (e.g. `"tts-1"`) — accepted for compatibility; the locally loaded Piper model is used. |
| `input`           | string        | Text to synthesize. |
| `voice`           | string/object | Local voice ID such as `"piper_base"` or `"John"`. `/v1` also accepts the OpenAI-style `{ "id": "John" }` object. |
| `response_format` | string        | `mp3`, `wav`, `opus`, `flac`, `aac`, `pcm`, or Tsubaki's `b64_json` representation. |
| `instructions`    | string        | Accepted for OpenAI compatibility but intentionally ignored; Piper/OpenVoice has no equivalent natural-language style-control input. |
| `speed`           | float         | Speech speed multiplier. `1.0` is default. |
| `stream_format`   | string        | `audio` (default) returns the normal audio/JSON response body; `sse` frames the response as Server-Sent Events. |
| `stream`          | bool          | Tsubaki extension that overrides the server's chunked-streaming default for this request. |

The Tsubaki endpoint reuses the same core fields and output formats where applicable, so they are not repeated below. Use `/tsbk/audio/speech` when you need Tsubaki-specific per-request controls.


#### Base64 JSON Response

Set `"response_format": "b64_json"` when a client needs audio embedded in JSON instead of a binary audio response.

```json
{
  "audioContent": "<base64-encoded MP3>"
}
```

`b64_json` is a response representation, not a separate audio codec: Tsubaki generates MP3 audio and Base64-encodes those bytes into the `audioContent` field. It works with both `"stream": false` and `"stream": true`. With the default `"stream_format": "audio"`, streaming emits one continuous JSON/Base64 response progressively as audio becomes available, although clients that use a normal whole-document JSON parser still need the closing JSON suffix before parsing the complete object.

With `"stream_format": "sse"`, `b64_json` uses SSE events instead of one continuous JSON document. Each `speech.audio.delta` event contains an independently Base64-encoded MP3 chunk in `audioContent`:

```text
data: {"type":"speech.audio.delta","audioContent":"<base64-encoded MP3 chunk>"}
```

Clients should Base64-decode each `audioContent` value separately and concatenate the decoded MP3 bytes; the Base64 strings themselves should not be concatenated. `"stream": true` sends these delta events progressively during synthesis, while `"stream": false` generates the complete audio first and then returns it using the same SSE framing.

---

## Real-Time Streaming

Tsubaki supports HTTP chunked streaming and Server-Sent Events (SSE). Audio playback can begin before the full synthesis finishes — useful for AI companions, streaming agent pipelines, and real-time conversations.

Enable streaming per request:

```json
{
  "stream": true
}
```

To use SSE framing:

```json
{
  "stream": true,
  "stream_format": "sse"
}
```

`stream_format` controls how the HTTP response is framed: `"audio"` keeps the normal response body, while `"sse"` emits `speech.audio.delta` events followed by `speech.audio.done`. The `stream` flag controls delivery timing independently: `true` sends available deltas progressively during synthesis, while `false` generates the complete audio first and then returns it using the selected framing.

Recommended server-side streaming configuration in `appsettings.json`:

```json
"StreamSettings": {
  "EnableStreaming": true,
  "FlushAfterEachSentence": true,
  "MinChunkSizeKb": 8
}
```

`FlushAfterEachSentence: true` flushes each completed internal audio chunk immediately, including an `EarlySplit` first chunk, to reduce playback latency.

> WAV does not support true chunked streaming because its header requires the final file size upfront. `mp3`, `opus`, `flac`, `aac`, `pcm`, and `b64_json` can stream progressively.

---

## Voice Cloning (OpenVoice V2)

### Adding a Voice

1. Place a clean voice sample (`.wav`, 5–15 seconds) into the `Voices/` folder.
2. The filename becomes the voice ID: `John.wav` → `"voice": "John"`.
3. Start or restart the server. Tsubaki creates a missing `.voice` fingerprint next to the sample.
4. The new voice is then automatically available by that name in API requests and appears in the Web Dashboard voice list.

> Existing fingerprints are checked only at server startup. A changed `ClonerSettings.ReferenceAudioTargetLufs` or an outdated fingerprint format triggers regeneration when the matching `.wav` is available; without it, a compatible `.voice` is loaded unchanged.

After the fingerprint is created, the source `.wav` can be removed; the `.voice` file is sufficient for using the cloned voice.

Use it in any API request:

```json
{
  "voice": "John"
}
```

For the base Piper voice without cloning: `"voice": "piper_base"`.

If `voice` is omitted or the requested cloned voice is unavailable, Tsubaki uses the base voice of the active Piper model. When a cloned voice is selected, Tsubaki first synthesizes speech with the active Piper model and then applies the cloned voice characteristics through OpenVoice V2.

### Recommended Sample Quality

- 5–15 seconds of clean speech
- minimal background noise
- no music, no reverb
- no clipping — clipped source audio has already lost waveform detail, and loudness normalization cannot restore it
- **Recommended peak level: around −6 to −3 dBFS** — loud enough to fully capture the voice character, with just enough headroom to avoid distortion

### OpenVoice Cloning Models

The voice cloning engine requires separate OpenVoice ONNX models. When voice cloning is enabled, Tsubaki automatically downloads any missing model files from HuggingFace during startup.

If you prefer to download them manually:

**[Hinotsuba/OpenVoice-ONNX-v2 on HuggingFace](https://huggingface.co/Hinotsuba/OpenVoice-ONNX-v2)**

Place all three files into the `Cloner/` folder:

| File                | Description                                                                 |
| ------------------- | ---------------------------------------------------------------------------- |
| `tone_extract.onnx` | Extracts a 256-dimensional voice fingerprint from a reference audio sample  |
| `tone_color.onnx`   | Transfers the extracted voice characteristics onto the generated base audio |
| `tone_config.json`  | Hyperparameters and structural configuration for both models                |

> These ONNX files are conversions of the **OpenVoice V2** models by MyShell; Tsubaki does not claim authorship of the original models. They are distributed under the **MIT License** and are free for commercial use.

> **Performance Note:** Voice cloning is substantially heavier than base Piper synthesis. On CPU, increasing `IntraOpNumThreads` can reduce cloning latency; the shipped value is intentionally moderate so Tsubaki can share CPU time with other applications.

### Fine-Tuning Cloning Behavior

Both settings can be configured server-wide in `ClonerSettings` or overridden per request on the Tsubaki endpoint.

`ClonerSettings.ParallelChunks` can speed up long inputs by cloning chunks of the same request in parallel, but may delay first audio and other requests. Disable it to favor first audio through sequential cloning.
Sequential cloning uses no more slots than the server can admit simultaneous synthesis requests.

```json
"ClonerSettings": {
  "CloneIntensity": 1.0,
  "ToneTemperature": 0.7
}
```

| Setting | Practical meaning |
| ------- | ----------------- |
| `CloneIntensity` | `0.0` = base Piper voice, `0.5` = equal base/target blend, `1.0` = standard target voice, values above `1.0` exaggerate target-vs-base differences. |
| `ToneTemperature` | OpenVoice `tau`. `0.7` is Tsubaki's stable default, `1.0` is standard OpenVoice behavior; lower values are more conservative, higher values add variation and can introduce artifacts. It is not an emotion control. |

If a clone develops trembling or warbling, lower `tone_temperature` first.

### Cloned Voice Volume

The perceived loudness of a cloned voice is shaped by **reference loudness normalization**, the **remaining characteristics of the recording**, and the **natural pitch of the cloned voice**.

- **Reference loudness:** Tsubaki measures each reference `.wav`'s integrated loudness in LUFS and normalizes it to `ClonerSettings.ReferenceAudioTargetLufs` before extracting the voice embedding. This reduces the effect of recording level and ignores leading/trailing silence. It cannot recover detail already lost to clipping, so clean recordings are still important.

```json
"ClonerSettings": {
  "ReferenceAudioTargetLufs": -23.0
}
```

`-23 LUFS` is the EBU R128 broadcast reference. The important part is consistency: every reference is normalized against the same target, providing a common loudness baseline.

- **Residual recording characteristics:** Loudness normalization matches overall perceived loudness, not every detail of the source recording. Microphone response, room coloration, dynamics, and other characteristics can still influence the resulting clone.
- **Perceived output differences:** Reference normalization makes the input recordings consistent, but it does not force every cloned voice to have the same perceived output loudness. Different voice characteristics and OpenVoice conversion results can still sound brighter, darker, louder, or quieter.

If the cloned voice is still too quiet, compensate using `DefaultVolume` or `VolumeBoosterDb` in `DspSettings` (see *Server-Side DSP Defaults* below), or send `"volume"` per request:

```json
{
  "voice": "John",
  "volume": 2.0
}
```

Output volume is adjusted after effects and output resampling, with final peak protection before encoding. The cloning model itself always works from the natural, un-boosted waveform.

---

## Tsubaki Endpoint

Tsubaki also exposes `/tsbk/audio/speech` for full per-request control. It uses the same synthesis engine and core request fields described above, while adding DSP, spatial environments, pitch/volume, cloning controls, language routing, pronunciation variance, and synthesis chunk control.

Only `input` is required; omitted optional fields fall back to their engine or server defaults. Use `/v1/...` for OpenAI-shaped clients and `/tsbk/...` when you want Tsubaki-specific controls.

### Full Request Example

```bash
curl -o speech.mp3 http://localhost:5045/tsbk/audio/speech \
  -H "Content-Type: application/json" \
  -d '{
    "model": "tts-1",
    "input": "This message is coming from an old intercom.",
    "voice": "John",
    "response_format": "mp3",
    "samplerate": 22050,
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

| Parameter               | Type   | Description                                                |
| ----------------------- | ------ | ---------------------------------------------------------- |
| `effect`                | string | DSP character effect to apply. See available values below. |
| `effect_intensity`      | float  | Effect strength: `0.0` bypasses the character effect; `1.0` applies its full character. |
| `environment`           | string | Acoustic spatial environment. See available values below.  |
| `environment_intensity` | float  | Spatial effect strength. Default: `0.25`. |
| `extend_reverb_tail`    | bool   | Lets the active `environment` reverb or echoes decay naturally at the end of the request instead of being cut off. Overrides the server's `ExtendReverbTailOnFinish` default for this request only. Has no effect on character `effect`s. See *Reverb Tail Extension* in Server-Side DSP Defaults below. |
| `equalizer`             | string[] | Ordered playback-profile IDs. Only the first 16 entries are processed; unknown names are ignored. |

#### Available Effects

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

`equalizer` accepts an array of profile IDs. Omitted or `null` values use `EffectsSettings.DefaultEqualizer`; an explicit `[]` disables this layer for the request. Profiles apply sequentially in array order after voice cloning, character effects, and spatial environments, including reverb tails, before final gain and output resampling; repeated IDs apply again. Arrays longer than 16 entries are truncated to the first 16, including unknown names and null entries.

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

> These IDs match Google's public audio-profile names; the filters are Tsubaki's own device approximations. Usually select one profile. Available IDs are also returned by `GET /tsbk/audio/equalizers`.

### Synthesis Parameters

| Parameter     | Type   | Description |
| ------------- | ------ | ----------- |
| `language`    | string | Forces an eSpeak language/dialect code (e.g. `"uk"`, `"fr-ca"`). Use `"auto"` or omit it for automatic detection and fallback routing. |
| `early_split` | bool   | Overrides `ChunkerSettings.EarlySplit` for this request. Allows one conservative first-clause split to reduce initial latency; later chunks follow normal sentence boundaries. It can change first-sentence intonation. |
| `pitch`       | float  | Pitch multiplier. `1.0` is unchanged. |
| `volume`      | float  | Output volume multiplier. `1.0` leaves the multiplier unchanged; final peak protection applies. |
| `samplerate`  | int    | Output sample rate in Hz. Omit it or use `null` to inherit `DspSettings.DefaultSampleRate`; `0` keeps the normal model/codec rate. Other values are clamped to `8000`–`48000`. |
| `noise_scale` | float  | Pronunciation and intonation variance. Omit it or use `null` to inherit `inference.noise_scale` from the loaded Piper model's JSON config. The bundled `hfc_female` model uses `0.667`. |
| `noise_w`     | float  | Phoneme duration and rhythm variance. Omit it or use `null` to inherit `inference.noise_w` from the loaded Piper model's JSON config. The bundled `hfc_female` model uses `0.8`. |

Resampling is applied after effects and voice cloning, before output encoding.
Lower sample rates reduce high-frequency detail; increasing the rate does not restore it.

> **Format limits:** WAV, PCM, and FLAC use the requested rate within the allowed range. MP3, AAC, and the MP3 inside `b64_json` use the nearest supported codec rate. Opus uses the nearest supported encoder rate; Ogg Opus is reported as `48000` Hz regardless of its encoder input rate. Use the response's `X-Audio-Sample-Rate` header for the actual output rate.

### Cloning Parameters

| Parameter             | Type  | Description |
| --------------------- | ----- | ----------- |
| `clone_intensity`     | float | Per-request override of `ClonerSettings.CloneIntensity`; see *Fine-Tuning Cloning Behavior*. |
| `tone_temperature`    | float | Per-request OpenVoice `tau` override; see *Fine-Tuning Cloning Behavior*. |
| `low_pass_q_factor`   | float | Per-request low-pass resonance/roll-off override (`0.1`–`1.0`) for cloned voices; see *LowPassQFactor* below. |

> Tsubaki-specific controls can be changed per utterance, so agents can vary synthesis and acoustic context without changing server configuration.

---

## Server-Side DSP Defaults

Since standard OpenAI clients (like SillyTavern) cannot send custom DSP effect parameters, Tsubaki allows you to set **default equalizer profiles, character effects, and spatial environments** in `appsettings.json`. These defaults are automatically applied to all incoming API requests unless explicitly overridden by a custom client (like the built-in web dashboard).

### Default Equalizer, Effects & Environments

The following example enables a phone-speaker profile, LoFiTape, and LivingRoom as server-wide defaults. The shipped defaults disable all three layers (`DefaultEqualizer: []`, effect and environment: `None`).

```json
"EffectsSettings": {
  "EnableGlobalEffects": true,
  "DefaultEqualizer": ["handset-class-device"],
  "DefaultEffect": "LoFiTape",
  "DefaultIntensity": 1.0,
  "DefaultEnvironment": "LivingRoom",
  "DefaultEnvironmentIntensity": 0.25,
  "ExtendReverbTailOnFinish": true,
  "ReverbTailSilenceFloor": 0.005
}
```

`DefaultEqualizer` is an ordered array of profile IDs; `[]` or `null` disables the server-default equalizer. Only its first 16 entries are processed, and unknown names are ignored.
`DefaultEffect: "None"` disables the default character effect only;
`DefaultEnvironment: "None"` disables the default spatial environment only.
Omitted or `null` request fields inherit their server defaults. An explicit `equalizer` array of supported profile IDs replaces `DefaultEqualizer` completely; `[]` disables it for that request. Likewise, `effect: "None"` and `environment: "None"` disable their respective layers. The dashboard sends `[]` when no profiles are selected. Restart the server after changing `appsettings.json`.

Set `EnableGlobalEffects: false` to bypass all three layers, including spatial reverb
tails. Per-request effects cannot re-enable them while this switch is off.
Pitch, volume, output resampling, gain compensation, and the low-pass filter remain independent.
An omitted `DefaultEnvironmentIntensity` uses `0.25`, matching the shipped configuration.

---

#### Reverb Tail Extension

The pause between sentences is designed for natural speech pacing, not for effect tails. `ExtendReverbTailOnFinish` lets the active `environment` reverb or echoes decay naturally after the generated voice ends, until the measured output level falls below the configured threshold.

`ReverbTailSilenceFloor` controls that threshold using linear amplitude. The default `0.005` is roughly −46 dBFS. Lower values allow the tail to decay further; higher values end playback sooner. The maximum extension time depends on the selected environment.

The extension applies only to spatial `environment` reverb and echoes. Character `effect`s such as `LoFiTape` or `Telephone` are not extended.

**Effect on audio length:** Long-tail environments such as `Hangar` and `Cathedral` can noticeably increase the final duration at high `environment_intensity`. Lower intensity can shorten the tail; its length also depends on the environment, final signal, and silence floor. The shipped intensity is `0.25`.

> **Chunked requests:** Tsubaki can split a single large request into internal chunks for more predictable model load while carrying the spatial effect state between them. However, if an agent splits one logical turn into multiple separate `/tsbk/audio/speech` requests, each request has its own completion point and will wait for its own effect tail to decay, creating unnatural gaps (dead air) between fragments. **To avoid this:**
>
> - **Recommended:** Send the complete turn as a single request and let Tsubaki handle the chunking internally.
> - **Request-by-request streaming:** Send `"extend_reverb_tail": false` on intermediate requests and enable it only on the final request. Alternatively, avoid strong reverb or echo for this type of streaming.

**Per-request override:** `"extend_reverb_tail": true` or `false` overrides `ExtendReverbTailOnFinish` for that request only. `ReverbTailSilenceFloor` is server-only.


---

### Default Pitch, Volume & Sample Rate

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

#### LowPassQFactor

Controls the resonance and roll-off curve of the low-pass filter used for cloned voices. It is primarily used to clean up high-frequency artifacts (metallic "sand") generated during OpenVoice cloning.

- **`0.577` (Bessel curve, server default):** Uses a smoother, more gradual roll-off around the cutoff, with no resonant peak. This produces gentler attenuation of high-frequency artifacts and is the default choice for cloned voices.
- **`0.707` (Butterworth curve):** Keeps the response flatter below the cutoff and transitions more sharply into attenuation at the cutoff. This preserves slightly more energy close to the cutoff, but may also leave more of the high-frequency character of neural artifacts exposed.

> In practice, both curves target the same few dB of artifact energy near the cutoff — the difference is measurable, not something most listeners will notice by ear. Treat this as a fine-tuning knob for controlled A/B comparisons, not a dramatic quality switch.

#### DefaultPitch

Server-wide pitch multiplier: `1.0` leaves pitch unchanged, while `0.5`/`2.0` shift it one octave down/up. Tsubaki requests can override it per request with `pitch`; OpenAI-only clients use the server default.

#### DefaultVolume

Server-wide volume multiplier: `0.0` mutes, `1.0` leaves the multiplier unchanged, `0.5` is about −6 dB, `2.0` about +6 dB, and `4.0` is the maximum +12 dB setting. Tsubaki requests can override it with `volume`; `VolumeBoosterDb` adds the fixed server boost. Final peak protection prevents clipping when needed.

#### DefaultSampleRate

Server-wide output sample rate in Hz for both API endpoints. Default: `0`, which keeps the normal model/codec rate. Other values are clamped to `8000`–`48000` and follow the format limits described under [Synthesis Parameters](#synthesis-parameters).

Tsubaki requests override it with `samplerate`; an explicit `0` bypasses the server's rate override for that request. Restart the server after changing this setting in `appsettings.json`.

#### VolumeBoosterDb

Applies a fixed gain correction in decibels underneath `DefaultVolume`/`volume`. It is intended as a baseline calibration for the engine's output rather than a per-request volume preference. A value of `0` disables the correction.

The booster and `volume` are applied together after effects, device profiles, and output resampling, before final peak protection and encoding.
`VolumeBoosterDb` is server-only; use `volume` for per-request adjustments.
`GET /tsbk/server/status` reports the boost and combined default gain.

---

## Piper Voice Models

### Finding Voice Models

All official Piper voices are hosted on HuggingFace:

**[rhasspy/piper-voices on HuggingFace](https://huggingface.co/rhasspy/piper-voices/tree/main)**

Voices are organized by language folder (`en`, `de`, `fr`, `uk`, etc.), then by locale, voice, and quality.

### What to Download

For each voice you need to download exactly **2 files**:

| File          | Extension    | Description                                  |
| ------------- | ------------ | ---------------------------------------------- |
| Model weights | `.onnx`      | The neural network — this is the large file    |
| Model config  | `.onnx.json` | Metadata: sample rate, phonemes, speaker IDs  |

#### How to Download a Voice

1. Browse to your language folder, e.g. [`/en`](https://huggingface.co/rhasspy/piper-voices/tree/main/en)
2. Navigate into a voice subfolder (e.g. `en_US/lessac/medium/`)
3. Download both files: `en_US-lessac-medium.onnx` and `en_US-lessac-medium.onnx.json`
4. Place both files into the `Model/` folder next to the executable

> Keep the matching pair together: the selected Piper voice needs both its `.onnx` weights and accompanying `.json` configuration.

### Available Quality Tiers

Most voices come in multiple quality levels. Higher quality = larger model and higher memory usage:

| Quality  | Approx. Size | Notes                             |
| -------- | ------------ | ----------------------------------- |
| `x_low`  | ~5 MB        | Fast, lower fidelity               |
| `low`    | ~15 MB       | Good for low-end hardware          |
| `medium` | ~60 MB       | Recommended for most use cases     |
| `high`   | ~130 MB      | Best quality, requires more memory |

> **For voice cloning, prefer a 22,050 Hz model.** Sample rate depends on the specific voice, not only its quality tier: `hfc_female/medium` is 22,050 Hz. Check the voice model card or `.onnx.json` before choosing a model. At lower sample rates, cloning may produce more audible artifacts.

---

## Installation & Model Management

### Adding a Piper Model

The server features a highly flexible model discovery system. There are **3 ways** to specify the path to your `.onnx` and `.json` files:

#### Option A — Out of the Box (Recommended)

Place your model files into the `Model/` folder exactly next to the compiled executable. The server will automatically find them on startup.

#### Option B — Change Directory

If you store models on a different drive, open `appsettings.json` and change the `ModelDirectory`:

```json
"ModelSettings": {
  "ModelDirectory": "D:\\AI_Models\\Piper",
  "ExactModelFilePath": "",
  "ExactConfigFilePath": "",
  "Speaker": ""
}
```

`Speaker` selects a speaker only for multi-speaker Piper models. Set it to a key from the model's `speaker_id_map` (for example, `"3922"`). Leave it empty to use the model's first available speaker. If the configured key is not found, Tsubaki also falls back to the first available speaker. The setting is ignored for single-speaker models.

#### Option C — Exact File Paths (Advanced)

If your files have custom names or are scattered across the system, you can specify exact paths:

```json
"ModelSettings": {
  "ExactModelFilePath": "C:\\Models\\voice.onnx",
  "ExactConfigFilePath": "D:\\Configs\\voice_config.json"
}
```

> **Windows users:** When writing absolute paths in JSON, you must use double backslashes (`\\`).

### Fallback Model Settings

The normal model paths above remain the primary source. These settings only control the fallback used when no usable configured or local Piper model can be loaded:

```json
"ModelSettings": {
  "FallbackModelUrl": "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx",
  "FallbackConfigUrl": "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json",
  "AutoDownloadFallbackModel": false
}
```

| Parameter | Purpose |
| --------- | ------- |
| `FallbackModelUrl` | URL of the fallback Piper `.onnx` model. |
| `FallbackConfigUrl` | URL of the matching Piper model configuration. |
| `AutoDownloadFallbackModel` | `false` asks before downloading a required fallback during a normal interactive launch. `true` downloads it automatically without a prompt; Docker enables this for non-interactive startup. |

Downloaded fallback files are cached and reused on later starts.

> `ModelSettings.DownloadTimeoutSeconds` sets the timeout for response headers and download inactivity for Piper fallback and OpenVoice files in seconds (`180` by default; `0` or a negative value disables it).

---

## Building From Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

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

Requires the .NET 10 SDK. Build or publish `ONNX_Runner.csproj` for the server;
building `ONNX_Runner.sln` also compiles the separate test runners. See
[Tests/README.md](Tests/README.md) for their purpose, prerequisites, and commands.
Tests are excluded from the server's compiled and published files.

The Windows and Linux publish commands bundle managed libraries into the
`TsubakiTTS` executable and include the .NET runtime. Native libraries, models,
configuration, and web assets remain alongside it. Use a fresh output directory
when switching from an older publish layout.

Tsubaki provides several build variants for different hardware configurations. You can build a **Lightweight CPU-only** version, or enable **WebGPU, DirectML, or CUDA** for hardware-accelerated configurations, especially voice cloning.

> **Which version should I choose?** Use **CPU-only** for base Piper synthesis.
> For OpenVoice cloning, **WebGPU** provides GPU acceleration on Windows and Linux;
> DirectML is an alternative on Windows, and CUDA supports NVIDIA GPUs on Linux.

#### 1. Windows (WebGPU + CPU) — Recommended for Voice Cloning

Uses WebGPU to accelerate Piper synthesis and OpenVoice voice cloning.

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

Uses WebGPU through Vulkan to accelerate Piper synthesis and OpenVoice voice cloning. A working Vulkan driver is required; if GPU initialization fails, the affected model falls back to CPU.

```bash
dotnet publish ONNX_Runner.csproj -c Release -r linux-x64 -p:UseWebGpu=true --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-linux-x64-webgpu
```

#### 5. Linux (Lightweight: CPU Only) — Recommended for Base TTS

```bash
dotnet publish ONNX_Runner.csproj -c Release -r linux-x64 -p:CpuOnly=true --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-linux-x64-cpu
```

#### 6. Linux (CUDA + CPU) — Advanced Users Only

Builds the NVIDIA CUDA version. See the Linux Deployment section for strict hardware and software requirements:

```bash
dotnet publish ONNX_Runner.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./bin/publish/tsubaki-tts-engine-linux-x64-cuda
```

#### 7. Docker (Lightweight CPU)

The provided `Dockerfile` is pre-configured to build the lightweight CPU version to keep your container small and stable:

```bash
docker-compose up --build -d
```


### Packaging a Binary Release

For a downloadable release with license notices, run this command from
`ONNX_Runner`. Regular users can use the ready-made release above.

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
`Publish-Licensed/<timestamp>/`. The script checks the required Piper model
and release notices before publishing.

Upload the corresponding-source package once alongside the binary ZIPs. It is
kept separate so the same source archive is not duplicated inside every build.

---

## Docker & Linux Deployment

### Docker (Recommended for Servers)

The provided `docker-compose.yml` and `Dockerfile` are highly optimized and pre-configured to build the **Lightweight CPU** version. All native dependencies are handled automatically:

```bash
docker-compose up --build -d
```

Docker Compose mounts `Model/`, `Cloner/`, and `Voices/` from the project directory, so downloaded models and voice data persist there between container recreations. The Docker image enables `ModelSettings__AutoDownloadFallbackModel=true` and disables `StartupSettings__OpenBrowserOnStart`, so a missing fallback model can be recovered without an interactive prompt and no browser is launched inside the container.

### Bare-Metal Linux (CPU)

For bare-metal Linux, **eSpeak NG is required** for phonemization. LAME is optional and only needed for `mp3` and `b64_json`; without it, `wav`, `flac`, `opus`, `aac`, and `pcm` remain available.

```bash
sudo apt-get update
sudo apt-get install -y espeak-ng
sudo apt-get install -y libmp3lame0   # optional, but recommended for MP3 client compatibility
```

Tsubaki detects these native libraries at startup and reports which audio formats are available.

### Bare-Metal Linux (CUDA GPU) — Not Recommended

Tsubaki supports NVIDIA CUDA acceleration on Linux. For a first deployment, use CPU-only for base Piper synthesis or WebGPU for GPU-accelerated cloning. CUDA is an advanced option for hosts with a compatible NVIDIA runtime stack.

- **Larger Runtime Bundle:** The CUDA provider adds native libraries; the size difference depends on the ONNX Runtime version and release contents.
- **Host Dependencies:** The matching NVIDIA driver, CUDA, and cuDNN runtimes must be installed separately. Performance and power use depend on the workload and hardware.

For the current CUDA build, the host system must provide:

- NVIDIA Linux driver with CUDA 13.x support
- NVIDIA CUDA 13.x runtime libraries / CUDA Toolkit 13.x
- NVIDIA cuDNN 9.x for CUDA 13

CUDA and cuDNN libraries must also be discoverable by the Linux dynamic linker, typically through the system library path or `LD_LIBRARY_PATH`.

> If CUDA or cuDNN is missing, incompatible, or cannot be loaded, the ONNX Runtime CUDA provider may fail to initialize and Tsubaki will fall back to CPU execution.

---

## Server Configuration (appsettings.json)

Edit `appsettings.json` and restart the server. Start with [Essential Settings](#essential-settings);
the sections below explain additional controls and tuning.

---

### Phonemizer & Language Settings

#### Cross-Language Pronunciation

Tsubaki approximates other languages with the active Piper voice. It selects eSpeak
pronunciation rules automatically or follows the request's `language`, then maps
unsupported sounds to the model's phoneme inventory. Foreign speech can retain an
accent or lose distinctions the model cannot produce.

`text → language selection → target-language phonemes → model phoneme adaptation → Piper`

#### Inline Phoneme Input

Tsubaki can also accept phonemes directly inside normal input text.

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

#### Language Detection Configuration

`PhonemizerSettings` controls automatic pronunciation-language routing. The Piper model's language is always included; `SupportedLanguages` adds statistical candidates.

```json
"PhonemizerSettings": {
  "SupportedLanguages": ["en", "es", "fr"],
  "UseLanguageDetector": true
}
```

- `UseLanguageDetector: true` keeps automatic routing enabled. With **two or more distinct recognized languages**, it loads Lingua for statistical comparison.
- With fewer than two candidates, including `SupportedLanguages: []`, it starts **without Lingua**. Compatible scripts use the model language; other scripts use existing letter hints and script defaults. Han routes to Mandarin and Hiragana/Katakana to Japanese in both modes.
- `UseLanguageDetector: false` disables both statistical detection and automatic script routing. A per-request `language` can still select pronunciation explicitly.

Keep the candidate list limited to expected languages. Base codes (`"en"`, `"uk"`, `"fr"`) and eSpeak dialect tags (`"en-us"`, `"fr-ca"`) are accepted; duplicates and aliases count as one statistical language. Unknown codes add no Lingua candidate. Omitted values retain defaults; restart after configuration changes.

<details>
<summary><strong>Advanced: How language detection works and how to tune it</strong></summary>

Add only the tuning values you want to change inside `PhonemizerSettings`.
This complete example shows the defaults:

```json
"PhonemizerSettings": {
  "SupportedLanguages": ["en", "es", "fr"],
  "UseLanguageDetector": true,
  "LocalWinnerProbabilityFloor": 0.50,
  "LocalWinnerMarginFloor": 0.08,
  "ReliabilityProbabilityThreshold": 0.50,
  "ForeignValidationMaxLetters": 5,
  "MaxBonusMultiplier": 0.60,
  "BonusMinLetterCount": 8,
  "BonusMaxLetterCount": 32,
  "MixedLanguageOverrideThreshold": 0.85,
  "MinSentenceLengthForOverride": 20
}
```

Ordinary text around technical spans shares one analysis phrase until punctuation, quotes, or a script change separates it. Technical syntax adds no statistical votes.

With Lingua available, a local winner must pass the raw confidence and margin floors, plus short-foreign validation when applicable. Accepted local evidence takes priority. Otherwise, compatible sentence context may resolve a short phrase; remaining ambiguity uses scoring with the model-language bonus.

The model-language bonus and short-foreign validation require a compatible script.

| Parameter | Default | Effect |
| --- | --- | --- |
| `LocalWinnerProbabilityFloor` | `0.50` | Minimum raw winner confidence (`>=`). Raise it to require stronger independent local evidence. |
| `LocalWinnerMarginFloor` | `0.08` | Minimum raw winner confidence minus runner-up confidence (`>=`). Raise it to reject closer contests. |
| `ReliabilityProbabilityThreshold` | `0.50` | An ambiguous winner can supply neighboring technical context only when its raw confidence is **strictly greater** (`>`). Raising it restricts inheritance; it does not change the prose language already selected. |
| `ForeignValidationMaxLetters` | `5` | At or below this letter count, a foreign winner must also beat the model's boosted score. Raising it checks longer foreign fragments; `0` disables this check, while the final scoring bonus remains active. |
| `MaxBonusMultiplier` | `0.60` | Maximum model-language score bonus: `0.60` means up to ×1.6. Higher values discourage short foreign switches. |
| `BonusMinLetterCount` | `8` | Full bonus at or below this letter count. Raising it extends the full bonus to longer fragments. |
| `BonusMaxLetterCount` | `32` | No bonus at or above this count; the bonus decreases linearly between the two limits. Raising it extends the bonus tail and sentence-override eligibility. |
| `MixedLanguageOverrideThreshold` | `0.85` | Minimum whole-sentence confidence for overriding an ambiguous compatible phrase. Raising it restricts overrides; above `1.0` disables them. |
| `MinSentenceLengthForOverride` | `20` | Minimum whole-sentence letter count before sentence context is evaluated. Raising it requires longer context; lowering it allows shorter sentences to influence ambiguous fragments. |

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

Enable `Debug` logging for `ONNX_Runner` and inspect `LANG-DEBUG` lines: `LOCAL DETECTOR` means accepted local evidence, `SENTENCE OVERRIDE` means sentence inheritance, and `AMBIGUOUS LOCAL` means adjusted scoring. Start with defaults, change one parameter at a time, restart, and repeat the same ordinary and foreign examples. An accepted local winner is unaffected by sentence tuning; the model bonus affects it only through short-foreign validation when that check applies.

A script does not uniquely identify a language. Without statistical comparison, same-script prose uses the model language, and romaji remains Latin rather than automatically becoming Japanese. Short names and mixed-language phrases can remain ambiguous; pass `language` when it is known.

Routing selects eSpeak pronunciation rules, while the Piper model retains its voice. Missing phonemes are adapted to the model inventory, so foreign speech may retain an accent.

</details>

---

### Network & Access

- **`Kestrel > Endpoints > Http > Url`** — Defines the HTTP listening address and port. The shipped `http://+:5045` binds port `5045` on all network interfaces.

- **`StartupSettings > OpenBrowserOnStart`** — Attempts to open the Web Dashboard after startup (default: `true`). Set `false` for services, headless use, or manual opening at `http://localhost:5045`. Linux skips this without a graphical session; Docker disables it.

- **`CorsSettings`** — Controls which browser origins are allowed to call Tsubaki through CORS. `"AllowAnyOrigin": true` is convenient for a trusted local setup. Setting it to `false` restricts browser-origin requests to `"AllowedOrigins"`. CORS is not authentication or a firewall and does not prevent direct HTTP clients from reaching an exposed server.

- **`ApiSettings > MaxTextLength`** — Limits input length for synthesis and phonemization, counting complete characters, including combined emoji. Longer input is safely truncated; `0` (default) means unlimited.

---

### Text Processing

- **`ChunkerSettings`** — Controls sentence chunking and the optional low-latency first split. Normal text is split at sentence boundaries; `MaxChunkLength` is only an emergency cap for unusually long single sentences.

```json
"ChunkerSettings": {
  "MaxChunkLength": 200,
  "EarlySplit": true,
  "SentencePauseSeconds": 0.3
}
```

- **`MaxChunkLength`** — Emergency chunk size for unusually long sentences, counting complete characters, including combined emoji. Splits text without discarding it. Default: `200`; `0` or a negative value uses this default. Protected technical or phonetic units may exceed the limit.
- **`EarlySplit`** — allows one conservative clause-level split before the first audio chunk to reduce time to first audio; normal sentence chunking resumes immediately afterward. This can slightly change the rhythm or intonation of the first sentence. It is mainly useful when low latency matters; for non-streaming output there is usually little benefit to enabling it. `/tsbk/audio/speech` can override it per request with `early_split`.
- **`SentencePauseSeconds`** — pause added after completed sentence boundaries and explicit ordered-list markers. Early and emergency continuation chunks do not receive this artificial sentence pause.

- **Technical text** — Reads supported symbols by name in identifiers, URLs, emails,
  paths, and attached operators. Ordinary punctuation and numbers keep normal reading.
- **`PhonemizerSettings.ReadEmojis`** — `true` (default) reads supported emoji names;
  `false` skips emoji in all text. Unsupported emoji are skipped, preserving surrounding punctuation.

Symbol and emoji names use the model's language and dialect, regardless of the request's
`language`. Emoji do not create sentence boundaries or language switches.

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
A lexical hyphen or apostrophe alone does not classify a word as technical. Non-emoji
supplementary symbols and whitespace-separated code constructs are outside this character-name heuristic.

</details>

---

### Resource Management

- **`HardwareSettings`** — Sets concurrency and queue limits for synthesis and standalone phonemization, and handles hardware routing. **For home use, you can leave the defaults.**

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

| Parameter                 | Description                                                                                                                                                                                                                                                                                                                                                                                                            |
| -------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `MaxConcurrentGpuRequests` | Maximum simultaneous GPU requests; also caps GPU cloning chunks across requests. CUDA uses shared sessions; DirectML and WebGPU keep fixed-size session pools. Raising the pool size increases VRAM use. |
| `MaxConcurrentCpuRequests` | Maximum concurrent CPU generation requests; also caps CPU cloning chunks across requests. `0` or a negative value derives the limit from available logical processors and `OnnxSettings.Cpu.IntraOpNumThreads`. If intra-op threads are automatic (`0`), the limit is one. |
| `PiperGpuDeviceId`         | Hardware index (starting at `0`) of the GPU used to execute the base Piper neural network. |
| `OpenVoiceGpuDeviceId`     | Hardware index (starting at `0`) of the GPU used for OpenVoice. See the WebGPU note below. |
| `ForcePiperToCpu`          | Forces base Piper synthesis onto the CPU, including in GPU builds. Default: `true`. |
| `PhonemizeSlots`           | Maximum active requests to `/tsbk/audio/phonemize` across all clients. Defaults to two slots. Values below one use one slot. |
| `PhonemizeQueueLimit`      | Maximum waiting requests to `/tsbk/audio/phonemize` across all clients. |
| `SynthesisQueueLimit`      | Maximum waiting requests across both speech endpoints and all clients. |

Both queue limits default to `0`. A value of `0` or less disables the queue limit. Set a positive limit, for example `16` for phonemization and `64` for synthesis, to return HTTP `429` when another request needs to wait and its queue is full. Slot limits and per-IP quotas still apply.

> **WebGPU note:** Models running on WebGPU share one GPU within a server process. If cloning is enabled and their configured GPU IDs differ, Piper runs on CPU with a startup warning; OpenVoice keeps its configured GPU selection. WebGPU's adapter order may differ from DirectML.

- **`RateLimitSettings`** — Provides basic per-IP request throttling by limiting how many requests are accepted within a fixed time window and how many excess requests may queue. It helps control accidental or abusive request bursts, but it is not a substitute for a reverse proxy, firewall, or network-level DDoS protection on a public deployment.

```json
"RateLimitSettings": {
  "PermitLimit": 20,
  "WindowSeconds": 10,
  "QueueLimit": 5
}
```

> Standalone phonemization has its own per-IP quota and window queue. The same settings apply to each group. Both speech routes share the standard API quota.

---

### Audio & DSP

- **`ApiSettings > DefaultResponseFormat`** — Sets the default response format for both speech endpoints (default: `mp3`), useful for clients that omit `response_format`. The server validates it at startup and falls back to WAV if the configured format is invalid or unavailable, such as MP3 without LAME. A valid `response_format` supplied in a request takes precedence; unavailable requested formats still return an error.

- **`EffectsSettings`** — Server-wide default equalizer profiles, character effect, and spatial environment, automatically applied to every request unless overridden by a custom client. See *Server-Side DSP Defaults* above for why this matters specifically for OpenAI-compatible clients.

- **`DspSettings`** — Controls the low-pass cleanup filter used on cloned output, server-wide default pitch, volume, and output sample rate, and the fixed `VolumeBoosterDb` gain correction. This lets you calibrate the engine's baseline output once while keeping `DefaultVolume`/`volume` available for playback-level control.

- **`ClonerSettings`** — Server defaults for cloning strength, OpenVoice conversion stability, and reference-audio loudness normalization. See *Fine-Tuning Cloning Behavior* and *Cloned Voice Volume* above.
- **`EnableCloning`** — Enables or disables OpenVoice voice cloning. Leave it `true` to use voices stored in the `Voices/` folder; when enabled, those voices are discovered automatically at server startup and appear in the Web Dashboard voice list.

---

## ONNX Runtime Optimization

This section provides low-level ONNX Runtime execution settings. CPU and GPU paths use independent threading and memory profiles because their workloads have different requirements. The shipped values are conservative defaults for Tsubaki's tested workload. **If you are not tuning performance, leave this section unchanged.**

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

| Parameter             | Description                                                                                                                                                                                                                                                                                                                        |
| --------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `IntraOpNumThreads`   | Threads used for matrix math within a single neural network node. `0` lets ONNX Runtime choose the thread count automatically. The `Cpu` profile defaults to `4` to balance per-request throughput with concurrent requests; the `Gpu` profile defaults to `1`. |
| `InterOpNumThreads`   | Thread budget for parallel execution across graph nodes. Tsubaki ships with `1`, which is the recommended value for its Piper/OpenVoice workload. Higher values are mainly relevant with parallel graph execution and can add contention rather than improve latency. |
| `EnableMemoryPattern` | Enables ONNX Runtime's memory-pattern optimization, allowing compatible repeated graph executions to reuse planned memory layouts and reduce allocation overhead. The benefit depends on the model and input shapes; no fixed latency improvement is guaranteed. |
| `EnableCpuMemArena`   | Enables ONNX Runtime's native CPU memory arena for tensor allocations. It can reduce repeated native allocation overhead, but it does **not** bypass the C# garbage collector for the rest of Tsubaki; managed buffers are optimized separately. The shipped GPU profile keeps it disabled. |
| `ExecutionMode`       | Selects sequential or parallel ONNX graph execution. Tsubaki ships with `"Sequential"`, which is the tested and recommended mode for its Piper/OpenVoice workload. |

### Concurrency & CPU Bottlenecks

The TTS engine and API are fully thread-safe and natively support concurrent HTTP requests. Two settings control CPU concurrency:

- `OnnxSettings.Cpu.IntraOpNumThreads` controls the thread budget used by one inference request. `0` lets ONNX Runtime choose automatically.
- `HardwareSettings.MaxConcurrentCpuRequests` controls how many CPU generation requests may run at once. A fixed value is an explicit cap. `0` or a negative value lets Tsubaki derive the limit from the available logical processors and the configured `IntraOpNumThreads`; when `IntraOpNumThreads` is `0`, the automatic request limit is conservatively `1`.

The shipped defaults (`IntraOpNumThreads: 4`, `MaxConcurrentCpuRequests: 2`) are intended as a balanced home-use configuration.

**Handling High-Load Environments:**

- **Option A (Lowest Latency, single user):** Keep `MaxConcurrentCpuRequests: 1` and tune `IntraOpNumThreads` for the best single-request latency.
- **Option B (More simultaneous users):** Lower `IntraOpNumThreads` to `1` or `2` and raise `MaxConcurrentCpuRequests`, or set `MaxConcurrentCpuRequests: 0` to let Tsubaki derive a concurrency limit automatically.

GPU threading and its concurrency ceiling are configured via `OnnxSettings.Gpu` and `HardwareSettings.MaxConcurrentGpuRequests`.

---

## API Endpoints

The paths below are relative to the server's base URL (`http://localhost:5045` by default).

**OpenAI-compatible:**

| Method | Endpoint          | Description                     |
| ------ | ----------------- | -------------------------------- |
| `POST` | `/v1/audio/speech` | Main TTS endpoint                |
| `GET`  | `/v1/models`       | OpenAI-compatible model listing  |
| `GET`  | `/v1/models/{id}`  | OpenAI-compatible model by ID    |
| `GET`  | `/v1/health`       | Liveness, version, and synthesis readiness |

**Tsubaki Endpoint:**

| Method | Endpoint                   | Description                                        |
| ------ | -------------------------- | --------------------------------------------------- |
| `POST` | `/tsbk/audio/speech`       | Main TTS endpoint, full parameter set               |
| `POST` | `/tsbk/audio/phonemize`    | Text phonemization (for diagnostics)                |
| `GET`  | `/tsbk/audio/voices`       | List available voices                               |
| `GET`  | `/tsbk/audio/equalizers`   | List available playback-profile IDs                 |
| `GET`  | `/tsbk/audio/effects`      | List available DSP effects                          |
| `GET`  | `/tsbk/audio/environments` | List available acoustic environments                |
| `GET`  | `/tsbk/server/status`      | Version, initialized capabilities, and current defaults |

`/tsbk/server/status` distinguishes configured settings from initialized capabilities.

| Field | Meaning |
| --- | --- |
| `service`, `version` | Engine name and compiled version. Health and status use the version declared in `ONNX_Runner.csproj`. |
| `status`, `synthesisReady` | `ready` / `true` when the base Piper and phonemizer pipeline is initialized; otherwise `degraded` / `false`. A degraded process can answer HTTP requests but cannot synthesize. |
| `voiceCloning.enabled`, `voiceCloning.available` | Requested configuration versus an initialized cloning pipeline with its base fingerprint. Use `available` when deciding whether to offer cloning. |
| `availableVoices` | Voices loaded and usable at startup. Empty without a synthesis pipeline; only `piper_base` when cloning is unavailable. `/tsbk/audio/voices` uses the same list. Adding a fingerprint requires a restart. |
| `language.autoDetectEnabled`, `language.detectionMode` | Configured routing switch and actual mode: `lingua`, `model_script`, `disabled`, or `unavailable`. `model_script` means automatic script routing without statistical comparison. |
| `language.supportedLanguages`, `language.detectionLanguages` | Configured extra candidates versus distinct recognized runtime candidates, including the model language. Aliases and dialect duplicates count once. Script fallbacks can still handle scripts outside this candidate list. |
| `language.tuning` | The nine effective detector tuning values, using camelCase field names. Their effects are explained under [Language Detection Configuration](#language-detection-configuration). |
| `chunking` | Effective `earlySplit`, `maxChunkLength`, and `sentencePauseSeconds` defaults. |
| `dsp.defaultSampleRate` | Configured output sample rate in Hz; `0` keeps the normal model/codec rate. The actual rate for a speech response is given by `X-Audio-Sample-Rate`. |
| `dsp.volumeBoosterDb`, `dsp.defaultTotalGainDb` | Configured gain boost and combined default gain in dB; the latter is `null` when default volume is muted. |
| `effects.defaultEqualizer` | Configured server-default profile array. `[]` or `null` disables the default equalizer. |
| `effects.enabled` | Master switch for equalizer profiles, character and spatial effects. |
| `streaming`, `formats` | Streaming defaults and currently available output formats. WAV remains buffered. |

**Universal:**

| Method | Endpoint  | Description         |
| ------ | --------- | -------------------- |
| `GET`  | `/health` | Liveness, version, and synthesis readiness |

Both health routes return HTTP `200` with `status: "ok"` while the process responds,
including when no model is loaded. Check `synthesisReady` before sending speech
requests; the response also includes `service`, `version`, and a UTC `timestamp`.

### Swagger UI

A detailed Swagger UI with every parameter (Pitch, Volume, NoiseScale, CloneIntensity, etc.) is available at:

```
http://localhost:5045/swagger
```

Swagger is enabled in Development mode.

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
see `LICENSE`. Bundled components and voices retain their own licenses and
attribution, listed in `THIRD_PARTY_NOTICES.txt` and `VOICE_PROVENANCE.txt`.
The included `hfc_female` model is documented separately in
`Model/MODEL_PROVENANCE.txt`; its training dataset has noncommercial terms.
For binary releases, use the [packaging helper](#packaging-a-binary-release)
to include notices and make the corresponding source available separately.

A link back to this repository in your credits is appreciated.
