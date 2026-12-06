"""Output hashes skip unchanged pixel work and survive portable projects."""
import copy
from unittest.mock import patch
import unittest

import test_separation
from worker import Engine


class IncrementalOutput(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def build(self):
        self.prepare({'arm': (self.mask(2, 17), .9), 'hand': (self.mask(12, 17), .8)}, both=True)
        return self.engine.process(self.doc)

    def test_progress_counts_exported_cuts_across_all_sources_and_cache_hits(self):
        events = []
        self.engine.progress = lambda message, current, total: events.append((message, current, total, self.engine.output_progress))
        doc = self.build()
        counters = [e[3] for e in events]
        total = len(doc['outputs'])
        self.assertGreater(total, len(doc['layers']))
        self.assertEqual(counters[0], (0, 0))
        self.assertEqual(counters[-1], (total, total))
        self.assertEqual([c[0] for c in counters], sorted(c[0] for c in counters))
        self.assertEqual([e[3][0] for e in events if e[0].startswith('Finished output layer')], list(range(1, total+1)))
        self.assertIsNone(self.engine.output_progress)
        events.clear()
        self.engine.process(doc)
        self.assertEqual([e[3][0] for e in events if e[0].startswith('Finished output layer')], list(range(1, total+1)))
        self.assertEqual(events[-1][3], (total, total))

    def test_progress_resets_on_failure_and_empty_output(self):
        self.prepare({'arm': (self.mask(), .9)}, both=True)
        with patch.object(self.engine, 'process_all', side_effect=RuntimeError('failed fitting')):
            with self.assertRaisesRegex(RuntimeError, 'failed fitting'):
                self.engine.process(self.doc)
        self.assertIsNone(self.engine.output_progress)

        for layer in self.doc['layers']:
            layer['cut'] = False
        events = []
        self.engine.progress = lambda *args: events.append(self.engine.output_progress)
        self.assertEqual(self.engine.process(self.doc)['outputs'], [])
        self.assertTrue(all(e == (0, 0) for e in events))
        self.assertIsNone(self.engine.output_progress)

    def test_cached_outline_work_finishes_before_layer_is_counted(self):
        doc = self.build()
        doc['maskOutline'] = 5
        before = copy.deepcopy(doc)
        events = []
        self.engine.progress = lambda message, current, total: events.append((message, self.engine.output_progress))
        self.engine.process(doc)
        self.assertEqual(doc, before, 'Outline rendering must not mutate the input document or stamps')
        self.assertEqual([count[0] for message, count in events if message.startswith('Finished output layer')],
                         list(range(1, len(doc['outputs'])+1)))

    def test_unchanged_and_ui_edits_skip_all_pixel_work(self):
        doc = self.build()
        before = copy.deepcopy(doc['outputs'])
        doc['layers'][0].update(name='Renamed', visible=False, x=999)
        doc['outputStale'] = True
        doc['outputs'][0]['visible'] = False
        with patch.object(self.engine, 'process_all', side_effect=AssertionError('Unexpected layer rebuild')), \
             patch('worker.antialias_owned', side_effect=AssertionError('Unexpected outline rebuild')), \
             patch('cut_jobs.CutJobQueue.submit_work', side_effect=AssertionError('Unchanged cut dispatched')):
            result = self.engine.process(doc)
        self.assertEqual(result['metrics']['reusedLayers'], 2)
        self.assertFalse(result['outputs'][0]['visible'])
        self.assertEqual(result['metrics']['rebuiltLayers'], 0)
        self.assertEqual([r['image'] for r in before], [r['image'] for r in result['outputs']])
        self.assertTrue(all(r['layerName'] == 'Renamed' for r in result['outputs'] if r['layerId'] == 'layer-0'))

    def test_region_edit_rebuilds_only_its_source(self):
        doc = self.build()
        region = next(r for r in doc['sourceRegions'] if r['layerId'] == 'layer-0' and not r['isAlpha'])
        region['contours'][0]['vertices'][0]['x'] += 1
        region['edited'] = True
        with patch.object(self.engine, 'process_all', wraps=self.engine.process_all) as rebuild:
            result = self.engine.process(doc)
        self.assertEqual(rebuild.call_count, 1)
        self.assertEqual(result['metrics']['rebuiltLayers'], 1)
        self.assertEqual(result['metrics']['reusedLayers'], 1)
        self.assertEqual([r for r in doc['outputs'] if r['layerId'] == 'layer-1'],
                         [r for r in result['outputs'] if r['layerId'] == 'layer-1'])

    def test_global_outline_and_single_cut_override_skip_segmentation(self):
        doc = self.build()
        doc['maskOutline'] = 4
        with patch.object(self.engine, 'process_all', side_effect=AssertionError('Unexpected segmentation')):
            expanded = self.engine.process(doc)
        self.assertEqual(expanded['metrics']['reusedLayers'], 2)
        for old, new in zip(doc['outputs'], expanded['outputs']):
            self.assertEqual(old['image'], new['image'])
            if not new.get('isUnlabeled'):
                self.assertNotEqual(old['outlineData']['image'], new['outlineData']['image'])
        selected = next(r for r in expanded['outputs'] if not r.get('isUnlabeled'))
        expanded['maskAdjustments'] = [dict(cutId=selected['id'], layerId=selected['layerId'],
            prompt=selected['prompt'], maskOutline=3, maskFeather=0)]
        changed = self.engine.process(expanded)
        rebuilt = [r['id'] for old, r in zip(expanded['outputs'], changed['outputs'])
                   if old['outlineData']['image'] != r['outlineData']['image']]
        self.assertEqual(rebuilt, [selected['id']])

    def test_unchanged_cut_in_changed_source_reuses_rendered_pixels(self):
        doc = self.build()
        before = next(r for r in doc['outputs'] if r['layerId'] == 'layer-0' and r['prompt'] == 'hand')
        region = next(r for r in doc['sourceRegions'] if r['layerId'] == 'layer-0' and r['prompt'] == 'arm')
        # Edit the arm's top edge, far from its contained hand.
        for vertex in region['contours'][0]['vertices']:
            if vertex['y'] == 2:
                vertex['y'] += 1
                vertex['inY'] += 1
                vertex['outY'] += 1
        region['edited'] = True
        result = self.engine.process(doc)
        after = next(r for r in result['outputs'] if r['id'] == before['id'])
        self.assertEqual(result['metrics']['rebuiltLayers'], 1)
        self.assertEqual(after['image'], before['image'])
        self.assertEqual(after['mask'], before['mask'])
        self.assertEqual(after['outlineData']['image'], before['outlineData']['image'])

    def test_portable_cache_and_missing_assets(self):
        doc = self.build()
        filename = self.root / 'incremental.cuttr'
        self.engine.save(doc, filename)
        engine = Engine(self.root / 'reopened')
        loaded = engine.load(filename)
        with patch.object(engine, 'process_all', side_effect=AssertionError('Unexpected rebuild after reload')):
            result = engine.process(loaded)
        self.assertEqual(result['metrics']['reusedLayers'], 2)
        engine.path(result['outputs'][0]['image']).unlink()
        with patch.object(engine, 'load_model', side_effect=AssertionError('Raw evidence should be reused')):
            repaired = engine.process(result)
        self.assertEqual(repaired['metrics']['rebuiltLayers'], 1)
        self.assertTrue(all(engine.path(r['image']).exists() for r in repaired['outputs']))

    def test_ownership_based_output_cache_rebuilds_once_after_reload(self):
        self.prepare({'detail': (self.mask(6, 12, 5, 11), .9)})
        doc = self.engine.process(self.doc, region_outline=3)
        content_hash = self.engine.content_hash
        def legacy_hash(payload):
            return content_hash(dict(payload, version=3))
        with patch.object(self.engine, 'content_hash', side_effect=legacy_hash):
            for layer in doc['layers']:
                if layer['cut']:
                    doc['outputBuilds'][layer['id']]['hash'] = self.engine.layer_build_hash(doc, layer, 3)
        filename = self.root / 'old-output-cache.cuttr'
        self.engine.save(doc, filename)
        other = Engine(self.root / 'upgraded')
        loaded = other.load(filename)
        with patch.object(other, 'load_model', side_effect=AssertionError('Saved evidence should be reused')):
            rebuilt = other.process(loaded, region_outline=3)
        self.assertEqual(rebuilt['metrics']['rebuiltLayers'], 1)
        source = next(r for r in rebuilt['sourceRegions'] if not r.get('isAlpha'))
        cut = next(r for r in rebuilt['outputs'] if r['prompt']=='detail')
        self.assertEqual(cut['region']['contours'], source['contours'])
        with patch.object(other, 'process_all', side_effect=AssertionError('Upgraded output should be cached')):
            reused = other.process(rebuilt, region_outline=3)
        self.assertEqual(reused['metrics']['reusedLayers'], 1)

    def test_removing_source_drops_only_its_output(self):
        doc = self.build()
        doc['layers'][0]['cut'] = False
        result = self.engine.process(doc)
        self.assertEqual(result['metrics']['rebuiltLayers'], 0)
        self.assertEqual(result['metrics']['reusedLayers'], 1)
        self.assertTrue(all(r['layerId'] == 'layer-1' for r in result['outputs']))


if __name__ == '__main__':
    unittest.main()
