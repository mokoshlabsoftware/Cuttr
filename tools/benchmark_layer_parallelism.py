"""Whole-source CPU conversion benchmark; does not change the application.

Example: .venv/Scripts/python.exe tools/benchmark_layer_parallelism.py --input path.cuttr
Each run snapshots the backend and uses private output assets. SAM is forbidden.
"""
from __future__ import annotations

import argparse
import concurrent.futures as futures
import copy
import gc
import hashlib
import json
import multiprocessing as mp
import os
from pathlib import Path
import shutil
import statistics
import sys
import threading
import time

# Applies to this diagnostic and its children only, not the running app.
os.environ['CUDA_VISIBLE_DEVICES'] = '-1'
for variable in ('OMP_NUM_THREADS', 'OPENBLAS_NUM_THREADS', 'MKL_NUM_THREADS'):
    os.environ[variable] = '1'

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from cuttr_paths import ARTIFACTS
ASSET_FIELDS = {'image', 'thumbnail', 'mask', 'rawMask', 'baseImage', 'baseMask',
                'sourceImage', 'sourcePsd', 'sourcePreview'}
COLLECTIONS = ('results', 'outputs', 'sourceRegions', 'partRegions')
ENGINE = None
BASE = None


def initialize(snapshot, base, ready, barrier):
    global ENGINE, BASE
    BASE = Path(base)
    sys.path.insert(0, snapshot)
    import torch
    torch.set_num_threads(1)
    torch.set_num_interop_threads(1)
    from worker import Engine

    class IsolatedEngine(Engine):
        def path(self, relative):
            target = super().path(relative)
            shared = BASE / 'shared' / relative
            return target if target.exists() or not shared.is_file() else shared

        def load_model(self):
            raise AssertionError('Benchmark requires saved SAM evidence; inference is forbidden')

    ENGINE = IsolatedEngine
    ready.put(os.getpid())
    barrier.wait(timeout=180)


def ready_job():
    return os.getpid()


def rebase_assets(value, engine):
    if isinstance(value, list):
        for item in value:
            rebase_assets(item, engine)
    elif isinstance(value, dict):
        for key, item in value.items():
            if key in ASSET_FIELDS and isinstance(item, str):
                value[key] = engine.path(item).relative_to(BASE).as_posix()
            elif isinstance(item, (dict, list)):
                rebase_assets(item, engine)


def convert_layer(task):
    task_file, run_name = task
    started = time.perf_counter()
    request = json.loads(Path(task_file).read_text(encoding='utf-8'))
    layer = next(l for l in request['layers'] if l['cut'] and l['hasPixels'])
    output = BASE / run_name / layer['id']
    output.mkdir(parents=True, exist_ok=True)
    # Library diagnostics are per-job files, never concurrent protocol output.
    with (output / 'worker.log').open('w', encoding='utf-8') as log:
        old_stderr = sys.stderr
        sys.stderr = log
        try:
            engine = ENGINE(output)
            result = engine.process(request)
        finally:
            sys.stderr = old_stderr
    assert result['metrics']['generated'] == 0
    assert result['metrics']['rebuiltLayers'] == 1
    rebase_assets(result, engine)
    manifest = output / 'result.json'
    manifest.write_text(json.dumps(result, ensure_ascii=False, separators=(',', ':')), encoding='utf-8')
    return dict(layerId=layer['id'], name=layer['name'], seconds=time.perf_counter()-started,
                manifest=str(manifest), metrics=result['metrics'], pid=os.getpid())


class MemorySampler:
    def __init__(self):
        import psutil
        self.psutil = psutil
        self.process = psutil.Process()
        self.stop = threading.Event()
        self.rss = self.private = 0
        self.minimum_available = psutil.virtual_memory().available
        self.thread = threading.Thread(target=self.sample, daemon=True)

    def sample(self):
        while not self.stop.is_set():
            rss = private = 0
            for process in [self.process] + self.process.children(recursive=True):
                try:
                    info = process.memory_info()
                    rss += info.rss
                    private += getattr(info, 'private', info.vms)
                except self.psutil.Error:
                    pass
            self.rss = max(self.rss, rss)
            self.private = max(self.private, private)
            self.minimum_available = min(self.minimum_available, self.psutil.virtual_memory().available)
            self.stop.wait(.25)

    def __enter__(self):
        self.thread.start()
        return self

    def __exit__(self, *args):
        self.stop.set()
        self.thread.join()

    def report(self):
        return dict(peakTreeRssMiB=round(self.rss/2**20, 1),
                    peakTreePrivateMiB=round(self.private/2**20, 1),
                    minimumSystemAvailableMiB=round(self.minimum_available/2**20, 1))


def prepare(input_path, base):
    started = time.perf_counter()
    snapshot = base/'backend'
    snapshot.mkdir(parents=True)
    for source in (ROOT/'backend').glob('*.py'):
        shutil.copy2(source, snapshot/source.name)
    sys.path.insert(0, str(snapshot))
    from worker import Engine
    engine = Engine(base/'shared')
    doc = engine.load(input_path)
    active = [l for l in doc['layers'] if l['cut'] and l['hasPixels']]
    task_dir = base/'tasks'
    task_dir.mkdir()
    task_files = []
    for layer in active:
        request = dict(doc)
        request['layers'] = [dict(l, cut=l['id']==layer['id']) for l in doc['layers']]
        for field in COLLECTIONS:
            request[field] = [r for r in doc.get(field, []) if r['layerId']==layer['id']]
        request['outputBuilds'] = {}  # Always rebuild; never time final-output cache hits.
        request['outputStale'] = True
        # Retain original evidence/geometry; prevent previous rendered cuts and
        # outlines from turning this into a cache-hit benchmark.
        request = copy.deepcopy(request)
        for entry in request['results'] + request['outputs']:
            entry.pop('renderHash', None)
            entry.pop('outlineData', None)
        target = task_dir/(layer['id']+'.json')
        target.write_text(json.dumps(request, ensure_ascii=False, separators=(',', ':')), encoding='utf-8')
        task_files.append(str(target))
    skeleton = {k:v for k,v in doc.items() if k not in (*COLLECTIONS, 'outputBuilds', 'metrics')}
    # All skeleton assets belong to the immutable shared session.
    def shared_paths(value):
        if isinstance(value, list):
            for item in value: shared_paths(item)
        elif isinstance(value, dict):
            for key, item in value.items():
                if key in ASSET_FIELDS and isinstance(item, str): value[key]='shared/'+item
                elif isinstance(item, (dict, list)): shared_paths(item)
    skeleton = copy.deepcopy(skeleton)
    shared_paths(skeleton)
    info = dict(inputName=Path(input_path).name, inputSha256=hashlib.file_digest(open(input_path,'rb'),'sha256').hexdigest(),
        activeLayers=[dict(id=l['id'], name=l['name'], width=l['width'], height=l['height']) for l in active],
        savedResults=len(doc['results']), savedOutputs=len(doc['outputs']),
        preparationSeconds=round(time.perf_counter()-started, 3),
        backendHashes={p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in snapshot.glob('*.py')})
    del engine, doc, request
    gc.collect()
    return snapshot, task_files, skeleton, info


def assemble(completed, skeleton, destination):
    merged = dict(skeleton, results=[], outputs=[], sourceRegions=[], partRegions=[], outputBuilds={}, metrics={})
    for result in completed:
        layer_doc = json.loads(Path(result['manifest']).read_text(encoding='utf-8'))
        for field in COLLECTIONS:
            merged[field].extend(layer_doc.get(field, []))
        merged['outputBuilds'].update(layer_doc['outputBuilds'])
        for key, value in layer_doc['metrics'].items():
            if isinstance(value, bool):
                merged['metrics'][key] = merged['metrics'].get(key, True) and value
            elif key=='peakReservedMiB':
                merged['metrics'][key] = max(merged['metrics'].get(key, 0), value)
            else:
                merged['metrics'][key] = merged['metrics'].get(key, 0)+value
    merged.update(hasProcessed=True, outputStale=False)
    destination.write_text(json.dumps(merged, ensure_ascii=False, separators=(',', ':')), encoding='utf-8')
    return merged


def fidelity_signature(doc, base):
    """Compare pixels, geometry and stable metadata; exclude generated asset/vertex IDs."""
    import numpy as np
    from PIL import Image
    images = {}
    def pixel_hash(path):
        if path not in images:
            with Image.open(base/path) as image:
                images[path] = (image.mode, image.size, hashlib.sha256(np.asarray(image).tobytes()).hexdigest())
        return images[path]

    def geometry(region):
        if not region: return None
        value = dict(region)
        for key in ('id', 'rawMask', 'sourceVertexId', 'sourceEndVertexId'):
            value.pop(key, None)
        value['contours'] = [dict(c, vertices=[{k:v for k,v in vertex.items() if k!='id'} for vertex in c['vertices']])
                             for c in region['contours']]
        return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(',', ':')).encode()).hexdigest()

    components = dict(metrics=doc['metrics'])
    for field in COLLECTIONS:
        signatures = []
        for entry in doc[field]:
            if field in ('sourceRegions', 'partRegions'):
                value = dict(geometry=geometry(entry), rawMask=pixel_hash(entry['rawMask']) if entry.get('rawMask') else None)
            else:
                value = {k:v for k,v in entry.items() if k not in (*ASSET_FIELDS, 'region', 'outlineData', 'renderHash')}
                for key in ('image', 'mask', 'rawMask'):
                    if entry.get(key): value[key]=pixel_hash(entry[key])
                value['region'] = geometry(entry.get('region'))
                if entry.get('outlineData'):
                    outline = entry['outlineData']
                    value['outline'] = {k:v for k,v in outline.items() if k not in (*ASSET_FIELDS, 'hash')}
                    for key in ('image', 'mask'): value['outline'][key]=pixel_hash(outline[key])
            signatures.append(value)
        components[field] = hashlib.sha256(json.dumps(signatures, sort_keys=True, separators=(',', ':')).encode()).hexdigest()
    return components


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--input', required=True)
    parser.add_argument('--workers', nargs='+', type=int, default=[1, 2, 4, 8])
    parser.add_argument('--trials', type=int, default=3)
    args = parser.parse_args()
    if args.trials<1 or any(w<1 or w>8 for w in args.workers): parser.error('Use 1–8 workers and at least one trial')
    base=ARTIFACTS/'whole-layer-benchmark'/time.strftime('%Y%m%d-%H%M%S')
    base.mkdir(parents=True)
    print('RESULT_DIRECTORY',base,flush=True)
    snapshot,tasks,skeleton,info=prepare(args.input,base)
    report=dict(info, trials=args.trials, configurations={}, fidelity='pending',
        scope='Forced whole-source rebuild from saved regions and SAM evidence, new rendered/outlined assets; input preparation and fidelity hashing excluded. Job JSON read, CPU conversion, output JSON, IPC and merged manifest assembly included. CUDA disabled; native math threads=1.')
    report_path=base/'report.json'
    baseline=None
    ctx=mp.get_context('spawn')
    for workers in args.workers:
        queue=ctx.Queue()
        barrier=ctx.Barrier(workers+1)
        started=time.perf_counter()
        with futures.ProcessPoolExecutor(max_workers=workers, mp_context=ctx,
            initializer=initialize, initargs=(str(snapshot),str(base),queue,barrier)) as pool:
            ready_futures=[pool.submit(ready_job) for _ in range(workers)]
            pids=[queue.get(timeout=180) for _ in range(workers)]
            barrier.wait(timeout=180)
            for future in ready_futures: future.result(timeout=180)
            config=dict(startupSeconds=time.perf_counter()-started, pids=pids, runs=[])
            report['configurations'][str(workers)]=config
            print('START',workers,'workers; startup',round(config['startupSeconds'],2),flush=True)
            for trial in range(args.trials):
                run_name=f'w{workers}-r{trial+1}'
                (base/run_name).mkdir()
                with MemorySampler() as memory:
                    started=time.perf_counter()
                    submitted={pool.submit(convert_layer,(task,run_name)):i for i,task in enumerate(tasks)}
                    completed=[None]*len(tasks)
                    for future in futures.as_completed(submitted):
                        result=future.result()
                        completed[submitted[future]]=result
                        print('LAYER',workers,trial+1,result['name'],round(result['seconds'],2),flush=True)
                    jobs_finished=time.perf_counter()
                    merged=assemble(completed,skeleton,base/run_name/'merged.json')
                    elapsed=time.perf_counter()-started
                verification_started=time.perf_counter()
                signature=fidelity_signature(merged,base)
                if baseline is None: baseline=signature
                if signature!=baseline:
                    mismatches=[k for k in baseline if baseline[k]!=signature[k]]
                    raise AssertionError('Fidelity mismatch: '+str(mismatches))
                run=dict(trial=trial+1,seconds=elapsed,jobPhaseSeconds=jobs_finished-started,
                    assemblySeconds=time.perf_counter()-verification_started, # replaced below
                    verificationSeconds=time.perf_counter()-verification_started,
                    layers=completed,outputs=len(merged['outputs']),**memory.report())
                run['assemblySeconds']=elapsed-run['jobPhaseSeconds']
                config['runs'].append(run)
                config['medianSeconds']=statistics.median(r['seconds'] for r in config['runs'])
                report['fidelity']='all completed runs match; generated SAM masks=0'
                report_path.write_text(json.dumps(report,indent=2),encoding='utf-8')
                print('RUN',workers,trial+1,round(elapsed,2),'seconds; peak private MiB',memory.report()['peakTreePrivateMiB'],flush=True)
                del merged, signature
                gc.collect()
        queue.close()
        queue.join_thread()
    serial=report['configurations'].get('1',{}).get('medianSeconds')
    for config in report['configurations'].values():
        if serial:
            config['speedup']=serial/config['medianSeconds']
            config['timeReductionPercent']=100*(1-config['medianSeconds']/serial)
    report_path.write_text(json.dumps(report,indent=2),encoding='utf-8')
    print('COMPLETE',report_path,flush=True)


if __name__=='__main__':
    main()
