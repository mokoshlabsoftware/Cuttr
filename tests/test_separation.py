"""Pixel ownership, raw-mask recovery, and portable separated projects."""
import copy
from unittest.mock import patch
import unittest
import zipfile

import numpy as np
from PIL import Image
from psd_tools import PSDImage

import test_project_rules
from separation import anatomy, is_child


class Separation(unittest.TestCase):
    setUp = test_project_rules.ProjectRules.setUp
    tearDown = test_project_rules.ProjectRules.tearDown

    def prepare(self, definitions, both=False):
        self.doc['promptLists'][0]['text'] = '\n'.join(definitions)
        self.doc['layers'][1]['cut'] = both
        for layer, prompt, key in self.engine.desired(self.doc):
            mask, confidence = definitions[prompt]
            self.engine.cache[key] = dict(status='Ready', confidence=confidence,
                cacheKey=key, image=layer['image'], mask=self.engine.png(Image.fromarray(mask.astype(np.uint8)*255), 'masks'),
                left=layer['left'], top=layer['top'], width=layer['width'], height=layer['height'])
        # These regressions must exercise the CPU separation path without SAM.
        self.engine.load_model = lambda: self.fail('Unexpected model inference')

    def mask(self, top=1, bottom=20, left=0, right=16):
        mask = np.zeros((20, 16), dtype=bool)
        mask[top:bottom, left:right] = True
        return mask

    def masks(self, doc, engine=None, layer_id='layer-0'):
        engine = engine or self.engine
        masks = {}
        for result in doc['outputs']:
            if result['layerId'] == layer_id:
                with Image.open(engine.path(result['mask'])) as image:
                    masks[result['prompt']] = np.asarray(image) > 0
        return masks

    def ownership_masks(self, doc, engine=None, layer_id='layer-0'):
        engine = engine or self.engine
        masks = {}
        for result in doc['outputs']:
            if result['layerId'] == layer_id:
                with Image.open(engine.path(result['ownershipMask'])) as image:
                    masks[result['prompt']] = np.asarray(image) > 0
        return masks

    def assert_partition(self, doc, expected, engine=None, layer_id='layer-0'):
        masks = self.ownership_masks(doc, engine, layer_id)
        summed = sum(masks.values(), np.zeros(expected.shape, dtype=np.uint16))
        self.assertTrue(np.all(summed <= 1), 'A source pixel belongs to multiple cuts')
        np.testing.assert_array_equal(summed > 0, expected)
        return masks

    def test_hand_forearm_arm_split_and_exact_rgba(self):
        arm, forearm, hand = self.mask(), self.mask(9), self.mask(16)
        self.prepare({'left arm': (arm, .99), 'left forearm': (forearm, .71), 'left hand': (hand, .84)})
        doc = self.engine.process(self.doc)
        masks = self.assert_partition(doc, arm)
        np.testing.assert_array_equal(masks['left hand'], hand)
        np.testing.assert_array_equal(masks['left forearm'], forearm & ~hand)
        np.testing.assert_array_equal(masks['left arm'], arm & ~forearm)
        source = doc['layers'][0]
        for result in doc['outputs']:
            with Image.open(self.engine.path(result['image'])) as image:
                actual = np.asarray(image)
            x, y = result['left']-source['left'], result['top']-source['top']
            expected = np.asarray(self.pixels)[y:y+result['height'], x:x+result['width']].copy()
            np.testing.assert_array_equal(actual[:, :, :3], expected[:, :, :3])
            self.assertTrue(np.all(actual[:, :, 3] <= expected[:, :, 3]))
            visible = np.zeros(masks[result['prompt']].shape, dtype=np.uint8)
            visible[y:y+result['height'], x:x+result['width']] = actual[:, :, 3]
            self.assertTrue(np.all(visible[masks[result['prompt']]] > 0))
        self.engine.validate(doc)

    def test_custom_contained_detail_wins_over_high_confidence_parent(self):
        self.prepare({'jacket': (self.mask(), .99), 'small badge': (self.mask(5, 9, 3, 7), .5)})
        doc = self.engine.process(self.doc)
        masks = self.assert_partition(doc, self.mask())
        np.testing.assert_array_equal(masks['small badge'], self.mask(5, 9, 3, 7))

    def test_partial_overlap_keeps_both_unique_regions_and_is_order_independent(self):
        a, b = self.mask(1, 15), self.mask(8, 20)
        self.prepare({'left forearm': (a, .71), 'right forearm': (b, .9)})
        first = self.engine.process(self.doc)
        expected = self.assert_partition(first, a | b)
        self.assertTrue(np.all(expected['left forearm'][a & ~b]))
        self.assertTrue(np.all(expected['right forearm'][b & ~a]))
        first['promptLists'][0]['text'] = 'right forearm\nleft forearm'
        second = self.engine.process(first)
        for prompt, pixels in self.assert_partition(second, a | b).items():
            np.testing.assert_array_equal(pixels, expected[prompt])

    def test_identical_peers_choose_confidence_and_restore_from_shared_after_reload(self):
        self.prepare({'left forearm': (self.mask(), .71), 'right forearm': (self.mask(), .9)})
        doc = self.engine.process(self.doc)
        self.assertEqual([r['prompt'] for r in doc['outputs']], ['right forearm'])
        self.assertEqual(doc['results'][0]['status'], 'Shared')
        doc['results'][0]['visible'] = False
        target = self.root / 'shared.cuttr'
        self.engine.save(doc, target)
        other = test_project_rules.Engine(self.root / 'reopened')
        loaded = other.load(target)
        self.assertEqual(loaded, doc)
        loaded['promptLists'][0]['text'] = 'left forearm'
        with patch.object(other, 'load_model', side_effect=AssertionError('Unexpected inference')):
            restored = other.process(loaded)
        self.assertEqual(restored['metrics']['generated'], 0)
        self.assertEqual(restored['outputs'][0]['prompt'], 'left forearm')
        self.assertFalse(restored['outputs'][0]['visible'])
        self.assert_partition(restored, self.mask(), other)

    def test_removing_child_restores_parent_and_readding_uses_raw_cache(self):
        self.prepare({'left arm': (self.mask(), .9), 'left forearm': (self.mask(9), .7)})
        first = self.engine.process(self.doc)
        first['promptLists'][0]['text'] = 'left arm'
        restored = self.engine.process(first)
        np.testing.assert_array_equal(self.ownership_masks(restored)['left arm'], self.mask())
        restored['promptLists'][0]['text'] += '\nleft forearm'
        again = self.engine.process(restored)
        self.assertEqual(again['metrics']['generated'], 0)
        np.testing.assert_array_equal(self.ownership_masks(again)['left arm'], self.mask() & ~self.mask(9))

    def test_same_pixels_in_different_sources_do_not_erase_each_other(self):
        self.prepare({'arm': (self.mask(), .9), 'hand': (self.mask(16), .7)}, both=True)
        doc = self.engine.process(self.doc)
        self.assertEqual(len(doc['outputs']), 4)
        for layer in doc['layers']:
            self.assert_partition(doc, self.mask(), layer_id=layer['id'])

    def test_transparent_source_pixels_are_not_owned(self):
        self.prepare({'arm': (self.mask(0), .9), 'hand': (self.mask(0, 1), .7)})
        doc = self.engine.process(self.doc)
        self.assert_partition(doc, self.mask())
        self.assertEqual(doc['results'][1]['status'], 'No mask')

    def test_raw_masks_are_validated_and_missing_archive_asset_is_rejected(self):
        self.prepare({'arm': (self.mask(), .9)})
        doc = self.engine.process(self.doc)
        bad = copy.deepcopy(doc)
        bad['results'][0]['rawMask'] = '../outside.png'
        with self.assertRaises(ValueError):
            self.engine.validate(bad)
        target = self.root / 'missing.cuttr'
        self.engine.save(doc, target)
        with zipfile.ZipFile(target) as archive:
            assets = {n: archive.read(n) for n in archive.namelist() if n != doc['results'][0]['rawMask']}
        with zipfile.ZipFile(target, 'w') as archive:
            for name, content in assets.items():
                archive.writestr(name, content)
        with self.assertRaisesRegex(ValueError, 'missing'):
            self.engine.load(target)
        self.engine.path(doc['results'][0]['rawMask']).unlink()
        self.assertFalse(self.engine.cache_valid(doc['results'][0]))

    def test_export_uses_separated_pixels(self):
        self.prepare({'arm': (self.mask(), .9), 'hand': (self.mask(16), .7)})
        doc = self.engine.process(self.doc)
        doc['exportWithMask'] = False
        target = self.root / 'separated.psd'
        self.engine.export(doc, target)
        exported = PSDImage.open(target)
        for layer, result in zip(exported[0], doc['outputs']):
            with Image.open(self.engine.path(result['image'])) as image:
                np.testing.assert_array_equal(np.asarray(layer.topil()), np.asarray(image))
            self.assertEqual(layer.bbox, (result['left'], result['top'], result['left']+result['width'], result['top']+result['height']))

    def test_anatomical_aliases_and_side_compatibility(self):
        self.assertEqual(anatomy('Left lower-arm'), ('left', 'forearm'))
        self.assertTrue(is_child(anatomy('left hand'), anatomy('left arm')))
        self.assertFalse(is_child(anatomy('right hand'), anatomy('left arm')))
        self.assertTrue(is_child(anatomy('left foot'), anatomy('leg')))
        self.assertTrue(is_child(anatomy('left eye'), anatomy('face')))


if __name__ == '__main__':
    unittest.main(verbosity=2)
