"""One dynamically fed CPU queue for independent exported Photoshop cuts."""
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor, wait, FIRST_COMPLETED
from functools import lru_cache
import json
import hashlib
import multiprocessing
import os
from pathlib import Path
import sys
import tempfile
from gpu_masks import GpuMasks, MIN_GPU_PIXELS

MIN_PARALLEL_PIXELS = 256*256


def cpu_worker_init():
    # No child loads SAM or allocates a CUDA context.
    os.environ['CUDA_VISIBLE_DEVICES'] = '-1'
    sys.stdout = sys.stderr


@lru_cache(maxsize=1)
def source_regions(path):
    return json.loads(Path(path).read_text(encoding='utf-8')) if path else []


def execute_cut(job):
    from worker import Engine
    engine = Engine(job['directory'])
    entry = engine.finish_cut(job['settings'], job['layer'], job['entry'],
                             source_regions(job.get('regions')), job['outlineOnly'], bool(job.get('temporary')))
    if job.get('temporary') and entry['status']=='Ready':
        from cut_pipeline import prepare
        return prepare(job, engine, entry)
    return dict(entry=entry)


def trace_owned(job):
    import numpy as np
    from PIL import Image
    from regions import trace_region
    with Image.open(job['source']) as source, Image.open(job['mask']) as mask:
        alpha = np.asarray(source.getchannel('A'))
        return trace_region(np.asarray(mask)>0, alpha, job['layerId'], job['prompt'], job['cacheKey'],
                            clip_alpha=job.get('clipAlpha', True), **job['fitting'])


class CutJobQueue:
    def __init__(self, directory, progress, workers=None, memory_bytes=None, gpu_enabled=None):
        self.directory = Path(directory)
        self.progress = progress
        self.workers = workers if workers is not None else (getattr(os, 'process_cpu_count', os.cpu_count)() or 1)
        if sys.platform == 'win32': self.workers = min(61, self.workers)
        if memory_bytes is None:
            import psutil
            memory_bytes = max(256*2**20, int(psutil.virtual_memory().available*.6))
        self.memory_bytes = memory_bytes
        self.pending = {}
        self.completed = {}
        self.active_bytes = 0
        self.total = 0
        self.sealed = False
        self.pool = None
        self.gpu_pool = None
        self.gpu = GpuMasks()
        self.gpu_enabled = os.environ.get('CUTTR_GPU_MASKS', '1') != '0' if gpu_enabled is None else gpu_enabled
        self.context = tempfile.TemporaryDirectory(prefix='cut-jobs-', dir=self.directory)

    def regions_file(self, layer_id, regions):
        path = Path(self.context.name)/(hashlib.sha256(layer_id.encode()).hexdigest()+'.json')
        path.write_text(json.dumps(regions, separators=(',', ':')), encoding='utf-8')
        return str(path)

    def submit(self, job):
        self.total += 1
        pixels = job['layer']['width']*job['layer']['height']
        # Bound concurrent full-resolution temporaries, not just queued job count.
        geometry_bytes = Path(job['regions']).stat().st_size if job.get('regions') else 0
        shared_count = len(job.get('settings',{}).get('sharedCoverageRegions',[]))
        pixel_bytes = 160+shared_count if shared_count else 64
        estimate = pixels*pixel_bytes + geometry_bytes*8 + 128*2**20
        if self.gpu_enabled and not self.gpu.disabled and pixels >= MIN_GPU_PIXELS:
            job = dict(job, temporary=self.context.name)
        self.submit_work(execute_cut, job, pixels, estimate, self.prepared)

    def prepared(self, packet):
        if 'planes' not in packet:
            self.record(packet['entry'])
            return
        from cut_pipeline import transform
        if self.gpu_pool is None:
            self.gpu_pool = ThreadPoolExecutor(max_workers=1, thread_name_prefix='cuttr-gpu')
        pixels = packet['layer']['width']*packet['layer']['height']
        estimate = pixels*64+128*2**20
        # Reserve the same bounded slot across GPU and CPU encoding stages.
        future = self.gpu_pool.submit(transform, packet, self.gpu)
        self.pending[future] = (estimate, self.transformed)
        self.active_bytes += estimate

    def transformed(self, packet):
        from cut_pipeline import encode
        pixels = packet['layer']['width']*packet['layer']['height']
        self.submit_work(encode, packet, pixels, pixels*64+128*2**20, self.record)

    def reuse(self, entry):
        self.total += 1
        self.record(entry)

    def submit_work(self, function, job, pixels, estimate, completed):
        while self.pending and (len(self.pending)>=self.workers or self.active_bytes+estimate>self.memory_bytes):
            self.drain(one=True)
        if self.workers<=1 or pixels<MIN_PARALLEL_PIXELS:
            completed(function(job))
            return
        if self.pool is None:
            # Set before spawn, so NumPy imported by the child starts with one
            # native math thread; the job pool itself supplies CPU parallelism.
            for name in ('OMP_NUM_THREADS', 'OPENBLAS_NUM_THREADS', 'MKL_NUM_THREADS'):
                os.environ[name] = '1'
            self.pool = ProcessPoolExecutor(max_workers=self.workers,
                mp_context=multiprocessing.get_context('spawn'), initializer=cpu_worker_init)
            print(f'[cut jobs] up to {self.workers} CPU workers; memory budget {self.memory_bytes/2**30:.1f} GiB', file=sys.stderr)
        future = self.pool.submit(function, job)
        self.pending[future] = (estimate, completed)
        self.active_bytes += estimate

    def trace_parts(self, jobs, progress):
        results = {}
        def record(index, region):
            results[index] = region
            progress(len(results), len(jobs))
        for index, job in enumerate(jobs):
            pixels = job['pixels']
            self.submit_work(trace_owned, job, pixels, pixels*32+128*2**20,
                             lambda region, index=index: record(index, region))
        while len(results)<len(jobs): self.drain(one=True)
        return [results[index] for index in range(len(jobs))]

    def record(self, entry):
        if entry['id'] in self.completed:
            raise RuntimeError('An output cut was scheduled twice.')
        self.completed[entry['id']] = entry
        self.progress(f"Finished output layer / {entry['layerName']} / {entry['prompt']}",
                      len(self.completed), self.total if self.sealed else 0)

    def drain(self, one=False):
        if not self.pending: return
        ready, _ = wait(self.pending, return_when=FIRST_COMPLETED)
        callbacks = []
        for future in ready:
            estimate, completed = self.pending.pop(future)
            self.active_bytes -= estimate
            callbacks.append((completed, future))
        # Detach all ready futures before callbacks can recursively drain newly
        # submitted stages, otherwise one completion can be consumed twice.
        for completed, future in callbacks: completed(future.result())
        if not one:
            while self.pending: self.drain(one=True)

    def finish(self):
        self.sealed = True
        self.progress('Finishing output layers', len(self.completed), self.total)
        self.drain()
        if self.gpu_pool:
            print(f'[GPU masks] {self.gpu.gpu_jobs} GPU cuts; {self.gpu.cpu_jobs} CPU fallbacks', file=sys.stderr)
        return self.completed

    def close(self):
        try:
            try:
                if self.gpu_pool:
                    self.gpu_pool.shutdown(wait=True, cancel_futures=True)
            finally:
                if self.pool:
                    self.pool.shutdown(wait=True, cancel_futures=True)
        finally:
            self.pending.clear()
            source_regions.cache_clear()
            self.context.cleanup()
