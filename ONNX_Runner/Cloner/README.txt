Place the OpenVoice V2 models here to install them manually.

Required files:

- tone_extract.onnx
- tone_color.onnx
- tone_config.json

When ClonerSettings.EnableCloning is true, Tsubaki attempts to download
missing OpenVoice files at startup. Put reference WAVs and generated voice
fingerprints in Voices/, next to Cloner/.

Model downloads and voice setup:
https://github.com/MrHryhorii/SmartStack/blob/main/ONNX_Runner/readMe.md#voice-cloning-openvoice-v2
