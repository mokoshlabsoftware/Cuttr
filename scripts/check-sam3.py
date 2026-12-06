"""Check local SAM 3 loading, sequential text prompts, and CUDA memory use."""

import argparse
import json
import os
from pathlib import Path
import sys
import time

# Set these before importing Hugging Face libraries. No account or network is used.
os.environ['HF_HUB_OFFLINE'] = '1'
os.environ['TRANSFORMERS_OFFLINE'] = '1'
os.environ['HF_HUB_DISABLE_TELEMETRY'] = '1'
os.environ['HF_HUB_DISABLE_PROGRESS_BARS'] = '1'

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from cuttr_paths import ARTIFACTS


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--model', type=Path, default=ROOT / 'sam3')
    parser.add_argument('--image', type=Path, help='Optional local image for inference.')
    parser.add_argument('--prompt', action='append', help='Repeat for multiple prompts.')
    parser.add_argument('--report', type=Path, default=ARTIFACTS / 'sam3-check.json')
    args = parser.parse_args()
    started = time.perf_counter()

    def log(message):
        print(f'[{time.perf_counter() - started:.1f}s] {message}', flush=True)

    log('Importing PyTorch and Transformers')
    import torch
    import transformers
    from PIL import Image
    from transformers import Sam3Model, Sam3Processor

    if not torch.cuda.is_available():
        raise RuntimeError('CUDA is unavailable. Install the CUDA PyTorch build and check the NVIDIA driver.')
    if not args.model.is_dir():
        raise FileNotFoundError(f'Local model directory does not exist: {args.model}')

    device = torch.device('cuda:0')
    dtype = torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16
    free, total = torch.cuda.mem_get_info(device)
    report = {
        'python': sys.version.split()[0],
        'torch': torch.__version__,
        'transformers': transformers.__version__,
        'cuda_runtime': torch.version.cuda,
        'gpu': torch.cuda.get_device_name(device),
        'gpu_total_mib': round(total / 2**20, 1),
        'gpu_free_before_mib': round(free / 2**20, 1),
        'dtype': str(dtype),
        'offline': True,
        'image': str(args.image.resolve()) if args.image else 'synthetic blank image (runtime test only)',
        'prompts': [],
    }
    torch.cuda.reset_peak_memory_stats(device)
    log(f"GPU: {report['gpu']}; free {report['gpu_free_before_mib']} MiB; dtype {dtype}")
    log('Loading local image model and tokenizer')
    load_started = time.perf_counter()
    model, loading = Sam3Model.from_pretrained(
        str(args.model.resolve()),
        local_files_only=True,
        dtype=dtype,
        attn_implementation='sdpa',
        output_loading_info=True,
    )
    for key in ('missing_keys', 'mismatched_keys', 'error_msgs'):
        if loading.get(key):
            raise RuntimeError(f'Checkpoint load problem: {key}: {loading[key]}')
    unexpected = [
        key for key in loading.get('unexpected_keys', [])
        if not key.startswith(('tracker_model.', 'tracker_neck.'))
    ]
    if unexpected:
        raise RuntimeError(f'Unexpected image model weights: {unexpected}')
    model = model.eval().to(device)
    processor = Sam3Processor.from_pretrained(str(args.model.resolve()), local_files_only=True)
    torch.cuda.synchronize(device)
    report['load_seconds'] = round(time.perf_counter() - load_started, 3)

    if args.image:
        with Image.open(args.image) as source:
            image = source.convert('RGB')
    else:
        image = Image.new('RGB', (512, 512), 'white')
    prompts = args.prompt or ['person', 'hand']
    log('Computing image features at the model native resolution')
    with torch.inference_mode():
        inputs = processor(images=image, return_tensors='pt').to(device, dtype=dtype)
        report['input_shape'] = list(inputs.pixel_values.shape)
        vision_started = time.perf_counter()
        vision = model.get_vision_features(pixel_values=inputs.pixel_values)
        torch.cuda.synchronize(device)
        report['vision_seconds'] = round(time.perf_counter() - vision_started, 3)
        for prompt in prompts:
            log(f'Running prompt: {prompt!r}')
            prompt_started = time.perf_counter()
            text = processor(text=prompt, return_tensors='pt').to(device)
            outputs = model(vision_embeds=vision, **text)
            for key in ('pred_masks', 'pred_boxes', 'pred_logits', 'presence_logits'):
                value = getattr(outputs, key)
                if not torch.isfinite(value).all().item():
                    raise RuntimeError(f'Non-finite output: {key}')
            torch.cuda.synchronize(device)
            inference_seconds = time.perf_counter() - prompt_started
            # Resizing masks on CPU keeps original-image dimensions off the GPU.
            for key in list(outputs.keys()):
                value = outputs[key]
                if isinstance(value, torch.Tensor):
                    outputs[key] = value.float().cpu()
            results = processor.post_process_instance_segmentation(
                outputs,
                threshold=0.5,
                mask_threshold=0.5,
                target_sizes=[(image.height, image.width)],
            )[0]
            entry = {
                'prompt': prompt,
                'inference_seconds': round(inference_seconds, 3),
                'total_seconds': round(time.perf_counter() - prompt_started, 3),
                'mask_count': len(results['masks']),
                'raw_mask_shape': list(outputs.pred_masks.shape),
                'finite_outputs': True,
            }
            report['prompts'].append(entry)
            log(f"Completed in {entry['total_seconds']}s; {entry['mask_count']} masks")
            del outputs, results, text

    report['peak_allocated_mib'] = round(torch.cuda.max_memory_allocated(device) / 2**20, 1)
    report['peak_reserved_mib'] = round(torch.cuda.max_memory_reserved(device) / 2**20, 1)
    report['elapsed_seconds'] = round(time.perf_counter() - started, 3)
    report['status'] = 'passed'
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    log(f"PASS; peak allocated {report['peak_allocated_mib']} MiB; peak reserved {report['peak_reserved_mib']} MiB")
    log(f'Report: {args.report.resolve()}')


if __name__ == '__main__':
    main()
