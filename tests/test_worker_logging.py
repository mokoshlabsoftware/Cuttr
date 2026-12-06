"""Library stdout is diagnostic text, never part of the worker JSON protocol."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


class WorkerLogging(unittest.TestCase):
    def test_region_workload_is_sent_separately_from_local_stage_counts(self):
        backend = Path(__file__).resolve().parents[1] / 'backend'
        script = '''
import worker
from region_progress import RegionProgress
def process(self, doc, **kwargs):
    self.region_progress = RegionProgress([], [], set(), False)
    self.region_progress.add(('test',), 'source', 1)
    self.progress('Fitting source regions / layer / prompt', 3, 9)
    self.region_progress = None
    self.progress('Saving project images', 0, 1)
    return {}
worker.Engine.process = process
worker.serve()
'''
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run([sys.executable, '-u', '-c', script, directory], cwd=backend,
                input=json.dumps(dict(id='regions', op='create_editable_regions', document={}))+'\n',
                text=True, encoding='utf-8', capture_output=True, timeout=30, check=True)
        events = [json.loads(line) for line in result.stdout.splitlines()]
        self.assertEqual((events[0]['current'], events[0]['total']), (3, 9))
        self.assertEqual(events[0]['regionWork']['total'], 1)
        self.assertEqual(events[0]['regionWork']['completed'], 0)
        self.assertIsNone(events[0]['regionWork']['remainingSeconds'])
        self.assertNotIn('regionWork', events[1])
        self.assertEqual(events[-1]['event'], 'result')

    def test_output_layer_counts_are_optional_protocol_fields(self):
        backend = Path(__file__).resolve().parents[1] / 'backend'
        script = '''
import worker
def process(self, doc, **kwargs):
    self.output_progress = (2, 5)
    self.progress('Fitting part boundaries / source / arm', 1, 3)
    self.output_progress = None
    self.progress('Saving project images', 0, 1)
    return {}
worker.Engine.process = process
worker.serve()
'''
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run([sys.executable, '-u', '-c', script, directory], cwd=backend,
                input=json.dumps(dict(id='progress', op='process', document={}))+'\n',
                text=True, encoding='utf-8', capture_output=True, timeout=30, check=True)
        events = [json.loads(line) for line in result.stdout.splitlines()]
        self.assertEqual((events[0]['completedLayers'], events[0]['totalLayers']), (2, 5))
        self.assertEqual((events[0]['current'], events[0]['total']), (1, 3))
        self.assertNotIn('completedLayers', events[1])
        self.assertEqual(events[-1]['event'], 'result')

    def test_library_prints_and_tracebacks_do_not_corrupt_responses(self):
        backend = Path(__file__).resolve().parents[1] / 'backend'
        script = '''
import worker
original = worker.Engine.__init__
def noisy_start(self, *args, **kwargs):
    print('Library startup diagnostic')
    original(self, *args, **kwargs)
worker.Engine.__init__ = noisy_start
worker.serve()
'''
        requests = [dict(id=str(i), op=op) for i, op in enumerate(('ping', 'unknown', 'ping'))]
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run([sys.executable, '-u', '-c', script, directory], cwd=backend,
                                    input=''.join(json.dumps(r)+'\n' for r in requests),
                                    text=True, encoding='utf-8', capture_output=True, timeout=30, check=True)
        responses = [json.loads(line) for line in result.stdout.splitlines()]
        self.assertEqual([r['id'] for r in responses], ['0', '1', '2'])
        self.assertEqual([r['event'] for r in responses], ['result', 'error', 'result'])
        self.assertIn('Library startup diagnostic', result.stderr)
        self.assertIn('Traceback', result.stderr)
        self.assertIn('Unknown operation: unknown', result.stderr)

    def test_cuda_oom_reports_an_error_and_accepts_the_next_request(self):
        backend = Path(__file__).resolve().parents[1] / 'backend'
        script = '''
import torch
import worker
calls = 0
def process(self, doc, **kwargs):
    global calls
    calls += 1
    if calls == 1:
        raise torch.cuda.OutOfMemoryError('forced test allocation failure')
    return {'recovered': True}
worker.Engine.process = process
worker.serve()
'''
        requests = [dict(id='oom', op='process', document={}), dict(id='retry', op='process', document={})]
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run([sys.executable, '-u', '-c', script, directory], cwd=backend,
                                    input=''.join(json.dumps(r)+'\n' for r in requests),
                                    text=True, encoding='utf-8', capture_output=True, timeout=30, check=True)
        responses = [json.loads(line) for line in result.stdout.splitlines()]
        self.assertEqual([r['event'] for r in responses], ['error', 'result'])
        self.assertIn('lower SAM 3 resolution', responses[0]['message'])
        self.assertTrue(responses[1]['data']['recovered'])


if __name__ == '__main__':
    unittest.main()
