"""Bound SAM allocations so Windows retains GPU memory for the desktop."""
from contextlib import contextmanager
import sys
import time
from threading import RLock

GPU_LOCK = RLock()

MIB = 1024 ** 2


@contextmanager
def gpu_stage(label):
    with GPU_LOCK:
        with _gpu_stage_locked(label):
            yield


@contextmanager
def _gpu_stage_locked(label):
    import torch
    # Release unused allocations before measuring headroom. Include our live
    # allocations in the budget, since mem_get_info reports only free memory.
    torch.cuda.empty_cache()
    free, total = torch.cuda.mem_get_info()
    reserved = torch.cuda.memory_reserved()
    budget = min(int(total * .85), free + reserved - 512 * MIB)
    if budget <= reserved:
        raise RuntimeError(
            f'Not enough free GPU memory for {label} ({free / MIB:.0f} MiB free). '
            'Close other GPU-heavy apps and retry. Your project has not been replaced.')
    torch.cuda.set_per_process_memory_fraction(budget / total)
    started = time.monotonic()
    print(f'[gpu] {label}: starting; free={free / MIB:.0f} MiB; '
          f'worker limit={budget / MIB:.0f} MiB', file=sys.stderr, flush=True)
    try:
        yield
    except torch.cuda.OutOfMemoryError as error:
        # The JSON worker stays alive after reporting the operation error. Drop
        # any unreferenced failed-stage allocations so a lower-resolution retry
        # can proceed in the same app session.
        torch.cuda.empty_cache()
        raise RuntimeError(
            f'Not enough GPU memory for {label}. Cuttr stopped the operation '
            'to leave memory for the desktop. Close other GPU-heavy apps and retry. '
            'Your project has not been replaced.') from error
    finally:
        print(f'[gpu] {label}: ended after {time.monotonic() - started:.2f}s',
              file=sys.stderr, flush=True)
