# Server defaults and request overrides

Run from the ONNX_Runner project directory using .NET 10:

```sh
dotnet run --project Tests/ServerDefaultsRegression -c Release -p:CpuOnly=true -- --report defaults-results.json
```

Add `--synthesis` to exercise native CPU inference with original miniature ONNX graphs. The graphs echo the resolved Piper scales, blended voice embedding and tone temperature into audio. They verify that selected values reach inference and output processing; they do not measure speech quality. Native eSpeak NG, the bundled model configuration and phoneme data are required.

Add `--phoneme-replay results-directory` for real Piper HTTP audio comparisons without OpenVoice. This mode checks that a single sentence and its phonemization response wrapped in `[[...]]` produce identical PCM with model noise disabled, using both speech endpoints and language detection modes. It requires `Model/en_US-hfc_female-medium.onnx` and its JSON configuration. The `--synthesis` checks separately cover raw insertion context, continuation cuts and trailing whitespace.

Add `--http results-directory` to start isolated production HTTP servers with real bundled Piper/OpenVoice models. The test uses temporary ports, disables browser launch, runs on CPU, disables statistical language detection and raises the request rate limit. A temporary copy of the Piper configuration sets both noise controls to zero for reproducible comparisons. The shipped appsettings.json and model files are not edited. The suite checks shipped/custom defaults, provider priority, request isolation, codecs, streaming, SSE, cloning and switches. Four separate processes exercise rejected unsafe startup configuration. On Windows, child processes are terminated after the checks; on Unix they receive SIGINT.

```sh
dotnet run --project Tests/ServerDefaultsRegression -c Release -p:CpuOnly=true -- --synthesis --http defaults-http --report defaults-results.json
```

The default run also checks 1/7/31/8192-byte non-seekable request reads, nested invalid controls and capped arrays. The HTTP mode additionally sends a chunked request body in seven-byte pieces. These cases protect against treating a non-final reader buffer as malformed JSON.

The current request policy favors successful speech:

- Missing, null or unusable optional values inherit their applicable defaults. Unusable values include non-finite numbers, incompatible JSON types, unknown effect/environment names and profile lists without a recognized entry.
- Valid finite numbers retain the declared clamps. Numeric strings are accepted when they parse as the target float or integer type; boolean strings accept true/false without case sensitivity. Other optional values inherit defaults.
- Zero, false, None and an empty equalizer array remain explicit controls. Invalid fields do not discard other valid fields.
- A missing or unrecognized output format uses the validated server default. Startup uses WAV if the configured default is invalid or unavailable. An explicit MP3 or `b64_json` request without LAME receives HTTP `503`. A missing or unrecognized stream framing uses `audio`. The OpenAI endpoint continues to use server defaults for Tsubaki-only controls.
- Input strings are used as text; other non-null JSON input values use their JSON text representation. Missing, null or blank input, malformed JSON and unsupported media types cannot be synthesized. Model/native availability checks still apply.
- Unsafe global configuration is diagnosed at startup, with the setting path. Global configuration changes require a restart; request overrides remain local to a single synthesis.

The tests distinguish the shipped preset from the fallback for an omitted setting. The preset uses 11000 Hz cleanup, Q 0.577, +8 dB baseline gain and tone temperature 0.7. The corresponding class fallbacks are 7500 Hz, Q 0.707, 0 dB and tone temperature 1.0. The suite also covers both work-queue limits, including absent keys, nonpositive values, and malformed configuration values.

The reader parses one JsonDocument, reads supported fields explicitly and disposes the document before synthesis. It has no custom HTTP field converters or metadata resolver. Checks also cover input coercion in both APIs, quoted scalar controls, duplicate/case-insensitive fields and UTF-16 request transcoding.
