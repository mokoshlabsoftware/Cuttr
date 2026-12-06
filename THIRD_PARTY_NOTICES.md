# Cuttr third-party notices

## Achimeld layer effects

The raster effect renderer and adapted documentation originate from Achimeld, revision `e9f9bc8a336c20a6be1aa423f02d35d286d49469`. Cuttr adds a native bridge, a reconstruction effect and a WPF editor. [Apache License 2.0](backend/achimeld_fx/LICENSE) and [implementation notes](docs/layer-effects.md).

## Meta SAM 3

Cuttr uses Meta SAM 3 model materials for local image segmentation. The bundled
SAM 3 checkpoint, configuration, processor configuration, and tokenizer assets
are governed by the **SAM License**, last updated November 19, 2025.

The complete license is installed at [`licenses/SAM_LICENSE.txt`](licenses/SAM_LICENSE.txt)
and is also available inside Cuttr from **••• → About & licenses…**.

Cuttr is not endorsed or supported by Meta.

Official sources:

- [Meta SAM 3 repository](https://github.com/facebookresearch/sam3)
- [Meta SAM License](https://github.com/facebookresearch/sam3/blob/main/LICENSE)
- [Official SAM 3 checkpoint](https://huggingface.co/facebook/sam3)

## Release status of other dependencies

This notice currently records the SAM 3 materials only. It is **not yet a
complete third-party notice file for a commercial installer**. Before release,
generate and review the software bill of materials and add all notices required
by the packaged versions of .NET, Python, PyTorch, torchvision, CUDA components,
Transformers, Accelerate, Pillow, SciPy, psd-tools, and their transitive
dependencies. See [`docs/sam3-commercial-release.md`](docs/sam3-commercial-release.md).
