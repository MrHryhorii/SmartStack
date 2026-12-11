# Cloning pipeline regression checks

Checks global slot limits and FIFO admission, request-local sequential mode, ordered parallel output, bounded preparation, sentence flags, resampling, cancellation, failure isolation and shutdown. The managed fixtures deliberately delay or fail conversions; they do not claim to simulate GPU driver failures.

Capacity checks cover sequential request-admission caps, full parallel budgets, CPU auto limits, backend fallback and native shared-session initialization.

```sh
dotnet run --project Tests/CloningPipelineRegression -c Release -p:CpuOnly=true
```

For real CPU-model checks, pass a directory containing `piper.onnx`, `piper.onnx.json`, `tone_extract.onnx`, `tone_color.onnx` and `tone_config.json`:

```sh
dotnet run --project Tests/CloningPipelineRegression -c Release -p:CpuOnly=true -- /path/to/models
```

The model checks compare sequential and parallel PCM for explicit IPA, early splits, pauses, pitch tails, stateful effects, output resampling and concurrent voices. They also check cleanup after an output failure. Piper noise controls and OpenVoice tau are zero only in these deterministic fixtures. Reported CPU timings exclude model loading and are not GPU performance measurements.
