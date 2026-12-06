"""CPU preparation -> shared GPU queue -> CPU encoding, using bounded disk handoffs."""
import copy
import hashlib
from pathlib import Path
import uuid

import numpy as np
from PIL import Image


def prepare(job, engine, entry):
    outlined = copy.deepcopy(entry)
    source_path = engine.path(job['layer']['image'])
    with Image.open(source_path) as original:
        source = original.convert('RGBA')
    try:
        prepared = engine.prepare_outline(job['settings'], job['layer'], outlined, source,
                                          hashlib.sha256(source_path.read_bytes()).hexdigest())
        if prepared is None:
            entry['outlineData'] = outlined['outlineData']
            return dict(entry=entry)
        base, stamp = prepared
        prefix = Path(job['temporary'])/uuid.uuid4().hex
        paths = [str(prefix)+suffix for suffix in ('.mask.npy', '.alpha.npy')]
        np.save(paths[0], np.asarray(base), allow_pickle=False)
        np.save(paths[1], np.asarray(source.getchannel('A')), allow_pickle=False)
        return dict(entry=entry, layer=job['layer'], directory=job['directory'],
                    planes=paths, stamp=stamp, gpu=False)
    finally:
        source.close()


def transform(packet, gpu):
    base, alpha = [np.load(p, allow_pickle=False) for p in packet['planes']]
    stamp = packet['stamp']
    result = gpu.try_process(base, alpha, stamp['outline'], stamp['feather'])
    if result is not None:
        for path, plane in zip(packet['planes'], result): np.save(path, plane, allow_pickle=False)
        packet['gpu'] = True
    return packet


def encode(packet):
    from worker import Engine
    from gpu_masks import cpu_masks
    engine = Engine(packet['directory'])
    try:
        mask, alpha = [np.load(p, allow_pickle=False) for p in packet['planes']]
        if not packet['gpu']:
            stamp = packet['stamp']
            mask, alpha = cpu_masks(mask, alpha, stamp['outline'], stamp['feather'])
        entry = packet['entry']
        outlined = dict(entry)
        with Image.open(engine.path(packet['layer']['image'])) as source:
            engine.apply_outline(packet['layer'], outlined, source, Image.fromarray(mask),
                                 Image.fromarray(alpha), packet['stamp'])
        entry['outlineData'] = outlined['outlineData']
        return entry
    finally:
        for path in packet['planes']: Path(path).unlink(missing_ok=True)
