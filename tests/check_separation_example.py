"""Verify separation against the example's real, previously generated SAM masks."""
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


def run():
    started = time.monotonic()
    out = ARTIFACTS / 'separation'
    last_message = None
    def progress(message, *_):
        nonlocal last_message
        if message != last_message:
            print(message, flush=True)
            last_message = message
    engine = Engine(out / 'session', progress)
    doc = engine.load(legacy_example('example.cuttr'))
    def no_inference():
        raise AssertionError('Existing example masks should require no new inference')
    engine.load_model = no_inference
    separated = engine.process(doc)
    engine.validate(separated)
    assert separated['metrics']['generated'] == 0
    rows = []
    for layer in doc['layers']:
        with Image.open(engine.path(layer['image'])) as image:
            rgba = np.asarray(image.convert('RGBA'))
        original = (rgba[:, :, 3] > 0) if layer['cut'] else np.zeros(rgba.shape[:2], dtype=bool)
        actual = np.zeros_like(original)
        for result in separated['outputs']:
            if result['layerId'] != layer['id']:
                continue
            with Image.open(engine.path(result['mask'])) as image:
                mask = np.asarray(image) > 0
            assert not np.any(actual & mask), 'Duplicate pixels remain'
            actual |= mask
            x, y = result['left']-layer['left'], result['top']-layer['top']
            with Image.open(engine.path(result['image'])) as image:
                cut = np.asarray(image)
            expected = rgba[y:y+cut.shape[0], x:x+cut.shape[1]].copy()
            expected[:, :, 3] *= mask[y:y+cut.shape[0], x:x+cut.shape[1]]
            np.testing.assert_array_equal(cut, expected)
            assert result.get('outlineData'), 'Processing did not prepare outline data'
        np.testing.assert_array_equal(actual, original)
        rows.append(dict(source=layer['name'], selectedPixels=int(np.count_nonzero(original)),
            cuts=[dict(prompt=r['prompt'], status=r['status'], original=r.get('originalPixels', 0),
                       removed=r.get('removedPixels', 0)) for r in separated['results'] if r['layerId'] == layer['id']]))
    engine.save(separated, out / 'example-separated.cuttr')
    reopened = Engine(out / 'reopened')
    loaded = reopened.load(out / 'example-separated.cuttr')
    assert loaded == separated
    reopened.load_model = no_inference
    again = reopened.process(loaded)
    assert again['metrics']['generated'] == 0 and again['metrics']['reused'] == len({r['cacheKey'] for r in doc['results'] if not r.get('isUnlabeled')})
    assert [r['id'] for r in separated['results']] == [r['id'] for r in again['results']]
    for first, second in zip(separated['results'], again['results']):
        assert (first['status'], first.get('removedPixels', 0)) == (second['status'], second.get('removedPixels', 0))
        if first.get('mask'):
            with Image.open(engine.path(first['mask'])) as a, Image.open(reopened.path(second['mask'])) as b:
                np.testing.assert_array_equal(np.asarray(a), np.asarray(b))
    report = dict(status='passed', metrics=separated['metrics'], sources=rows,
        seconds=round(time.monotonic()-started, 2),
        checks=['Real SAM masks reused without inference', 'No duplicate selected pixels',
                'Complete visible source-pixel coverage including unlabeled remainder', 'Exact source RGBA and offsets',
                'Outline data prepared automatically',
                'Portable raw and separated masks', 'Deterministic reprocessing after reload'])
    (out / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(json.dumps(dict(status=report['status'], metrics=report['metrics'], seconds=report['seconds'])), flush=True)


if __name__ == '__main__':
    run()
