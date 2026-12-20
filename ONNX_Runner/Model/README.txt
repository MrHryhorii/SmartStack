Place the Piper voice you want to use in this folder next to the executable.

Keep the matching model and configuration files together:
- <voice>.onnx
- <voice>.onnx.json

Use an eSpeak Piper model. The loader also recognizes <voice>.json.
If this folder holds several models or custom filenames, set both
ModelSettings.ExactModelFilePath and ModelSettings.ExactConfigFilePath
in appsettings.json to select the intended pair.

Model setup and fallback downloads:
https://github.com/MrHryhorii/SmartStack/blob/main/ONNX_Runner/readMe.md#installation--model-management
