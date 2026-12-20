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

**Get started**

- [Quick Start](#quick-start)
- [Essential Settings](#essential-settings)
- [Web Dashboard](#web-dashboard)
- [Download](#download)

**Use Tsubaki**

- [OpenAI API Compatibility](#openai-api-compatibility)
- [Tsubaki Request Parameters](#tsubaki-endpoint)
- [API Endpoints](#api-endpoints)
- [Real-Time Streaming](#real-time-streaming)
- [Voice Cloning](#voice-cloning-openvoice-v2)

**Configure and deploy**

- [Server Configuration](#server-configuration-appsettingsjson)
- [Model Management](#installation--model-management)
- [Language Tuning](#language-detection-configuration)
- [Text Processing](#text-processing)
- [DSP Defaults](#server-side-dsp-defaults)
- [Available Effects](#available-effects)
- [Available Environments](#available-environments)
- [Equalizer Profiles](#available-equalizer-profiles)
- [ONNX Runtime Optimization](#onnx-runtime-optimization)
- [Building From Source](#building-from-source) and [Tests](Tests/README.md)
- [Docker & Linux Deployment](#docker--linux-deployment)

---

## Quick Start

### 1. Download the Release

Download the build for your OS from [GitHub Releases](https://github.com/MrHryhorii/SmartStack/releases) and extract the complete ZIP. The CPU build is the simplest choice for a first run and base Piper speech.

---

### 2. Add a Piper Voice Model (Optional)

The release includes a default Piper voice. To use a different one, download its matching `.onnx` and `.onnx.json` files from [Piper voices](https://huggingface.co/rhasspy/piper-voices/tree/main). Put both files in `Model/` next to the executable. Use [exact file paths](#option-c--exact-file-paths-advanced) if you keep several models and want to select a particular pair.

If Tsubaki cannot load a Piper model, it can use the configured [fallback model](#fallback-model-settings). An interactive launch asks before downloading missing fallback files unless automatic downloads are enabled.

---

### 3. Run the Server

With voice cloning enabled, the first launch can download missing OpenVoice models and create the voice fingerprints. For a Piper-only setup, set `ClonerSettings.EnableCloning` to `false` in `appsettings.json` first.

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

## Download

**[Tsubaki TTS Engine packaged builds (GitHub Releases)](https://github.com/MrHryhorii/SmartStack/releases)**

Direct Plug-and-Play binary downloads for Windows and Linux. Includes pre-configured base models and cloneable voices.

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

This example requests MP3. On a build without LAME, use `"response_format": "wav"` and save it as `speech.wav`.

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

| Field | Type | If omitted | Behavior |
| --- | --- | --- | --- |
| `model` | string | Active Piper model | Compatibility field. The server always uses its loaded Piper model, regardless of the requested name. |
| `input` | string | Required | Text to synthesize. |
| `voice` | string/object | `"piper_base"` | Loaded voice ID, for example `"John"`. `/v1` also accepts `{ "id": "John" }`. |
| `response_format` | string | `ApiSettings.DefaultResponseFormat` after startup validation | `mp3`, `wav`, `opus`, `flac`, `aac`, `pcm`, or `b64_json`. MP3 and Base64 JSON require LAME. |
| `instructions` | string | No effect | Accepted and ignored for OpenAI compatibility. Speech uses the selected voice and synthesis settings. |
| `speed` | float | `1.0` | Speech speed multiplier. |
| `stream_format` | string | `"audio"` | `"audio"` uses the normal audio or JSON body. `"sse"` uses Server-Sent Events. |
| `stream` | bool | `StreamSettings.EnableStreaming` | Tsubaki extension that selects when the response is delivered. See [Real-Time Streaming](#real-time-streaming). |

The [Tsubaki endpoint](#tsubaki-endpoint) uses the same core fields and formats. It adds per-request language, DSP, and cloning controls.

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

## Tsubaki Endpoint

Tsubaki also exposes `/tsbk/audio/speech` for full per-request control. It uses the same synthesis engine and [core request fields](#standard-parameters). It adds DSP, spatial environments, pitch and volume, cloning controls, language routing, pronunciation variance, and synthesis chunk control.

Only `input` is required; omitted optional fields fall back to their engine or server defaults. Use `/v1/...` for OpenAI-shaped clients and `/tsbk/...` when you want Tsubaki-specific controls.

### Full Request Example

The example uses a locally loaded voice named `John`. Use a string voice ID for this endpoint, or `"piper_base"` for the base Piper voice.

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

| Parameter | Type | If omitted | Behavior |
| --- | --- | --- | --- |
| `equalizer` | string[] | `EffectsSettings.DefaultEqualizer` | Ordered [playback profile IDs](#available-equalizer-profiles). Only the first 16 entries are considered. Unknown IDs are ignored. |
| `effect` | string | `EffectsSettings.DefaultEffect` | [Character effect](#available-effects). Use `"None"` to bypass this layer. |
| `effect_intensity` | float | `EffectsSettings.DefaultIntensity` | `0.0` bypasses the character effect. `1.0` applies its full strength. |
| `environment` | string | `EffectsSettings.DefaultEnvironment` | [Spatial environment](#available-environments). Use `"None"` to bypass this layer. |
| `environment_intensity` | float | `EffectsSettings.DefaultEnvironmentIntensity` | Spatial effect strength, from `0.0` to `1.0`. The shipped default is `0.25`. |
| `extend_reverb_tail` | bool | `EffectsSettings.ExtendReverbTailOnFinish` | Lets spatial echoes and reverb decay after speech. See [Reverb Tail Extension](#reverb-tail-extension). |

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

| Parameter | Type | If omitted | Behavior |
| --- | --- | --- | --- |
| `samplerate` | int | `DspSettings.DefaultSampleRate` | Output rate in Hz. `null` also inherits the server rate. `0` keeps the normal model/codec rate. Other values are clamped to `8000`–`48000`. |
| `early_split` | bool | `ChunkerSettings.EarlySplit` | Allows one conservative first-clause split for earlier audio. Later chunks follow normal sentence boundaries. It can change first-sentence intonation. |
| `language` | string | Automatic routing | Forces an eSpeak language/dialect such as `"uk"` or `"fr-ca"`. `"auto"` uses configured detection and fallback routing. |
| `pitch` | float | `DspSettings.DefaultPitch` | Pitch multiplier. `1.0` preserves the original pitch scale. |
| `volume` | float | `DspSettings.DefaultVolume` | Output volume multiplier. `1.0` preserves the volume multiplier. Final peak protection applies. |
| `noise_scale` | float | Piper model's `inference.noise_scale` | Pronunciation and intonation variance. `null` also inherits the model value. The bundled `hfc_female` model uses `0.667`. |
| `noise_w` | float | Piper model's `inference.noise_w` | Phoneme duration and rhythm variance. `null` also inherits the model value. The bundled `hfc_female` model uses `0.8`. |

Resampling is applied after effects and voice cloning, before output encoding.
Lower sample rates reduce high-frequency detail; increasing the rate does not restore it.

> **Format limits:** WAV, PCM, and FLAC use the requested rate within the allowed range. MP3, AAC, and the MP3 inside `b64_json` use the nearest supported codec rate. Opus uses the nearest supported encoder rate; Ogg Opus is reported as `48000` Hz regardless of its encoder input rate. Use the response's `X-Audio-Sample-Rate` header for the actual output rate.

### Cloning Parameters

| Parameter | Type | If omitted | Behavior |
| --- | --- | --- | --- |
| `clone_intensity` | float | `ClonerSettings.CloneIntensity` | [Blend between the Piper and target voices](#fine-tuning-cloning-behavior). |
| `tone_temperature` | float | `ClonerSettings.ToneTemperature` | [OpenVoice conversion variation](#fine-tuning-cloning-behavior), passed as `tau`. |
| `low_pass_q_factor` | float | `DspSettings.LowPassQFactor` | [Low-pass response near the cutoff](#lowpassqfactor), from `0.1` to `1.0` for cloned voices. |

> Tsubaki-specific controls can be changed per utterance, so agents can vary synthesis and acoustic context without changing server configuration.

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

### Streaming Settings

`StreamSettings` controls the default delivery timing and how often the server sends available audio. These are the shipped values.

```json
"StreamSettings": {
  "EnableStreaming": true,
  "FlushAfterEachSentence": true,
  "MinChunkSizeKb": 8
}
```

| Parameter | Default | Behavior |
| --- | --- | --- |
| `EnableStreaming` | `true` | Sends available audio during synthesis when the request omits `stream`. An explicit request value takes precedence. |
| `FlushAfterEachSentence` | `true` | Flushes after each completed internal audio chunk, including the `EarlySplit` first chunk, to reduce playback latency. |
| `MinChunkSizeKb` | `8` | Target buffer size in KiB before sending available encoded data. End-of-chunk flushing can send a smaller buffer. |

> Tsubaki buffers WAV to write the final file size into its header. SSE can frame the completed WAV. `mp3`, `opus`, `flac`, `aac`, `pcm`, and `b64_json` can stream progressively.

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
| `POST` | `/tsbk/audio/phonemize`    | Adapt text pronunciation to the active model's phoneme inventory |
| `GET`  | `/tsbk/audio/voices`       | List available voices                               |
| `GET`  | `/tsbk/audio/equalizers`   | List available playback-profile IDs                 |
| `GET`  | `/tsbk/audio/effects`      | List available DSP effects                          |
| `GET`  | `/tsbk/audio/environments` | List available acoustic environments                |
| `GET`  | `/tsbk/server/status`      | Version, initialized capabilities, and current defaults |

### Phonemize Text

Send an `input` string to inspect the pronunciation the active model can use.

```bash
curl http://localhost:5045/tsbk/audio/phonemize \
  -H "Content-Type: application/json" \
  -d '{"input":"Text to phonemize."}'
```

The JSON response includes the processed `text` and its `phonemes`. The same text-length limit applies as for synthesis. To submit the resulting IPA to a speech request, use the [`[[...]]` input form](#inline-phoneme-input).

### Server Status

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

### Health and Readiness

| Method | Endpoint  | Description         |
| ------ | --------- | -------------------- |
| `GET`  | `/health` | Liveness, version, and synthesis readiness |

Both health routes return HTTP `200` with `status: "ok"` while the process responds,
including when no model is loaded. Check `synthesisReady` before sending speech
requests; the response also includes `service`, `version`, and a UTC `timestamp`.

### Swagger UI

In the Development environment, open [Swagger UI](http://localhost:5045/swagger) to inspect the request schema, including pitch, volume, noise scales, and clone intensity. The OpenAPI document is at [`/openapi/v1.json`](http://localhost:5045/openapi/v1.json).

---

## Voice Cloning (OpenVoice V2)

### Adding a Voice

1. Place a clean voice sample (`.wav`, 5–15 seconds) into the `Voices/` folder.
2. The filename becomes the voice ID: `John.wav` → `"voice": "John"`.
3. Start or restart the server. Tsubaki creates a missing `.voice` fingerprint next to the sample.
4. The new voice is then automatically available by that name in API requests and appears in the Web Dashboard voice list.

> Existing fingerprints are checked only at server startup. A changed `ClonerSettings.ReferenceAudioTargetLufs` or an outdated fingerprint format triggers regeneration when the matching `.wav` is available; without it, a compatible `.voice` is loaded unchanged.

After the fingerprint is created, the source `.wav` can be removed; the `.voice` file is sufficient for using the cloned voice.

Use the voice ID in either speech API:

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

Use `ClonerSettings` to control voice loading, cloning throughput, and the default sound of cloned voices. Tsubaki requests can override `CloneIntensity` and `ToneTemperature` per utterance.

```json
"ClonerSettings": {
  "EnableCloning": true,
  "ParallelChunks": false,
  "CloneIntensity": 1.0,
  "ToneTemperature": 0.7,
  "ReferenceAudioTargetLufs": -23.0
}
```

| Parameter | Default | Behavior |
| --- | --- | --- |
| `EnableCloning` | `true` | Loads the OpenVoice models and discovers usable voices in `Voices/` at startup. Set `false` for base Piper speech. |
| `ParallelChunks` | `false` | Lets one request use free cloning slots for multiple ready chunks. This can shorten long requests and may delay first audio or competing requests. With `false`, each request clones chunks sequentially and the cloning slot count is capped by the synthesis slot count. |
| `CloneIntensity` | `1.0` | Voice blend from `0.0` for base Piper through `0.5` for an even blend to `1.0` for the standard target voice. Values above `1.0` exaggerate the target-to-base difference. Request field `clone_intensity` overrides it. |
| `ToneTemperature` | `0.7` | OpenVoice `tau`. Lower values favor stability, while higher values add variation and may introduce artifacts. `1.0` is standard OpenVoice behavior and the fallback if the key is omitted. Request field `tone_temperature` overrides it. |
| `ReferenceAudioTargetLufs` | `-23.0` | Target integrated loudness in LUFS for reference audio before fingerprint extraction. See [Cloned Voice Volume](#cloned-voice-volume). |

If a clone develops trembling or warbling, try a lower `tone_temperature`. The setting controls variation in OpenVoice conversion.

### Cloned Voice Volume

The perceived loudness of a cloned voice is shaped by **reference loudness normalization**, the **remaining characteristics of the recording**, and the **natural pitch of the cloned voice**.

- **Reference loudness:** Tsubaki measures each reference `.wav`'s integrated loudness in LUFS and normalizes it to `ClonerSettings.ReferenceAudioTargetLufs` before extracting the voice embedding. This reduces the effect of recording level and ignores leading/trailing silence. It cannot recover detail already lost to clipping, so clean recordings are still important.

`-23 LUFS` is the EBU R128 broadcast reference. The important part is consistency: every reference is normalized against the same target, providing a common loudness baseline.

- **Residual recording characteristics:** Loudness normalization matches overall perceived loudness, not every detail of the source recording. Microphone response, room coloration, dynamics, and other characteristics can still influence the resulting clone.
- **Perceived output differences:** Reference normalization makes the input recordings consistent, but it does not force every cloned voice to have the same perceived output loudness. Different voice characteristics and OpenVoice conversion results can still sound brighter, darker, louder, or quieter.

If the cloned voice is still too quiet, adjust `DefaultVolume` or `VolumeBoosterDb` in [`DspSettings`](#default-pitch-volume--sample-rate), or send `"volume"` per request:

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

Tsubaki loads one Piper model and its JSON configuration at startup. Choose one of these three ways to locate the pair.

#### Option A — Out of the Box (Recommended)

Place your model files in `Model/` next to the executable. Directory discovery picks the first ONNX file it finds and looks for `voice.onnx.json`, then `voice.json`. As a last resort it uses the first JSON file and logs a warning. Keep the intended pair together or use exact paths to select a specific pair.

#### Option B — Change Directory

To store models elsewhere, merge these values into `ModelSettings` in `appsettings.json`. Empty exact paths select directory discovery.

```json
"ModelSettings": {
  "ModelDirectory": "D:\\AI_Models\\Piper",
  "ExactModelFilePath": "",
  "ExactConfigFilePath": "",
  "Speaker": ""
}
```

For a multi-speaker model, set `Speaker` to a key from its `speaker_id_map`, for example `"3922"`. With an empty or invalid key, Tsubaki tries the model's valid `default_speaker_id`, then the lowest valid ID in the speaker map, then `0`. Single-speaker models use their own voice.

#### Option C — Exact File Paths (Advanced)

If your files have custom names or are in separate folders, set both exact paths inside the existing `ModelSettings` block. Together they take precedence over directory discovery.

```json
"ModelSettings": {
  "ExactModelFilePath": "C:\\Models\\voice.onnx",
  "ExactConfigFilePath": "D:\\Configs\\voice_config.json"
}
```

> **Windows users:** When writing absolute paths in JSON, you must use double backslashes (`\\`).

### Fallback Model Settings

`ModelSettings` also sets the fallback Piper download and the timeout shared by Piper and OpenVoice downloads. The example shows the full shipped block.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `ModelDirectory` | `"Model"` | Folder for Piper directory discovery. Relative folders are resolved from the executable directory. |
| `ExactModelFilePath` | `""` | Explicit `.onnx` path, used together with `ExactConfigFilePath`. |
| `ExactConfigFilePath` | `""` | JSON path for the model at `ExactModelFilePath`. |
| `FallbackModelUrl` | [`hfc_female` ONNX](https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx) | Download URL for the fallback weights. |
| `FallbackConfigUrl` | [`hfc_female` JSON](https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json) | Download URL for the matching fallback configuration. |
| `AutoDownloadFallbackModel` | `false` | Downloads missing fallback files automatically when `true`. With `false`, interactive launches ask for permission. Docker enables it for non-interactive startup. |
| `DownloadTimeoutSeconds` | `180` | Maximum wait in seconds for response headers or for the next download data. Applies to Piper fallback and OpenVoice downloads. `0` or a negative value disables it. |
| `Speaker` | `""` | Key from a multi-speaker model's `speaker_id_map`. The [speaker selection rules](#option-b--change-directory) apply when it is empty or invalid. |

Tsubaki tries the fallback pair if the primary pair is missing, cannot be read, or fails to initialize. A usable cached pair under `ModelDirectory/Fallback/` is reused, and missing files can be downloaded individually. An omitted URL is empty, and downloads require both URLs. With redirected input, automatic downloading must be enabled before missing files can be fetched.

Tsubaki uses Piper model configurations with `"phoneme_type": "espeak"`. If the selected configuration declares an incompatible phonemizer, startup reports the type before initializing a model session.

---

## Server Configuration (appsettings.json)

Edit `appsettings.json` next to the executable, then restart the server. The settings examples show named blocks within that file. The **Default** columns show the shipped values. Where omission changes the behavior, the reference also explains the value used for a missing key.

Start with [Essential Settings](#essential-settings) for common changes. Use the block for the behavior you want to tune.

| Task | Configuration |
| --- | --- |
| Select a Piper model or control its downloads | [ModelSettings](#fallback-model-settings) |
| Choose pronunciation languages or tune detection | [PhonemizerSettings](#language-detection-configuration) |
| Tune chunks, pauses, or custom reading rules | [Text Processing](#text-processing) |
| Set the listening address, browser startup, or allowed origins | [Network & Access](#network--access) |
| Set the response format or maximum input length | [ApiSettings](#api-settings) |
| Set devices, active slots, or waiting limits | [Resource Management](#resource-management) |
| Tune cloning, audio processing, or streaming | [Audio & DSP](#audio--dsp) |
| Tune the CPU and GPU inference profiles | [ONNX Runtime Optimization](#onnx-runtime-optimization) |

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

`PhonemizerSettings` controls automatic pronunciation-language routing and emoji reading. The Piper model's language is always included. Add the other languages your text is likely to contain to `SupportedLanguages`.

- `UseLanguageDetector: true` keeps automatic routing enabled. With **two or more distinct recognized languages**, it loads Lingua for statistical comparison.
- With fewer than two candidates, including `SupportedLanguages: []`, it starts **without Lingua**. Compatible scripts use the model language; other scripts use existing letter hints and script defaults. Han routes to Mandarin and Hiragana/Katakana to Japanese in both modes.
- `UseLanguageDetector: false` disables both statistical detection and automatic script routing. A per-request `language` can still select pronunciation explicitly.

Use base codes such as `"en"`, `"uk"`, and `"fr"` or eSpeak dialect tags such as `"en-us"` and `"fr-ca"`. Duplicates and aliases count as one statistical language. Lingua uses only recognized codes as candidates. A short list makes same-script choices less ambiguous.

<details>
<summary><strong>Advanced: How language detection works and how to tune it</strong></summary>

The full shipped block includes routing, emoji reading, and the statistical thresholds.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `SupportedLanguages` | `["en", "es", "fr"]` | Additional language candidates. When omitted, the list is empty, and the model's language is still included. |
| `UseLanguageDetector` | `true` | Enables automatic model/script routing and Lingua when at least two recognized candidates are available. |
| `ReadEmojis` | `true` | Reads supported emoji names in the model's language and dialect. `false` skips emoji, including in technical text. |
| `LocalWinnerProbabilityFloor` | `0.50` | Minimum raw winner confidence (`>=`). Raise it to require stronger independent local evidence. |
| `LocalWinnerMarginFloor` | `0.08` | Minimum raw winner confidence minus runner-up confidence (`>=`). Raise it to reject closer contests. |
| `ReliabilityProbabilityThreshold` | `0.50` | An ambiguous winner can supply neighboring technical context only when its raw confidence is **strictly greater** (`>`). Raising it restricts inheritance; it does not change the prose language already selected. |
| `MaxBonusMultiplier` | `0.60` | Maximum model-language score bonus: `0.60` means up to ×1.6. Higher values discourage short foreign switches. |
| `BonusMinLetterCount` | `8` | Full bonus at or below this letter count. Raising it extends the full bonus to longer fragments. |
| `BonusMaxLetterCount` | `32` | No bonus at or above this count; the bonus decreases linearly between the two limits. Raising it extends the bonus tail and sentence-override eligibility. |
| `ForeignValidationMaxLetters` | `5` | At or below this letter count, a foreign winner must also beat the model's boosted score. Raising it checks longer foreign fragments; `0` disables this check, while the final scoring bonus remains active. |
| `MixedLanguageOverrideThreshold` | `0.85` | Minimum whole-sentence confidence for overriding an ambiguous compatible phrase. Raising it restricts overrides; above `1.0` disables them. |
| `MinSentenceLengthForOverride` | `20` | Minimum whole-sentence letter count before sentence context is evaluated. Raising it requires longer context; lowering it allows shorter sentences to influence ambiguous fragments. |

Ordinary text around technical spans shares one analysis phrase until punctuation, quotes, or a script change separates it. Technical syntax adds no statistical votes.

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

Enable `Debug` logging for `ONNX_Runner` and inspect `LANG-DEBUG` lines: `LOCAL DETECTOR` means accepted local evidence, `SENTENCE OVERRIDE` means sentence inheritance, and `AMBIGUOUS LOCAL` means adjusted scoring. Start with defaults, change one parameter at a time, restart, and repeat the same ordinary and foreign examples. An accepted local winner is unaffected by sentence tuning; the model bonus affects it only through short-foreign validation when that check applies.

A script does not uniquely identify a language. Without statistical comparison, same-script prose uses the model language, and romaji remains Latin rather than automatically becoming Japanese. Short names and mixed-language phrases can remain ambiguous; pass `language` when it is known.

Routing selects eSpeak pronunciation rules, while the Piper model retains its voice. Missing phonemes are adapted to the model inventory, so foreign speech may retain an accent.

</details>

---

### Network & Access

#### Listening Address

Use `Kestrel` to change the listening address or port. For a server reachable only from the same machine, use `http://127.0.0.1:5045`.

```json
"Kestrel": {
  "Endpoints": {
    "Http": {
      "Url": "http://+:5045"
    }
  }
}
```

| Parameter | Default | Behavior |
| --- | --- | --- |
| `Endpoints.Http.Url` | `"http://+:5045"` | HTTP address and port. The shipped address listens on every network interface. |

#### Dashboard Startup

`StartupSettings` controls whether Tsubaki opens a browser after warm-up. The dashboard is also available at `http://localhost:5045` with the shipped listening address.

```json
"StartupSettings": {
  "OpenBrowserOnStart": true
}
```

| Parameter | Default | Behavior |
| --- | --- | --- |
| `OpenBrowserOnStart` | `true` | Attempts to open the dashboard after startup. Set `false` for services or manual opening. Linux skips opening without a graphical session. Docker sets this to `false`. |

#### Browser Origins

`CorsSettings` controls cross-origin calls from browsers. The shipped setup allows any origin for local integration. A restricted browser origin list operates alongside network access controls. Direct HTTP clients can reach an exposed server independently of CORS.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `AllowAnyOrigin` | `true` | Allows all browser origins. Set `false` to use `AllowedOrigins`. |
| `AllowedOrigins` | List in the example | Permitted browser origins when `AllowAnyOrigin` is `false`. Use the origin of each frontend, including its scheme and port. An omitted list allows no origins in this mode. |

#### API Settings

`ApiSettings` controls the inherited audio format and the maximum input length. Use it to match clients that leave out the format or to limit how much text one request can submit.

```json
"ApiSettings": {
  "DefaultResponseFormat": "mp3",
  "MaxTextLength": 0
}
```

| Parameter | Default | Behavior |
| --- | --- | --- |
| `DefaultResponseFormat` | `"mp3"` | Audio format inherited by speech requests with a missing or unrecognized `response_format`. Startup resolves an invalid or unavailable default to WAV. |
| `MaxTextLength` | `0` | Maximum input length for speech and phonemization, measured in complete Unicode text elements, including combined emoji. Excess text is truncated at a safe boundary. `0` or less disables this limit. |

An explicit supported `response_format` takes precedence. MP3 and `b64_json` require LAME. If a client explicitly requests either without LAME, it receives HTTP `503` and can retry with WAV or another available format.

---

### Text Processing

`ChunkerSettings` controls where synthesized audio is split and when sentence pauses are added. Normal text is split at sentence boundaries.

```json
"ChunkerSettings": {
  "MaxChunkLength": 200,
  "EarlySplit": true,
  "SentencePauseSeconds": 0.3
}
```

| Parameter | Default | Behavior |
| --- | --- | --- |
| `MaxChunkLength` | `200` | Emergency chunk size for unusually long sentences, counted in complete Unicode text elements. Splits text without discarding it. Values below one use `200`. Protected technical or phonetic units may exceed it. |
| `EarlySplit` | `true` | Allows one conservative clause-level split to produce first audio sooner. Normal sentence chunking resumes afterward. Request field `early_split` overrides it on `/tsbk/audio/speech`. |
| `SentencePauseSeconds` | `0.3` | Pause in seconds after completed sentence boundaries and explicit ordered-list markers. Early and emergency continuation chunks omit this added pause. |

Early splitting is most useful for low-latency streaming and can slightly change the first sentence's rhythm or intonation. Buffered output usually gains little from an earlier internal cut.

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

`HardwareSettings` controls hardware routing, the number of active requests, and how many requests can wait for an active slot. The shipped values suit a local setup.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `MaxConcurrentGpuRequests` | `3` | Active GPU synthesis limit and upper bound for concurrent GPU cloning chunks. Values below one use one slot. CUDA shares sessions. DirectML and WebGPU use fixed-size pools, so a larger pool can increase VRAM use. |
| `MaxConcurrentCpuRequests` | `2` | Active CPU synthesis limit and upper bound for concurrent CPU cloning chunks. `0` or less derives the limit from logical processors and `OnnxSettings.Cpu.IntraOpNumThreads`. When the thread count is automatic (`0`), the automatic request limit is one. |
| `PiperGpuDeviceId` | `0` | Zero-based GPU device index for Piper. |
| `OpenVoiceGpuDeviceId` | `0` | Zero-based GPU device index for OpenVoice. See the WebGPU note below. |
| `ForcePiperToCpu` | `true` | Runs base Piper synthesis on the CPU, including in GPU builds. |
| `PhonemizeSlots` | `2` | Active slots for `/tsbk/audio/phonemize` across all clients. Values below one use one slot. |
| `PhonemizeQueueLimit` | `0` | Maximum waiting phonemization requests across all clients. |
| `SynthesisQueueLimit` | `0` | Maximum waiting synthesis requests across both speech endpoints and all clients. |

The two queue limits count requests waiting for a slot. `0` or less disables the waiting limit. Set a positive value, for example `16` for phonemization or `64` for synthesis, to return HTTP `429` when another request needs to wait and its queue is full. Active slot limits and per-IP quotas apply independently. Missing or invalid limit values use their defaults.

> **WebGPU note:** Models running on WebGPU share one GPU within a server process. If cloning is enabled and their configured GPU IDs differ, Piper runs on CPU with a startup warning; OpenVoice keeps its configured GPU selection. WebGPU's adapter order may differ from DirectML.

- **`RateLimitSettings`** — Provides basic per-IP request throttling by limiting how many requests are accepted within a fixed time window and how many excess requests may queue. It helps control accidental or abusive request bursts, but it is not a substitute for a reverse proxy, firewall, or network-level DDoS protection on a public deployment.

```json
"RateLimitSettings": {
  "PermitLimit": 20,
  "WindowSeconds": 10,
  "QueueLimit": 5
}
```

> Standalone phonemization has its own quota and window queue for each IP. Both speech routes and the model, voice, effects, environments, equalizers, and server status routes share the standard quota for that IP. Both groups use the same `RateLimitSettings` values. The health routes are available independently of the quotas.

---

### Audio & DSP

- [ApiSettings](#api-settings) sets the inherited audio format and input limit.
- [StreamSettings](#streaming-settings) controls progressive delivery and flushing.
- [EffectsSettings](#default-equalizer-effects--environments) sets default playback profiles, character effects, spatial environments, and reverb tails. These defaults also apply to OpenAI-compatible clients.
- [DspSettings](#default-pitch-volume--sample-rate) sets pitch, output rate, volume, gain correction, and the low-pass filter. Use the fixed gain to calibrate baseline loudness and `DefaultVolume` or `volume` to adjust playback level.
- [ClonerSettings](#fine-tuning-cloning-behavior) controls voice discovery, cloning throughput, and default conversion parameters. See [Cloned Voice Volume](#cloned-voice-volume) for reference loudness.

---

## Server-Side DSP Defaults

Set **default equalizer profiles, character effects, and spatial environments** in `appsettings.json` to give both speech APIs a consistent sound. This is useful for clients such as SillyTavern that send only the standard OpenAI request fields. Tsubaki clients, including the Web Dashboard, can override individual controls per request.

### Default Equalizer, Effects & Environments

`EffectsSettings` supplies the default processing layers and the reverb tail policy. The shipped block starts with each layer neutral.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `EnableGlobalEffects` | `true` | Enables the equalizer, character effect, and spatial layers. `false` bypasses all three and the reverb tail for every request. |
| `DefaultEqualizer` | `[]` | Ordered profile IDs. The first 16 entries are considered and unknown IDs are ignored. An empty array or `null` disables the server-default equalizer. |
| `DefaultEffect` | `"None"` | Default character effect. `"None"` keeps this layer neutral. |
| `DefaultIntensity` | `1.0` | Strength of the selected character effect, from `0.0` to `1.0`. |
| `DefaultEnvironment` | `"None"` | Default spatial environment. `"None"` keeps this layer neutral. |
| `DefaultEnvironmentIntensity` | `0.25` | Strength of the selected spatial environment, from `0.0` to `1.0`. |
| `ExtendReverbTailOnFinish` | `true` | Lets the active spatial effect decay after speech. `extend_reverb_tail` overrides it for one request. |
| `ReverbTailSilenceFloor` | `0.005` | Server-only linear-amplitude threshold for ending the spatial effect tail. |

For a phone-speaker sound with tape coloration and room acoustics, set `DefaultEqualizer` to `["handset-class-device"]`, `DefaultEffect` to `"LoFiTape"`, and `DefaultEnvironment` to `"LivingRoom"`.

Omitted or `null` request fields inherit the server settings. An explicit `equalizer` array replaces the server list. The dashboard sends `[]` when no profiles are selected, which disables the equalizer for that request. Request values `effect: "None"` and `environment: "None"` bypass their individual layers. `EnableGlobalEffects: false` takes precedence over these request controls. Pitch, volume, output resampling, gain compensation, and low-pass filtering are independent. Restart the server after editing `appsettings.json`.

---

#### Reverb Tail Extension

Sentence pauses control speech pacing. `ExtendReverbTailOnFinish` gives the last spatial reverb or echoes time to decay after speech ends, until the measured level drops below the configured threshold or the environment reaches its maximum tail time.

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

`DspSettings` controls the final output level and rate for both speech APIs, and the low-pass filter for cloned speech. The example shows the shipped preset.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `DefaultSampleRate` | `0` | Keeps the normal model/codec rate. A nonzero value requests an output rate in Hz within `8000`–`48000`. |
| `EnableLowPassFilter` | `true` | Filters high-frequency artifacts from cloned audio. |
| `LowPassCutoffFrequency` | `11000.0` | Low-pass cutoff in Hz. An omitted key uses `7500` Hz. |
| `LowPassQFactor` | `0.577` | Shapes the low-pass response near the cutoff. An omitted key uses `0.707`. |
| `DefaultPitch` | `1.0` | Pitch multiplier, from `0.5` to `2.0`. |
| `DefaultVolume` | `1.0` | Output volume multiplier, from `0.0` to `4.0`. |
| `VolumeBoosterDb` | `8.0` | Fixed gain correction in dB. An omitted key uses `0` dB. |

#### LowPassQFactor

Controls the resonance and roll-off curve of the low-pass filter used for cloned voices. It is primarily used to clean up high-frequency artifacts (metallic "sand") generated during OpenVoice cloning.

- **`0.577` (Bessel curve, shipped preset):** Uses a smoother, more gradual roll-off around the cutoff, with no resonant peak. This gives gentler attenuation of high-frequency artifacts in cloned voices.
- **`0.707` (Butterworth curve):** Keeps the response flatter below the cutoff and transitions more sharply into attenuation at the cutoff. This preserves slightly more energy close to the cutoff, but may also leave more of the high-frequency character of neural artifacts exposed.

> The difference is usually subtle because both curves work on a narrow band near the cutoff. Use the same cloned sample when comparing the two settings.

#### DefaultPitch

Server-wide pitch multiplier: `1.0` leaves pitch unchanged, while `0.5`/`2.0` shift it one octave down/up. Tsubaki requests can override it per request with `pitch`; OpenAI-only clients use the server default.

#### DefaultVolume

Server-wide volume multiplier: `0.0` mutes, `1.0` leaves the multiplier unchanged, `0.5` is about −6 dB, `2.0` about +6 dB, and `4.0` is the maximum +12 dB setting. Tsubaki requests can override it with `volume`; `VolumeBoosterDb` adds the fixed server boost. Final peak protection prevents clipping when needed.

#### DefaultSampleRate

Nonzero values are clamped to `8000`–`48000` Hz, then resolved to a rate supported by the output codec. See [Synthesis Parameters](#synthesis-parameters) for the format limits.

Tsubaki requests override it with `samplerate`; an explicit `0` bypasses the server's rate override for that request. Restart the server after changing this setting in `appsettings.json`.

#### VolumeBoosterDb

Applies a fixed gain correction in decibels underneath `DefaultVolume`/`volume`. It is intended as a baseline calibration for the engine's output rather than a per-request volume preference. A value of `0` disables the correction.

The booster and `volume` are applied together after effects, device profiles, and output resampling, before final peak protection and encoding.
`VolumeBoosterDb` is server-only; use `volume` for per-request adjustments.
`GET /tsbk/server/status` reports the boost and combined default gain.

---

## ONNX Runtime Optimization

`OnnxSettings` configures graph optimization and independent CPU and GPU inference profiles. The shipped values are a starting point for the Piper and OpenVoice workload. Use these controls when measuring latency, memory, or contention on your hardware.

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

| Parameter | Default | Behavior |
| --- | --- | --- |
| `EnableGraphOptimization` | `true` | Enables ONNX Runtime graph optimization for model sessions. |
| `Cpu` | CPU profile above | Threading and memory settings for CPU inference. |
| `Gpu` | GPU profile above | Threading and memory settings for GPU inference, subject to provider requirements. |

Each profile uses the same fields.

| Profile parameter | CPU default | GPU default | Behavior |
| --- | --- | --- | --- |
| `ExecutionMode` | `"Sequential"` | `"Sequential"` | ONNX graph execution mode. `"Parallel"` allows independent nodes to run in parallel on providers that support it. Sequential mode is the tested choice for Piper and OpenVoice. |
| `IntraOpNumThreads` | `4` | `1` | Threads used within a single graph node. `0` lets ONNX Runtime choose. The CPU default balances request speed with concurrency. |
| `InterOpNumThreads` | `1` | `1` | Thread budget across nodes. Higher values mainly affect parallel graph execution and can add contention. `0` lets ONNX Runtime choose. |
| `EnableMemoryPattern` | `true` | `true` | Reuses planned native allocations for compatible repeated graph executions. Benefits depend on model and input shapes. |
| `EnableCpuMemArena` | `true` | `false` | Enables the native CPU memory arena for tensor allocations. Tsubaki manages its C# buffers separately. |

Thread counts are capped by the available logical processors. DirectML and WebGPU use sequential graph execution within each session and can run multiple pooled sessions concurrently. DirectML also disables memory-pattern optimization in the effective GPU session.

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
`ONNX_Runner`. For a ready-to-run binary, use the [packaged release](#download).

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
| Zero-Shot Voice Cloning    | OpenVoice V2 creates a reusable voice fingerprint at startup from a clean 5–15 second `.wav` in `Voices/`. |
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
