"""The explicit output failsafe consumes saved curves without acquisition."""
import copy
import unittest
from unittest.mock import patch

import test_separation


class OutputRecalculation(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def create(self):
        self.prepare({'arm': (self.mask(2, 9, 2, 13), .9),
                      'leg': (self.mask(11, 17, 2, 13), .8)})
        return self.engine.process(self.doc, regions_only='editable', region_outline=2)

    def rebuild(self, doc):
        with patch.object(self.engine, 'process_all', side_effect=AssertionError('Acquisition pipeline used')), \
             patch.object(self.engine, 'load_model', side_effect=AssertionError('SAM used')), \
             patch.object(self.engine, 'source_prompt_regions', side_effect=AssertionError('Source curves refitted')):
            return self.engine.process(doc, saved_regions_only=True)

    def test_output_uses_saved_curves_despite_new_prompts_and_acquisition_settings(self):
        doc = self.create()
        before = copy.deepcopy(doc['sourceRegions'])
        raw = {r['rawMask']: self.engine.path(r['rawMask']).read_bytes()
               for r in before if r.get('rawMask')}
        doc['promptLists'][0]['text'] = 'a completely new prompt'
        doc.update(threshold=.8, samResolution=672, curveTolerance=4,
                   curveMaxSpan=16, artifactThreshold=1, minIslandAlpha=1)
        self.engine.cache.clear()
        result = self.rebuild(doc)
        self.assertEqual(result['sourceRegions'], before)
        self.assertEqual({r['prompt'] for r in result['outputs'] if not r.get('isUnlabeled')}, {'arm', 'leg'})
        self.assertEqual(result['metrics']['generated'], 0)
        for cut in result['outputs']:
            if not cut.get('isUnlabeled'):
                source = next(r for r in before if r.get('prompt') == cut['prompt'])
                self.assertEqual(cut['region']['contours'], source['contours'])
        for path, data in raw.items():
            self.assertEqual(self.engine.path(path).read_bytes(), data)
        self.engine.validate(result)

    def test_output_without_ready_regions_only_builds_remainder(self):
        with patch.object(self.engine, 'clean_source', side_effect=AssertionError('Acquisition cleanup used')):
            result = self.rebuild(self.doc)
        self.assertTrue(result['outputs'])
        self.assertTrue(all(r.get('isUnlabeled') for r in result['outputs']))
        self.assertEqual(result.get('sourceRegions', []), self.doc.get('sourceRegions', []))
        self.engine.validate(result)

    def test_forces_current_output_to_render_again_and_preserves_input_on_failure(self):
        doc = self.rebuild(self.create())
        before = copy.deepcopy(doc)
        result = self.rebuild(doc)
        self.assertEqual(result['metrics']['rebuiltLayers'], 1)
        self.assertEqual(result['metrics']['reusedLayers'], 0)
        self.assertEqual(result['sourceRegions'], doc['sourceRegions'])
        self.assertNotEqual(result['outputs'][0]['image'], doc['outputs'][0]['image'])
        with patch.object(self.engine, 'queue_cuts', side_effect=RuntimeError('Cancelled')):
            with self.assertRaisesRegex(RuntimeError, 'Cancelled'):
                self.rebuild(doc)
        self.assertEqual(doc, before)

    def test_missing_evidence_and_deleted_curves_never_trigger_sam(self):
        doc = self.create()
        for region in doc['sourceRegions']:
            region.pop('rawMask', None)
            if region.get('prompt') == 'arm':
                region['deleted'] = True
        before = copy.deepcopy(doc['sourceRegions'])
        self.engine.cache.clear()
        result = self.rebuild(doc)
        self.assertEqual(result['sourceRegions'], before)
        self.assertNotIn('arm', [r['prompt'] for r in result['outputs']])
        self.assertIn('leg', [r['prompt'] for r in result['outputs']])
        self.engine.validate(result)


if __name__ == '__main__':
    unittest.main()
