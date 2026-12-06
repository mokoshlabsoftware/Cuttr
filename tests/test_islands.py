"""Alpha islands, duplicate segmentation, and independent persistent cut state."""
import copy
from contextlib import redirect_stderr
import hashlib
import io
import unittest

import numpy as np
from PIL import Image
from psd_tools import PSDImage

import test_project_rules
import test_separation
from separation import island_regions
from outline import settings_for
from layer_names import normalize_layer_names


class Islands(unittest.TestCase):
    setUp = test_project_rules.ProjectRules.setUp
    tearDown = test_project_rules.ProjectRules.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def pair(self):
        return self.mask(3, 17, 1, 6) | self.mask(3, 17, 10, 15)

    def verify(self, doc, expected, engine=None, layer_id='layer-0'):
        engine = engine or self.engine
        total = np.zeros(expected.shape, dtype=np.uint16)
        labeled = np.zeros_like(total)
        source = next(l for l in doc['layers'] if l['id'] == layer_id)
        with Image.open(engine.path(source['image'])) as image:
            rgba = np.array(image)
        for cut in doc['outputs']:
            if cut['layerId'] != layer_id:
                continue
            with Image.open(engine.path(cut['ownershipMask'])) as image:
                pixels = np.array(image) > 0
            total += pixels
            if not cut.get('isUnlabeled'):
                labeled += pixels
            x, y = cut['left']-source['left'], cut['top']-source['top']
            w, h = cut['width'], cut['height']
            reference = rgba[y:y+h, x:x+w].copy()
            with Image.open(engine.path(cut['image'])) as image:
                actual = np.asarray(image)
            np.testing.assert_array_equal(actual[:, :, :3], reference[:, :, :3])
            self.assertTrue(np.all(actual[:, :, 3] <= reference[:, :, 3]))
            visible = np.zeros(expected.shape, dtype=np.uint8)
            visible[y:y+h, x:x+w] = actual[:, :, 3]
            self.assertTrue(np.all(visible[pixels] > 0))
        self.assertTrue(np.all(total <= 1))
        np.testing.assert_array_equal(total > 0, rgba[:, :, 3] > 0)
        np.testing.assert_array_equal(labeled > 0, expected)
        engine.validate(doc)

    def test_pair_has_independent_cuts_offsets_and_spatial_names(self):
        self.prepare({'left eye': (self.pair(), .9)})
        doc = self.engine.process(self.doc)
        labeled = [r for r in doc['outputs'] if not r.get('isUnlabeled')]
        self.assertEqual([r['displayName'] for r in labeled], ['eye · image left', 'eye · image right'])
        self.assertEqual(len({r['id'] for r in labeled}), 2)
        self.assertEqual(len({r['cacheKey'] for r in labeled}), 1)
        self.assertEqual(len({r['rawMask'] for r in labeled}), 1)
        self.verify(doc, self.pair())

    def test_source_alpha_also_defines_islands_and_keeps_partial_alpha(self):
        rgba = np.array(self.pixels)
        rgba[:, :, 3] *= self.pair()
        layer = self.doc['layers'][0]
        layer['image'] = self.engine.png(Image.fromarray(rgba), 'source')
        layer['fingerprint'] = hashlib.sha256(self.engine.path(layer['image']).read_bytes()).hexdigest()
        self.prepare({'legs': (self.mask(0), .9)})
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 2)
        self.verify(doc, self.pair())

    def test_noise_is_preserved_without_extra_layers(self):
        mask = self.pair()
        mask[19, 1] = True
        mask[1, 14] = True
        self.prepare({'eyes': (mask, .9)})
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 3)  # two islands and the untouched remainder
        self.verify(doc, mask)

    def test_single_region_with_noise_and_diagonal_connections_stay_together(self):
        single = self.mask(3, 17, 1, 6)
        single[19, 14] = True
        self.assertEqual(len(island_regions(single)), 1)
        diagonal = np.zeros((12, 12), dtype=bool)
        diagonal[:6, :6] = True
        diagonal[6:, 6:] = True
        self.assertEqual(len(island_regions(diagonal)), 1)

    def test_heavily_fragmented_selection_stays_together(self):
        fragmented = np.zeros((40, 40), dtype=bool)
        for y in (1, 12, 23):
            for x in (1, 12, 23):
                fragmented[y:y+5, x:x+5] = True
        self.assertEqual(len(island_regions(fragmented)), 1)

    def test_duplicate_bilateral_prompts_create_only_two_cuts_and_restore(self):
        self.prepare({'left leg': (self.pair(), .7), 'right leg': (self.pair(), .9)})
        first = self.engine.process(self.doc)
        self.assertEqual(len(first['outputs']), 3)
        self.assertTrue(all(c['prompt'] == 'right leg' for c in first['outputs'] if not c.get('isUnlabeled')))
        self.verify(first, self.pair())
        first['promptLists'][0]['text'] = 'right leg\nleft leg'
        reordered = self.engine.process(first)
        self.assertEqual({c['id'] for c in first['outputs']}, {c['id'] for c in reordered['outputs']})
        reordered['promptLists'][0]['text'] = 'left leg'
        restored = self.engine.process(reordered)
        self.assertEqual(len(restored['outputs']), 3)
        self.assertEqual(restored['metrics']['generated'], 0)
        self.verify(restored, self.pair())

    def test_near_duplicate_islands_keep_union_without_sliver_layers(self):
        other = self.pair()
        other[3, 1] = False
        other[3, 10] = False
        self.prepare({'left eye': (self.pair(), .7), 'right eye': (other, .9)})
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 3)
        self.assertTrue(all(c['mergedDetections'] == 1 for c in doc['outputs'] if not c.get('isUnlabeled')))
        self.verify(doc, self.pair())
        doc['promptLists'][0]['text'] = 'right eye'
        self.verify(self.engine.process(doc), other)

    def test_near_identical_parent_child_islands_move_rims_to_specific_cut(self):
        arm = self.pair()
        forearm = arm.copy()
        forearm[3, 1] = False
        forearm[3, 10] = False
        self.prepare({'arm': (arm, .99), 'forearm': (forearm, .8)})
        log = io.StringIO()
        with redirect_stderr(log):
            doc = self.engine.process(self.doc)
        labeled = [r for r in doc['outputs'] if not r.get('isUnlabeled')]
        self.assertEqual([r['prompt'] for r in labeled], ['forearm', 'forearm'])
        self.assertTrue(all(r['mergedDetections'] == 1 for r in labeled))
        self.assertEqual(doc['metrics']['parentChildCollapses'], 2)
        self.assertEqual(doc['metrics']['parentChildReassignedPixels'], 2)
        self.assertIn('[selection collapse] same name: arm', log.getvalue())
        self.assertIn('-> forearm', log.getvalue())
        self.assertIn('relation=parent-child', log.getvalue())
        self.assertIn('movedPixels=1', log.getvalue())
        self.verify(doc, arm)
        doc['promptLists'][0]['text'] = 'arm'
        restored = self.engine.process(doc)
        self.assertEqual(restored['metrics']['generated'], 0)
        self.assertTrue(all(r.get('isUnlabeled') or r['prompt'] == 'arm' for r in restored['outputs']))
        self.verify(restored, arm)

    def test_contained_details_win_and_subtraction_does_not_split_parent(self):
        self.prepare({'face': (self.mask(), .99), 'eyes': (self.pair(), .6)})
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 3)
        self.assertEqual(sum(c['prompt'] == 'face' for c in doc['outputs']), 1)
        self.verify(doc, self.mask())
        self.prepare({'arm': (self.mask(), .99), 'hand': (self.mask(9, 12), .6)})
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 2)
        self.assertTrue(all(not c.get('islandKey') for c in doc['outputs']))
        self.verify(doc, self.mask())

    def test_cut_state_and_raw_cache_survive_archive_and_reprocess(self):
        self.prepare({'legs': (self.pair(), .9)})
        doc = self.engine.process(self.doc)
        first = doc['outputs'][0]
        doc['layerFolders'] = [dict(id='f', name='One side', scope='Output', sourceLayerId='layer-0', visible=True)]
        for cut in doc['results'] + doc['outputs']:
            if cut['id'] == first['id']:
                cut.update(visible=False, folderId='f')
        doc['maskAdjustments'] = [dict(cutId=first['id'], layerId=first['layerId'], prompt=first['prompt'], maskOutline=2, maskFeather=0)]
        target = self.root / 'islands.cuttr'
        self.engine.save(doc, target)
        other = test_project_rules.Engine(self.root / 'reopened')
        loaded = other.load(target)
        # Archives intentionally normalize display names to ASCII. All other
        # geometry, raw evidence, identity and per-cut state must survive.
        expected = copy.deepcopy(doc)
        normalize_layer_names(expected)
        self.assertEqual(loaded, expected)
        other.load_model = lambda: self.fail('Unexpected inference')
        again = other.process(loaded)
        self.assertEqual(again['metrics']['reused'], 1)
        self.assertEqual([c['id'] for c in again['outputs']], [c['id'] for c in doc['outputs']])
        self.assertFalse(again['outputs'][0]['visible'])
        self.assertTrue(again['outputs'][1]['visible'])
        self.assertEqual(again['outputs'][0]['folderId'], 'f')
        self.assertIsNone(again['outputs'][1]['folderId'])
        self.assertEqual(settings_for(again, again['outputs'][0]), (2, 0))
        self.assertEqual(settings_for(again, again['outputs'][1]), (again['maskOutline'], again['maskFeather']))
        self.verify(again, self.pair(), other)
        outlined = other.outlined_document(again)
        other.validate(outlined)
        self.assertGreaterEqual(outlined['outputs'][1]['width'], again['outputs'][1]['width'])

    def test_toggle_reuses_raw_masks_and_is_reversible(self):
        self.prepare({'leg': (self.pair(), .9)})
        first = self.engine.process(self.doc)
        first['splitIslands'] = False
        together = self.engine.process(first)
        self.assertEqual(len(together['outputs']), 2)
        self.assertNotIn('islandKey', together['outputs'][0])
        self.verify(together, self.pair())
        together['splitIslands'] = True
        split = self.engine.process(together)
        self.assertEqual(split['metrics']['generated'], 0)
        self.assertEqual([c['id'] for c in split['outputs']], [c['id'] for c in first['outputs']])

    def test_independent_sources_and_outlined_psd_export(self):
        self.prepare({'eye': (self.pair(), .9)}, both=True)
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 6)
        for layer in doc['layers']:
            self.verify(doc, self.pair(), layer_id=layer['id'])
        target = self.root / 'islands.psd'
        self.engine.export_outlined(doc, target)
        self.assertFalse((self.root / 'islands-outlined.psd').exists())
        for path in (target,):
            psd = PSDImage.open(path)
            expected = self.engine.outlined_document(doc)
            normalize_layer_names(expected)
            for group, source in zip(psd, doc['layers']):
                cuts = [c for c in expected['outputs'] if c['layerId'] == source['id']]
                for layer, cut in zip(group, cuts):
                    self.assertEqual(layer.name, cut['displayName'])
                    self.assertTrue(layer.has_mask())
                    self.assertEqual(layer.bbox, (source['left'], source['top'], source['left']+source['width'], source['top']+source['height']))
                    with Image.open(self.engine.path(source['image'])) as image:
                        np.testing.assert_array_equal(np.asarray(layer.topil()), np.asarray(image))
                    with Image.open(self.engine.path(cut['mask'])) as mask:
                        np.testing.assert_array_equal(np.asarray(layer.mask.topil()), np.asarray(mask))

    def test_invalid_island_metadata_and_conflicting_raw_evidence_rejected(self):
        self.prepare({'eye': (self.pair(), .9)})
        doc = self.engine.process(self.doc)
        for field, value in [('islandKey', 'bad'), ('islandIndex', 0), ('islandCount', 99), ('rawMask', None)]:
            bad = copy.deepcopy(doc)
            bad['results'][0][field] = value
            with self.assertRaises(ValueError):
                self.engine.validate(bad)
        bad = copy.deepcopy(doc)
        bad['results'][1]['rawMask'] = bad['results'][1]['mask']
        with self.assertRaisesRegex(ValueError, 'Conflicting'):
            self.engine.validate(bad)


if __name__ == '__main__':
    unittest.main(verbosity=2)
