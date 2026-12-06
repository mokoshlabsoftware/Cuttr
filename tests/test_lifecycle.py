"""Integration test against the real example PSD and local SAM 3 checkpoint."""
import json
from pathlib import Path
import sys
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from cuttr_paths import ARTIFACTS, legacy_example
sys.path.insert(0, str(ROOT / 'backend'))
from worker import Engine, BODY, HEAD
from psd_tools import PSDImage
from PIL import Image
import numpy as np


def run():
    started = time.monotonic()
    out = ARTIFACTS / 'lifecycle'
    out.mkdir(parents=True, exist_ok=True)
    def log(message, current=0, total=0):
        print(f'[{time.monotonic() - started:.1f}s] {message} ({current}/{total})', flush=True)
    engine = Engine(out / 'session', log)
    doc = engine.import_psd(legacy_example('example.psd'))
    assert len(doc['layers']) == 5
    assert {l['name'] for l in doc['layers']} == {'schoolUniform', 'sportX', 'sport', 'latex', 'head'}
    original_psd = PSDImage.open(legacy_example('example.psd'))
    for original, imported in zip(original_psd, doc['layers']):
        with Image.open(engine.path(imported['image'])) as image:
            assert np.array_equal(np.array(original.topil().convert('RGBA')), np.array(image)), 'Import changed original raster pixels.'
    doc['promptLists'] = [dict(id='body', name='Body parts', text='\n'.join(BODY), x=60, y=60, expanded=True),
                          dict(id='head', name='Head details', text='\n'.join(HEAD), x=60, y=630, expanded=True)]
    for layer in doc['layers']:
        layer['cut'] = True
        doc['connections'].append(dict(id='link-' + layer['id'], layerId=layer['id'],
                                      promptListId='head' if layer['name'] == 'head' else 'body'))
    doc = engine.process(doc)
    assert len({r['cacheKey'] for r in doc['results'] if not r.get('isUnlabeled')}) == 53
    assert doc['outputs'], 'The real SAM model must produce at least one cut layer.'
    assert all(r['status'] in ('Ready', 'No mask', 'Shared') for r in doc['results'])
    for entry in doc['outputs']:
        layer = next(l for l in doc['layers'] if l['id'] == entry['layerId'])
        with Image.open(engine.path(layer['image'])) as original, Image.open(engine.path(entry['image'])) as cut:
            dx, dy = entry['left'] - layer['left'], entry['top'] - layer['top']
            source = np.array(original.crop((dx, dy, dx + cut.width, dy + cut.height)))
            actual = np.array(cut)
            assert np.array_equal(source[:, :, :3], actual[:, :, :3]), 'Cut changed source RGB pixels.'
            assert np.all(actual[:, :, 3] <= source[:, :, 3]), 'Cut invented opaque pixels.'
    engine.save(doc, out / 'example.cuttr')
    engine.export(doc, out / 'example-output.psd')
    reopened = PSDImage.open(out / 'example-output.psd')
    assert reopened.size == (4730, 4646)
    assert sum(not l.is_group() for l in reopened.descendants()) == len(doc['outputs'])
    for group in reopened:
        entries = [r for r in doc['outputs'] if r['layerName'] == group.name]
        assert [l.name for l in group] == [r.get('displayName') or r['prompt'] for r in entries]
        for layer, entry in zip(group, entries):
            with Image.open(engine.path(entry['image'])) as png:
                assert layer.bbox == (entry['left'], entry['top'], entry['left'] + entry['width'], entry['top'] + entry['height'])
                assert np.array_equal(np.array(layer.topil()), np.array(png)), 'Export pixels differ from cuts.'
    again = Engine(out / 'reopened', log)
    loaded = again.load(out / 'example.cuttr')
    assert loaded == doc, 'Project round trip lost state.'
    # Use the already-loaded GPU model to keep one model resident during testing.
    again.model, again.processor, again.dtype = engine.model, engine.processor, engine.dtype
    unchanged = again.process(loaded)
    assert unchanged['metrics']['generated'] == 0
    assert unchanged['metrics']['reused'] == 53
    loaded['promptLists'][0]['text'] = '\n'.join(BODY[1:] + ['clothing'])
    loaded['outputStale'] = True
    try:
        again.export(loaded, out / 'stale.psd')
        raise AssertionError('Stale output export was accepted.')
    except ValueError:
        pass
    changed = again.process(loaded)
    assert all(r['prompt'] != 'left leg' for r in changed['results'])
    assert len({r['cacheKey'] for r in changed['results'] if r['prompt'] == 'clothing'}) == 4
    assert changed['metrics']['generated'] == 4
    assert changed['metrics']['reused'] == 49
    again.save(changed, out / 'amended.cuttr')
    again.export(changed, out / 'amended-output.psd')
    loaded['connections'] = []
    cleared = again.process(loaded)
    assert cleared['outputs'] and all(r.get('isUnlabeled') for r in cleared['results']), 'Disconnected prompts must leave only unlabeled source pixels.'
    with zipfile.ZipFile(out / 'unsafe.cuttr', 'w') as bad:
        bad.writestr('project.json', json.dumps(doc))
        bad.writestr('../outside.txt', 'invalid')
    try:
        again.load(out / 'unsafe.cuttr')
        raise AssertionError('Unsafe project path was accepted.')
    except ValueError:
        pass
    report = dict(status='passed', requested=53, cutLayers=len(doc['outputs']),
        noMask=[f"{r['layerName']} / {r['prompt']}" for r in doc['results'] if r['status'] == 'No mask'],
        firstRun=doc['metrics'], amendedRun=changed['metrics'], seconds=round(time.monotonic()-started, 2),
        checks=['Exact original PSD raster import', '53 real SAM prompts', 'source RGB and alpha preservation',
                'PSD groups/names/offsets/pixels', 'portable project round trip', 'cache reuse',
                'prompt amendment and removal', 'stale-export rejection', 'disconnect cleanup', 'unsafe archive rejection'])
    (out / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    log('PASS: complete backend lifecycle')


if __name__ == '__main__':
    run()
