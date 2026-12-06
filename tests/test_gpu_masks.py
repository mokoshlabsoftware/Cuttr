"""GPU output parity and recovery tests; these are not throughput benchmarks."""
import os
import sys
import subprocess
import threading
import unittest
from unittest.mock import patch

import numpy as np
from PIL import Image, ImageFilter

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'backend'))
from gpu_masks import GpuMasks, cpu_masks, box_pass, blur_weights
from gpu_budget import GPU_LOCK


def cuda_available():
    try:
        import torch
        import cupy as cp
        return cp.cuda.runtime.getDeviceCount() > 0
    except Exception:
        return False


@unittest.skipUnless(cuda_available(), 'CUDA/CuPy unavailable')
class GpuParity(unittest.TestCase):
    def test_first_gpu_mask_request_preserves_later_torch_inference(self):
        script = """import numpy as np
from gpu_masks import GpuMasks
plane=np.full((256,256),255,np.uint8)
gpu=GpuMasks()
assert gpu.try_process(plane,plane,2,1) is not None
import torch
a=torch.ones((128,128),device='cuda')
assert bool(((a@a)==128).all())
"""
        backend = os.path.join(os.path.dirname(__file__), '..', 'backend')
        result = subprocess.run([sys.executable, '-c', script], cwd=backend,
                                capture_output=True, text=True, timeout=40)
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_pytorch_gpu_work_remains_usable_between_mask_jobs(self):
        import torch
        gpu = GpuMasks()
        plane = np.full((256, 256), 255, np.uint8)
        for _ in range(2):
            with GPU_LOCK, torch.inference_mode():
                values = torch.ones((128, 128), device='cuda')
                self.assertTrue(bool(((values @ values) == 128).all()))
            self.assertIsNotNone(gpu.try_process(plane, plane, 3, 1))

    def test_blur_matches_pillow_integer_rounding_and_edge_replication(self):
        import cupy as cp
        random = np.random.default_rng(42)
        for shape in ((1, 1), (1, 7), (11, 1), (19, 27), (128, 129)):
            pixels = random.integers(0, 256, shape, dtype=np.uint8)
            for radius in (.01, .2, .5, 1, 1.25, 2, 4.7, 20, 255.9, 256):
                with self.subTest(shape=shape, radius=radius):
                    actual = cp.asarray(pixels)
                    for axis in (1, 0):
                        for _ in range(3): actual = box_pass(cp, actual, axis, *blur_weights(radius))
                    expected = np.asarray(Image.fromarray(pixels).filter(ImageFilter.GaussianBlur(radius)))
                    np.testing.assert_array_equal(cp.asnumpy(actual), expected)

    def test_masks_and_alpha_match_cpu_for_fractional_faint_empty_and_solid_masks(self):
        random = np.random.default_rng(12)
        masks = [np.zeros((33, 57), np.uint8), np.full((33, 57), 255, np.uint8),
                 random.integers(0, 128, (33, 57), dtype=np.uint8),
                 random.integers(0, 256, (73, 91), dtype=np.uint8)]
        island = np.zeros((261, 273), np.uint8)
        island[11:250, 7:170] = 255
        island[60:75, 55:80] = 0
        island[0, -1] = 1
        masks.append(island)
        gpu = GpuMasks()
        with patch('gpu_masks.MIN_GPU_PIXELS', 0):
            for base in masks:
                alpha = random.integers(0, 256, base.shape, dtype=np.uint8)
                for outline, feather in ((0, 0), (0, 1), (.25, 0), (2.5, 1), (4, 4.7), (256, 256)):
                    with self.subTest(shape=base.shape, outline=outline, feather=feather):
                        actual = gpu.try_process(base, alpha, outline, feather)
                        self.assertIsNotNone(actual, 'The live GPU must execute, not silently fall back')
                        for a, b in zip(actual, cpu_masks(base, alpha, outline, feather)):
                            np.testing.assert_array_equal(a, b)
        self.assertEqual(gpu.gpu_jobs, len(masks)*6)

    def test_insufficient_vram_returns_cpu_fallback_without_disabling_gpu(self):
        import cupy as cp
        gpu = GpuMasks()
        plane = np.zeros((256, 256), np.uint8)
        with patch.object(cp.cuda.runtime, 'memGetInfo', return_value=(100*2**20, 8*2**30)):
            self.assertIsNone(gpu.try_process(plane, plane, 2, 1))
        self.assertFalse(gpu.disabled)

    def test_cuda_allocation_failure_keeps_cpu_input_usable(self):
        import cupy as cp
        plane = np.full((256, 256), 99, np.uint8)
        gpu = GpuMasks()
        with patch('gpu_masks.cuda_masks', side_effect=cp.cuda.memory.OutOfMemoryError(2**30, 0)):
            self.assertIsNone(gpu.try_process(plane, plane, 2, 1))
        self.assertTrue(gpu.disabled)
        np.testing.assert_array_equal(plane, 99)


class GpuRecovery(unittest.TestCase):
    def test_missing_runtime_disables_retries_and_retains_input(self):
        plane = np.ones((256, 256), np.uint8)
        gpu = GpuMasks()
        with patch.dict(sys.modules, cupy=None):
            self.assertIsNone(gpu.try_process(plane, plane, 2, 1))
        self.assertTrue(gpu.disabled)
        self.assertIsNone(gpu.try_process(plane, plane, 2, 1))
        np.testing.assert_array_equal(plane, 1)

    def test_small_jobs_do_not_initialize_cuda(self):
        gpu = GpuMasks()
        plane = np.zeros((16, 16), np.uint8)
        with patch.dict(sys.modules, cupy=None):
            self.assertIsNone(gpu.try_process(plane, plane, 1, 1))
        self.assertFalse(gpu.disabled)

    def test_gpu_owner_cannot_overlap_sam_lock(self):
        acquired = threading.Event()
        def other():
            with GPU_LOCK: acquired.set()
        with GPU_LOCK:
            thread = threading.Thread(target=other)
            thread.start()
            self.assertFalse(acquired.wait(.05))
        thread.join(timeout=2)
        self.assertTrue(acquired.is_set())


if __name__ == '__main__': unittest.main()
