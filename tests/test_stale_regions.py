"""Saved regions survive setting changes until explicitly recalculated."""
import copy
import unittest
from unittest.mock import patch

import numpy as np
from PIL import Image

import test_separation


class StaleRegions(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def create(self):
        self.prepare({'arms': (self.mask(2, 8, 2, 14), .9), 'legs': (self.mask(10, 16, 2, 14), .8)})
        return self.engine.process(self.doc, regions_only='editable', region_outline=3)

    def test_output_preserves_regions_and_provenance_after_setting_changes(self):
        doc = self.create()
        before = copy.deepcopy(doc['sourceRegions'])
        parts = copy.deepcopy(doc['partRegions'])
        doc.update(samResolution=672, threshold=.7, curveTolerance=2, curveMaxSpan=32, splitIslands=False)
        new_keys = {key for _, _, key in self.engine.desired(doc)}
        with patch.object(self.engine, 'load_model', side_effect=AssertionError('Unexpected SAM inference')):
            result = self.engine.process(doc, region_outline=6)
        self.assertCountEqual(result['sourceRegions'], before)
        self.assertTrue(all(r in result['partRegions'] for r in parts))
        self.assertTrue(result['outputs'])
        self.assertEqual(result['metrics']['generated'], 0)
        self.assertFalse(new_keys.intersection(self.engine.cache), 'Old evidence was cached under new settings')
        self.assertTrue(result['metrics']['coverageVerified'])

    def test_explicit_recalculation_uses_new_resolution_and_outline(self):
        doc = self.create()
        doc['samResolution'] = 672
        mask = self.mask(5, 12, 3, 13)
        for _, _, key in self.engine.desired(doc):
            self.engine.cache[key] = dict(status='Mask ready', cacheKey=key, confidence=.95,
                rawMask=self.engine.png(Image.fromarray(mask.astype(np.uint8)*255), 'masks'))
        result = self.engine.process(doc, regions_only='editable', region_outline=6)
        regions = [r for r in result['sourceRegions'] if not r.get('isAlpha')]
        self.assertTrue(regions)
        self.assertTrue(all(r['samResolution'] == 672 and r['outlineRadius'] == 6 for r in regions))
        self.assertNotEqual(result['sourceRegions'], doc['sourceRegions'])

    def test_removed_prompts_do_not_delete_saved_regions_or_parts(self):
        doc = self.create()
        before = copy.deepcopy(doc['sourceRegions'])
        parts = copy.deepcopy(doc['partRegions'])
        doc['promptLists'][0]['text'] = ''
        result = self.engine.process(doc, region_outline=6)
        self.assertCountEqual(result['sourceRegions'], before)
        self.assertTrue(all(r in result['partRegions'] for r in parts if not r.get('isUnlabeled')))
        old_remainder = next(r for r in parts if r.get('isUnlabeled'))
        remainder = next(r for r in result['partRegions'] if r.get('isUnlabeled'))
        self.assertNotEqual(remainder, old_remainder)
        self.assertEqual(remainder.get('outlineRadius'), 6)
        with Image.open(self.engine.path(result['layers'][0]['image'])) as source, \
             Image.open(self.engine.path(remainder['rawMask'])) as raw:
            np.testing.assert_array_equal(np.asarray(raw) > 0, np.asarray(source.getchannel('A')) > 0)
        target = self.root / 'stale.cuttr'
        self.engine.save(result, target)
        restored = self.engine.load(target)
        self.assertEqual(restored['sourceRegions'], result['sourceRegions'])
        self.assertEqual(restored['partRegions'], result['partRegions'])

    def test_missing_raw_mask_uses_saved_geometry_without_inference(self):
        doc = self.create()
        for region in doc['sourceRegions']:
            region.pop('rawMask', None)
        before = copy.deepcopy(doc['sourceRegions'])
        self.engine.cache.clear()
        doc.update(samResolution=672, threshold=.7)
        with patch.object(self.engine, 'load_model', side_effect=AssertionError('Unexpected SAM inference')):
            result = self.engine.process(doc, region_outline=6)
        self.assertCountEqual(result['sourceRegions'], before)
        self.assertTrue(result['metrics']['coverageVerified'])

    def test_saved_islands_survive_split_setting_changes(self):
        self.prepare({'eyes': (self.mask(2, 8, 2, 14) | self.mask(10, 16, 2, 14), .9)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        before = copy.deepcopy(doc['sourceRegions'])
        doc['splitIslands'] = False
        result = self.engine.process(doc, region_outline=6)
        self.assertCountEqual(result['sourceRegions'], before)
        recalculated = self.engine.process(result, regions_only='editable', region_outline=6)
        self.assertEqual(len([r for r in recalculated['sourceRegions'] if not r.get('isAlpha')]), 1)

    def test_edited_and_deleted_islands_survive_resolution_and_outline_changes(self):
        self.prepare({'eyes': (self.mask(2, 8, 2, 14) | self.mask(10, 16, 2, 14), .9)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        regions = [r for r in doc['sourceRegions'] if not r.get('isAlpha')]
        regions[0]['deleted'] = True
        regions[1]['edited'] = True
        before = copy.deepcopy(doc['sourceRegions'])
        doc.update(samResolution=672, threshold=.7)
        result = self.engine.process(doc, region_outline=6)
        self.assertCountEqual(result['sourceRegions'], before)
        self.assertTrue(result['metrics']['coverageVerified'])


if __name__ == '__main__':
    unittest.main()
