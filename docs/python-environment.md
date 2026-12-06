# Cuttr Python environment

Cuttr uses a project-local `.venv` for SAM 3 image segmentation. It does not use
the packages installed in the system Python. The eventual C# application can
start `.venv\Scripts\python.exe` directly, without shell activation.

## Setup on Windows

Prerequisites: Python 3.13 available through `py -3.13`, an NVIDIA GPU, a driver
compatible with CUDA 12.8, and the downloaded model files in `sam3/`.
The PyTorch wheels include their CUDA runtime; a separate CUDA toolkit is not
required for this inference environment.

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\setup-python.ps1
```

The setup script installs PyTorch 2.10.0 and torchvision 0.25.0 using official
CUDA 12.8 Windows wheels with verified hashes, followed by the pinned runtime dependencies. Installation
requires internet access. It does not require a Hugging Face account.
`requirements.txt` lists direct runtime dependencies; `requirements.lock.txt`
records the full installed set. The setup script uses the lock file when present.

## Verify offline inference

```powershell
.\.venv\Scripts\python.exe .\scripts\check-sam3.py
```

The diagnostic explicitly disables Hugging Face network access, loads the local
checkpoint as `Sam3Model`, verifies that image-model weights are not missing,
and runs two sequential text prompts using cached image features. It uses
16-bit precision and PyTorch SDPA attention at the native 1008 x 1008 input size.
Mask resizing runs on CPU to limit GPU memory use.

The default input is a blank image. This checks runtime compatibility, finite
outputs, and memory use; it does not measure segmentation quality. Zero detected
masks are expected on that input. The JSON report is saved to
`artifacts/sam3-check.json`. Peak allocated and reserved memory are PyTorch
measurements, not total GPU usage including the driver and other applications.

To check a real local image and body-part prompts:

```powershell
.\.venv\Scripts\python.exe .\scripts\check-sam3.py --image 'C:\images\character.png' --prompt 'hand' --prompt 'hair'
```

This diagnostic accepts image formats supported by Pillow; PSD layer import and
PSD export belong to the app implementation and are not provided by this script.
It reports masks but does not save mask images or modify the source image.

## Model files

The existing `sam3/` directory contains the Transformers checkpoint and tokenizer
assets. The video checkpoint also contains the image detector. Explicitly using
`Sam3Model` loads the image component and skips the video tracking weights.

`.venv/`, `sam3/`, and generated `artifacts/` are excluded from Git.

## Verified result

On 2026-09-07, the offline diagnostic passed on the RTX 3070 Laptop GPU (8 GB)
with Python 3.13.0, PyTorch 2.10.0+cu128, and Transformers 5.16.1:

- Native model input: 1008 x 1008, BF16, SDPA attention.
- Local model and processor loading: 2.665 seconds, after library imports.
- Image feature calculation: 0.710 seconds.
- Cached-feature prompt inference: 0.217 seconds for `person`, 0.108 for `hand`.
- Peak PyTorch allocation: 2005.6 MiB; peak reservation: 2166.0 MiB.
- Finite outputs for both prompts; no missing image-model weights.
- `pip check` and a repeat setup-script run both passed.

These are one-run smoke-test measurements on a blank image, not a character
segmentation benchmark or a guarantee for all image sizes and workloads.

## References

- [PyTorch installation](https://pytorch.org/get-started/locally/)
- [SAM 3 in Transformers](https://huggingface.co/docs/transformers/model_doc/sam3)
- [Offline model loading](https://huggingface.co/docs/transformers/installation#offline-mode)
