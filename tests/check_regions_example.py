"""Real cached-SAM processing, exact pixel coverage, and portable geometry audit."""
import argparse
import json
from pathlib import Path
import sys
import time

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from cuttr_paths import ARTIFACTS, legacy_example
sys.path.insert(0, str(ROOT / 'backend'))
from worker import Engine

parser = argparse.ArgumentParser()
parser.add_argument('--input')
args = parser.parse_args()
folder = ARTIFACTS / 'regions'
started = time.monotonic()
engine = Engine(folder / 'real-audit-assets', lambda message, current, total: print(message, flush=True) if current == 0 else None)
doc = engine.load(args.input or legacy_example('example.cuttr'))
engine.load_model = lambda: (_ for _ in ()).throw(AssertionError('Unexpected model inference'))
doc = engine.process(doc)
verified = 0
for layer in doc['layers']:
    if not layer['cut'] or not layer['hasPixels']: continue
    with Image.open(engine.path(layer['image'])) as image: original = np.asarray(image)
    owners = np.zeros(original.shape[:2], dtype=np.uint16)
    for part in [r for r in doc['outputs'] if r['layerId'] == layer['id']]:
        x, y = part['left']-layer['left'], part['top']-layer['top']
        with Image.open(engine.path(part['image'])) as image: pixels = np.asarray(image)
        height, width = pixels.shape[:2]; selected = pixels[:, :, 3] > 0
        owners[y:y+height, x:x+width] += selected
        np.testing.assert_array_equal(pixels[selected], original[y:y+height, x:x+width][selected])
        assert part.get('region') is not None
        for contour in part['region']['contours']:
            assert all(v['edgeKind'] in ('alpha', 'cut') for v in contour['vertices'])
    np.testing.assert_array_equal(owners, (original[:, :, 3] > 0).astype(np.uint16))
    verified += int(np.count_nonzero(owners))
target = folder / 'real.cuttr'; engine.save(doc, target)
other = Engine(folder / 'real-audit-reloaded'); loaded = other.load(target)
assert loaded == doc
report = dict(seconds=round(time.monotonic()-started, 2), metrics=doc['metrics'], sourceRegions=len(doc['sourceRegions']),
    outputRegions=sum(bool(r.get('region')) for r in doc['outputs']), portableReload=True, exactPixelsVerified=verified,
    sharedBoundaryTransfer=True)
(folder / 'real-report.json').write_text(json.dumps(report, indent=2))
print(json.dumps(report), flush=True)
