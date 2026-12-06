"""Correctness and failure checks for actual spawned cut workers; no timing benchmarks."""
import copy
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import unittest
from unittest.mock import patch

import numpy as np
from PIL import Image
import test_separation
from cut_jobs import CutJobQueue
from test_gpu_masks import cuda_available


class CutJobs(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    @unittest.skipUnless(cuda_available(), 'CUDA/CuPy unavailable')
    def test_shared_gpu_pipeline_and_cpu_fallback_preserve_final_cuts(self):
        self.prepare({'arm': (self.mask(), .9), 'hand': (self.mask(12), .8)}, both=True)
        self.doc.update(maskOutline=2.5, maskFeather=1.25)
        with patch.dict(os.environ, CUTTR_GPU_MASKS='0'):
            expected = self.engine.process(self.doc)
        for fallback in (False, True):
            queues = []
            def create(*args):
                queue = CutJobQueue(*args, workers=2, gpu_enabled=True)
                if fallback:
                    original = queue.gpu.try_process
                    def unavailable(*args):
                        queue.gpu.disabled = True
                        return original(*args)
                    queue.gpu.try_process = unavailable
                queues.append(queue)
                return queue
            with patch('worker.CutJobQueue', side_effect=create), patch('cut_jobs.MIN_GPU_PIXELS', 0), \
                 patch('gpu_masks.MIN_GPU_PIXELS', 0), patch('cut_jobs.MIN_PARALLEL_PIXELS', 0):
                actual = self.engine.process(self.doc)
            self.assertEqual(actual['metrics'], expected['metrics'])
            self.assertEqual([r['id'] for r in actual['outputs']], [r['id'] for r in expected['outputs']])
            for left, right in zip(expected['outputs'], actual['outputs']):
                for a, b in ((left, right), (left['outlineData'], right['outlineData'])):
                    for key in ('mask', 'image'):
                        with Image.open(self.engine.path(a[key])) as x, Image.open(self.engine.path(b[key])) as y:
                            np.testing.assert_array_equal(np.asarray(x), np.asarray(y))
            self.assertGreater(queues[0].gpu.cpu_jobs if fallback else queues[0].gpu.gpu_jobs, 0)
            self.assertFalse(list(self.engine.directory.glob('cut-jobs-*')))

    def test_real_workers_preserve_pixels_geometry_order_and_input(self):
        self.prepare({'arm': (self.mask(), .9), 'hand': (self.mask(12), .8)}, both=True)
        self.doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        before = copy.deepcopy(self.doc)
        expected = self.engine.process(self.doc, region_outline=3)
        events = []
        self.engine.progress = lambda *args: events.append(self.engine.output_progress)
        with patch('cut_jobs.MIN_PARALLEL_PIXELS', 0):
            actual = self.engine.process(self.doc, region_outline=3)
        self.assertEqual(self.doc, before)
        self.assertEqual(actual['metrics'], expected['metrics'])
        self.assertEqual([e['id'] for e in actual['outputs']], [e['id'] for e in expected['outputs']])
        for old, new in zip(expected['outputs'], actual['outputs']):
            for a, b in ((old, new), (old['outlineData'], new['outlineData'])):
                for key in ('image', 'mask'):
                    with Image.open(self.engine.path(a[key])) as left, Image.open(self.engine.path(b[key])) as right:
                        np.testing.assert_array_equal(np.asarray(left), np.asarray(right))
            def curves(entry):
                return [[{k:v for k,v in vertex.items() if k!='id'} for vertex in c['vertices']] for c in entry['region']['contours']]
            self.assertEqual(curves(old), curves(new))
        self.assertEqual(events[-1], (len(actual['outputs']), len(actual['outputs'])))
        self.engine.validate(actual)
        self.assertFalse(list(self.engine.directory.glob('cut-jobs-*')))

    def test_capacity_uses_available_cpus_and_child_failure_reaches_caller(self):
        queue = CutJobQueue(self.engine.directory, lambda *args: None)
        self.assertEqual(queue.workers, getattr(os, 'process_cpu_count', os.cpu_count)() or 1)
        try:
            with patch('cut_jobs.MIN_PARALLEL_PIXELS', 0):
                queue.submit(dict(directory=str(self.engine.directory), layer=dict(width=256,height=256),
                                  entry={}, settings={}, regions=None, outlineOnly=False))
                with self.assertRaises(KeyError): queue.finish()
        finally:
            queue.close()
        self.assertFalse(Path(queue.context.name).exists())

    @unittest.skipUnless(cuda_available(), 'CUDA/CuPy unavailable')
    def test_cancellation_stops_pipeline_after_real_gpu_processing(self):
        import psutil
        self.prepare({'arm': (self.mask(), .9), 'hand': (self.mask(12), .8)}, both=True)
        self.doc.update(maskOutline=2, maskFeather=1)
        document = self.engine.process(self.doc)
        document['outputBuilds'] = {}
        for entry in document['results']+document['outputs']: entry.pop('outlineData', None)
        marker = self.root/'gpu-started'
        script = """import cut_jobs,gpu_masks,worker,time
from pathlib import Path
cut_jobs.MIN_GPU_PIXELS=0
gpu_masks.MIN_GPU_PIXELS=0
cut_jobs.MIN_PARALLEL_PIXELS=0
original=gpu_masks.GpuMasks.try_process
def hold(self,*args):
    result=original(self,*args)
    Path(MARKER).write_text(str(self.gpu_jobs))
    time.sleep(30)
    return result
gpu_masks.GpuMasks.try_process=hold
worker.serve()
""".replace('MARKER', repr(str(marker)))
        backend = Path(__file__).resolve().parents[1]/'backend'
        running = subprocess.Popen([sys.executable, '-u', '-c', script, str(self.engine.directory)],
            cwd=backend, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            text=True, encoding='utf-8')
        try:
            running.stdin.write(json.dumps(dict(id='cancel-gpu', op='process', document=document))+'\n')
            running.stdin.flush()
            deadline = time.monotonic()+40
            while not marker.exists() and time.monotonic()<deadline: time.sleep(.05)
            self.assertTrue(marker.exists(), 'Pipeline must reach its GPU stage')
            self.assertGreater(int(marker.read_text()), 0, 'Real GPU must execute before cancellation')
        finally:
            descendants = psutil.Process(running.pid).children(recursive=True)
            for child in descendants:
                try: child.kill()
                except psutil.NoSuchProcess: pass
            running.kill()
            running.wait(timeout=10)
            _, alive = psutil.wait_procs(descendants, timeout=10)
            running.stdin.close()
        self.assertFalse(alive)
        self.engine.validate(self.doc)

    def test_worker_tree_cancellation_stops_spawned_cut_jobs(self):
        import psutil
        self.prepare({'arm': (self.mask(), .9), 'hand': (self.mask(12), .8)}, both=True)
        doc = self.engine.process(self.doc)
        doc['outputBuilds'] = {}
        script = "import cut_jobs,worker; cut_jobs.MIN_PARALLEL_PIXELS=0; worker.serve()"
        backend = Path(__file__).resolve().parents[1]/'backend'
        running = subprocess.Popen([sys.executable, '-u', '-c', script, str(self.engine.directory)],
            cwd=backend, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            text=True, encoding='utf-8')
        descendants = []
        try:
            running.stdin.write(json.dumps(dict(id='cancel', op='process', document=doc))+'\n')
            running.stdin.flush()
            deadline = time.monotonic()+30
            while time.monotonic()<deadline:
                descendants = psutil.Process(running.pid).children(recursive=True)
                if len(descendants)>=2: break
                time.sleep(.05)
            self.assertGreaterEqual(len(descendants), 2, 'The request must start real cut worker processes')
        finally:
            descendants = psutil.Process(running.pid).children(recursive=True)
            for child in descendants:
                try: child.kill()
                except psutil.NoSuchProcess: pass
            running.kill()
            running.wait(timeout=10)
            _, alive = psutil.wait_procs(descendants, timeout=10)
            running.stdin.close()
        self.assertFalse(alive)
        self.engine.validate(doc)


if __name__=='__main__':
    unittest.main()
