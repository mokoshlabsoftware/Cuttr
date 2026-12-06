"""One GPU owner for dense outline math; CPU geometry workers never import CuPy."""
import math
import sys

import numpy as np
from PIL import Image, ImageChops

from gpu_budget import GPU_LOCK, MIB
from outline import adjusted_mask, validate_radius

MIN_GPU_PIXELS = 256*256


def blur_weights(radius):
    # Pillow 12.3 GaussianBlur: three extended box passes per axis, with
    # float32 radius calculation and fixed-point rounding after EVERY pass.
    f = np.float32
    sigma = f(f(f(radius)*f(radius))/f(3))
    length = f(math.sqrt(12.0*float(sigma)+1.0))
    whole = f(math.floor((float(length)-1.0)/2.0))
    fraction = f(f(f(2)*whole+f(1))*f(whole*f(whole+f(1))-f(3)*sigma))
    fraction = f(fraction/f(f(6)*f(sigma-f(whole+f(1))*f(whole+f(1)))))
    box = f(whole+fraction)
    radius_int = int(box)
    weight = int(f(1 << 24)/f(f(box*f(2))+f(1)))
    fringe = ((1 << 24)-(radius_int*2+1)*weight)//2
    return radius_int, weight, fringe


def box_pass(cp, pixels, axis, radius, weight, fringe):
    # Prefix sums avoid work proportional to feather radius. Clamped samples
    # reproduce Pillow's repeated edge pixels even for 1px-wide images.
    size = pixels.shape[axis]
    pos = cp.arange(size, dtype=cp.int32)
    lo, hi = cp.maximum(pos-radius, 0), cp.minimum(pos+radius+1, size)
    prefix = cp.cumsum(pixels, axis=axis, dtype=cp.int64)
    pad = [(0, 0), (0, 0)]
    pad[axis] = (1, 0)
    prefix = cp.pad(prefix, pad)
    sums = cp.take(prefix, hi, axis=axis)-cp.take(prefix, lo, axis=axis)
    shape = (size, 1) if axis == 0 else (1, size)
    first = cp.take(pixels, [0], axis=axis).astype(cp.int64)
    last = cp.take(pixels, [size-1], axis=axis).astype(cp.int64)
    sums += cp.maximum(radius-pos, 0).reshape(shape)*first
    sums += cp.maximum(pos+radius+1-size, 0).reshape(shape)*last
    ends = cp.take(pixels, cp.maximum(pos-radius-1, 0), axis=axis).astype(cp.int64)
    ends += cp.take(pixels, cp.minimum(pos+radius+1, size-1), axis=axis)
    return ((sums*weight+ends*fringe+(1 << 23)) >> 24).astype(cp.uint8)


def cuda_masks(cp, base, alpha, outline, feather):
    from cupyx.scipy.ndimage import distance_transform_edt
    original = cp.asarray(base)
    mask = original
    if outline > 0 and base.any():
        foreground = original >= 128
        # SciPy defines a virtual background at (-1, 0) when no foreground
        # exists. Explicitly match it; GPU EDT's empty-set behavior differs.
        if not bool(foreground.any()):
            y = cp.arange(base.shape[0], dtype=cp.float64)[:, None]+1
            x = cp.arange(base.shape[1], dtype=cp.float64)[None, :]
            distances = cp.sqrt(y*y+x*x)
        else:
            distances = distance_transform_edt(~foreground, float64_distances=True)
        mask = cp.rint(cp.clip(outline+1-distances, 0, 1)*255).astype(cp.uint8)
        del distances, foreground
    if feather > 0 and base.any():
        weights = blur_weights(feather)
        for axis in (1, 0):
            for _ in range(3): mask = box_pass(cp, mask, axis, *weights)
    mask = cp.maximum(original, mask)
    # ImageChops.multiply uses integer division, not rounding to nearest.
    opacity = (cp.asarray(alpha).astype(cp.uint16)*mask.astype(cp.uint16)//255).astype(cp.uint8)
    return cp.asnumpy(mask), cp.asnumpy(opacity)


class GpuMasks:
    def __init__(self):
        self.disabled = False
        self.gpu_jobs = 0
        self.cpu_jobs = 0

    def try_process(self, base, alpha, outline, feather):
        """Return None for CPU fallback. The caller still owns unchanged inputs."""
        validate_radius(outline)
        validate_radius(feather)
        if base.dtype != np.uint8 or alpha.dtype != np.uint8 or base.ndim != 2 or base.shape != alpha.shape:
            raise ValueError('GPU mask inputs must be matching 8-bit planes.')
        if self.disabled or base.size < MIN_GPU_PIXELS:
            self.cpu_jobs += 1
            return None
        with GPU_LOCK:
            cp = None
            pool = None
            try:
                # On Windows, load PyTorch's CUDA DLLs before CuPy's runtime
                # discovery. Reversing this order breaks later SAM matmuls.
                import torch
                import cupy as cp
                # Share the parent's CUDA device with SAM; no GPU subprocesses.
                device = torch.cuda.current_device()
                torch.cuda.empty_cache()
                with cp.cuda.Device(device):
                    free, total = cp.cuda.runtime.memGetInfo()
                    budget = min(2*1024*MIB, int(total*.35), max(0, free-768*MIB))
                    # EDT pads to a square; account for padding as well as blur
                    # prefix arrays. Budget comes from current headroom per job.
                    side = ((max(base.shape)+31)//32)*32
                    estimate = max(base.size*128, side*side*64)+64*MIB
                    if estimate > budget:
                        self.cpu_jobs += 1
                        print(f'[GPU masks] CPU for {base.shape[1]}x{base.shape[0]}: '
                              f'estimate {estimate/MIB:.0f} MiB exceeds budget {budget/MIB:.0f} MiB', file=sys.stderr)
                        return None
                    pool = cp.cuda.MemoryPool()
                    pool.set_limit(size=budget)
                    with cp.cuda.using_allocator(pool.malloc):
                        result = cuda_masks(cp, base, alpha, outline, feather)
                        cp.cuda.get_current_stream().synchronize()
                    self.gpu_jobs += 1
                    return result
            except Exception as error:
                # Missing runtime, compilation failure or OOM: preserve the
                # original CPU result and stop retrying CUDA in this conversion.
                self.disabled = True
                self.cpu_jobs += 1
                print(f'[GPU masks] CPU fallback: {type(error).__name__}: {error}', file=sys.stderr)
                return None
            finally:
                if pool is not None:
                    with cp.cuda.Device(device):
                        pool.free_all_blocks()


def cpu_masks(base, alpha, outline, feather):
    mask = adjusted_mask(Image.fromarray(base), outline, feather)
    opacity = ImageChops.multiply(Image.fromarray(alpha), mask)
    return np.asarray(mask), np.asarray(opacity)
