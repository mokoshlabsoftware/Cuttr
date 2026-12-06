"""Separate source prompt matches remain independently editable and portable."""
import copy
import unittest
from unittest.mock import patch

import numpy as np
from PIL import Image

import test_separation
from worker import Engine
from regions import rasterize


class SourceIslands(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def create(self, split=True):
        self.pair = self.mask(3, 17, 1, 6) | self.mask(3, 17, 10, 15)
        self.prepare({'eyes': (self.pair, .9)})
        self.doc['splitIslands'] = split
        self.doc['sourceRegions'] = self.engine.process(self.doc, regions_only=True)
        return [r for r in self.doc['sourceRegions'] if not r['isAlpha']]

    def region_pixels(self, region):
        return np.asarray(rasterize(region, (16, 20))) >= 128

    def test_prompt_splits_before_processing_with_names_holes_and_replacement_identity(self):
        regions = self.create()
        self.assertEqual([r['displayName'] for r in regions], ['eyes · image left', 'eyes · image right'])
        self.assertEqual(len({r['id'] for r in regions}), 2)
        self.assertEqual(len({r['rawMask'] for r in regions}), 1)
        np.testing.assert_array_equal(self.region_pixels(regions[0]) | self.region_pixels(regions[1]), self.pair)
        self.assertFalse((self.region_pixels(regions[0]) & self.region_pixels(regions[1])).any())
        old_ids = {r['id'] for r in self.doc['sourceRegions']}
        recreated = self.engine.process(self.doc, regions_only=True)
        self.assertFalse(old_ids.intersection(r['id'] for r in recreated))
        recreated_prompts = [r for r in recreated if not r['isAlpha']]
        np.testing.assert_array_equal(self.region_pixels(recreated_prompts[0]) | self.region_pixels(recreated_prompts[1]), self.pair)
        self.engine.validate(self.doc)

        hole = self.pair.copy(); hole[7:10, 2:5] = False; hole[18, 2] = True
        self.doc['sourceRegions'] = []
        self.prepare({'eyes': (hole, .9)})
        regions = [r for r in self.engine.process(self.doc, regions_only=True) if not r['isAlpha']]
        self.assertEqual(len(regions), 2)
        self.assertEqual(len(regions[0]['contours']), 3)  # Outer loop, hole, small detached mark.
        np.testing.assert_array_equal(self.region_pixels(regions[0]) | self.region_pixels(regions[1]), hole)

    def test_cap_holes_fills_enclosed_evidence_for_curves_and_ownership(self):
        donut = self.mask(2, 18, 2, 14)
        donut[7:11, 6:10] = False
        self.prepare({'badge': (donut, .9)})
        self.doc.update(splitIslands=False, capHoles=True)

        regions = self.engine.process(self.doc, regions_only=True)
        badge = next(r for r in regions if not r['isAlpha'])
        capped = self.region_pixels(badge)
        self.assertTrue(capped[7:11, 6:10].all())
        self.assertEqual(len(badge['contours']), 1)
        self.assertTrue(badge['capHoles'])
        with Image.open(self.engine.path(badge['rawMask'])) as raw:
            self.assertFalse((np.asarray(raw) >= 128)[7:11, 6:10].any())

        self.doc['sourceRegions'] = regions
        processed = self.engine.process(self.doc)
        output = next(r for r in processed['outputs'] if r['prompt'] == 'badge')
        with Image.open(self.engine.path(output['mask'])) as mask:
            self.assertTrue((np.asarray(mask) > 0)[7:11, 6:10].all())
        refitted = self.engine.refit_regions(processed, {'regionIds': [badge['id']]})
        restored = next(r for r in refitted['sourceRegions'] if r['id'] == badge['id'])
        self.assertEqual(len(restored['contours']), 1)
        self.assertTrue(self.region_pixels(restored)[7:11, 6:10].all())
        self.engine.validate(processed)
        target = self.root / 'cap-holes.cuttr'
        self.engine.save(processed, target)
        reopened = self.engine.load(target)
        self.assertTrue(reopened['capHoles'])
        self.assertTrue(all(r.get('capHoles', False) for r in reopened['sourceRegions'] if not r['isAlpha']))

    def test_edit_refit_and_reload_touch_only_selected_island(self):
        left, right = self.create()
        sibling = copy.deepcopy(right)
        evidence = self.engine.path(left['rawMask']).read_bytes()
        for contour in left['contours']:
            for vertex in contour['vertices']:
                for key in ('y', 'inY', 'outY'): vertex[key] += 1
        left['edited'] = True
        result = self.engine.process(self.doc)
        self.assertEqual(next(r for r in result['sourceRegions'] if r['id'] == right['id']), sibling)
        cuts = [r for r in result['outputs'] if not r.get('isUnlabeled')]
        self.assertEqual(len(cuts), 2)
        self.assertEqual({r['region']['sourceRegionId'] for r in cuts}, {left['id'], right['id']})
        self.assertEqual(evidence, self.engine.path(left['rawMask']).read_bytes())
        target = self.root / 'source-islands.cuttr'
        self.engine.save(result, target)
        other = Engine(self.root / 'reopened')
        loaded = other.load(target)
        with patch.object(other, 'load_model', side_effect=AssertionError('Source islands must work offline')):
            refitted = other.refit_regions(loaded, {'regionIds': [left['id']]})
            processed = other.process(refitted)
        restored_left = next(r for r in refitted['sourceRegions'] if r['id'] == left['id'])
        np.testing.assert_array_equal(self.region_pixels(restored_left), self.mask(3, 17, 1, 6))
        self.assertEqual(next(r for r in refitted['sourceRegions'] if r['id'] == right['id'])['contours'], sibling['contours'])
        other.validate(processed)

    def test_deleting_one_island_keeps_sibling_and_coverage_after_reload(self):
        left, right = self.create()
        left['deleted'] = True
        target = self.root / 'deleted-island.cuttr'
        self.engine.save(self.doc, target)
        other = Engine(self.root / 'reopened')
        doc = other.load(target)
        with patch.object(other, 'load_model', side_effect=AssertionError('Deletion must reuse saved evidence')):
            for _ in range(2):
                doc = other.process(doc)
                self.assertEqual(sum(r['prompt'] == 'eyes' for r in doc['outputs']), 1)
                self.assertTrue(next(r for r in doc['sourceRegions'] if r['id'] == left['id'])['deleted'])
                self.assertIn(right['id'], {r['id'] for r in doc['sourceRegions']})
                total = np.zeros((20, 16), dtype=np.uint8)
                for result in doc['outputs']:
                    with Image.open(other.path(result['ownershipMask'])) as mask:
                        pixels = np.asarray(mask) > 0
                    total += pixels
                    if result['prompt'] == 'eyes':
                        np.testing.assert_array_equal(pixels, self.mask(3, 17, 10, 15))
                np.testing.assert_array_equal(total, np.asarray(self.pixels.getchannel('A')) > 0)
                other.validate(doc)

    def test_split_setting_and_legacy_unedited_union_upgrade(self):
        regions = self.create(split=False)
        self.assertEqual(len(regions), 1)
        self.doc['splitIslands'] = True
        self.doc['sourceRegions'] = self.engine.process(self.doc, regions_only=True)
        self.assertEqual(sum(not r['isAlpha'] for r in self.doc['sourceRegions']), 2)
        self.doc['splitIslands'] = False
        united = [r for r in self.engine.process(self.doc, regions_only=True) if not r['isAlpha']]
        self.assertEqual(len(united), 1)
        np.testing.assert_array_equal(self.region_pixels(united[0]), self.pair)

    def test_create_all_editable_regions_also_splits_source_matches(self):
        self.create()
        result = self.engine.process(self.doc, regions_only='editable')
        self.assertEqual(sum(not r['isAlpha'] for r in result['sourceRegions']), 2)
        self.assertEqual(sum(not r.get('isUnlabeled') for r in result['partRegions']), 2)
        self.assertFalse(result['outputs'])
        self.engine.validate(result)

    def test_deleted_island_does_not_return_or_duplicate_on_threshold_change(self):
        left, right = self.create()
        left['deleted'] = True
        self.doc['threshold'] = .5
        self.prepare({'eyes': (self.pair, .9)})
        result = self.engine.process(self.doc)
        self.engine.validate(result)
        self.assertEqual(sum(r['prompt'] == 'eyes' for r in result['outputs']), 1)
        self.assertEqual(sum(r['prompt'] == 'eyes' for r in result['sourceRegions']), 2)
        for region in result['sourceRegions']:
            if not region['isAlpha']: region['deleted'] = True
        result['threshold'] = .6
        with patch.object(self.engine, 'load_model', side_effect=AssertionError('Fully deleted prompt queried SAM')):
            result = self.engine.process(result)
        self.assertTrue(all(r.get('isUnlabeled') for r in result['outputs']))
        self.engine.validate(result)


if __name__ == '__main__': unittest.main()

