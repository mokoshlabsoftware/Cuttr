import sys
import unittest
from types import SimpleNamespace
from unittest.mock import Mock, patch

from gpu_budget import gpu_stage, MIB


class GpuBudget(unittest.TestCase):
    def cuda(self, free=6000, reserved=1000):
        return SimpleNamespace(empty_cache=Mock(),
            mem_get_info=Mock(return_value=(free*MIB, 8192*MIB)),
            memory_reserved=Mock(return_value=reserved*MIB),
            set_per_process_memory_fraction=Mock(),
            OutOfMemoryError=type('FakeOOM', (RuntimeError,), {}))

    def test_leaves_desktop_headroom_and_counts_own_memory(self):
        cuda=self.cuda()
        with patch.dict(sys.modules, torch=SimpleNamespace(cuda=cuda)):
            with gpu_stage('encoding'): pass
        cuda.empty_cache.assert_called_once()
        cuda.set_per_process_memory_fraction.assert_called_once_with((7000-512)/8192)

    def test_caps_worker_even_on_an_empty_gpu(self):
        cuda=self.cuda(free=8192, reserved=0)
        with patch.dict(sys.modules, torch=SimpleNamespace(cuda=cuda)):
            with gpu_stage('encoding'): pass
        limit=cuda.set_per_process_memory_fraction.call_args.args[0]
        self.assertAlmostEqual(limit, .85)

    def test_busy_desktop_fails_before_work_starts(self):
        cuda=self.cuda(free=400)
        ran=False
        with patch.dict(sys.modules, torch=SimpleNamespace(cuda=cuda)):
            with self.assertRaisesRegex(RuntimeError, 'Close other GPU-heavy apps'):
                with gpu_stage('encoding'): ran=True
        self.assertFalse(ran)
        cuda.set_per_process_memory_fraction.assert_not_called()

    def test_allocation_limit_reports_recoverable_error(self):
        cuda=self.cuda()
        with patch.dict(sys.modules, torch=SimpleNamespace(cuda=cuda)):
            with self.assertRaisesRegex(RuntimeError, 'project has not been replaced'):
                with gpu_stage('encoding'): raise cuda.OutOfMemoryError('limit')
        self.assertEqual(cuda.empty_cache.call_count, 2)


if __name__ == '__main__': unittest.main()
