"""Artifact-only layers: final alpha, strict area boundary, and recovery."""
import copy
import hashlib
import unittest

import numpy as np
from PIL import Image
from psd_tools import PSDImage

import test_separation
from separation import largest_alpha_island
from worker import Engine


class ArtifactCleanup(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def fragments(self):
        return self.mask(2, 5, 1, 4) | self.mask(10, 13, 10, 13) | self.mask(17, 18, 3, 10)

    def test_connected_area_counts_diagonals_not_bounds_or_total(self):
        self.assertEqual(largest_alpha_island(np.eye(20, dtype=bool)), 20)
        self.assertEqual(largest_alpha_island(self.fragments()), 9)
        self.assertEqual(largest_alpha_island(np.zeros((3, 3), dtype=bool)), 0)

    def test_removes_fragmented_layer_with_large_total_before_outline(self):
        self.prepare({'remains': (self.fragments(), .9)})
        self.doc.update(artifactThreshold=20, splitIslands=False, maskOutline=100, maskFeather=100)
        doc = self.engine.process(self.doc)
        result = next(r for r in doc['results'] if r['prompt'] == 'remains')
        # Every fragment is below the threshold: nothing becomes a region or a
        # cut. Rejected pixels are excluded from the unlabeled remainder too.
        self.assertEqual(result['status'], 'No mask')
        self.assertIsNone(result['image'])
        self.assertNotIn('outlineData', result)
        self.assertEqual(doc['metrics']['artifactPixels'], 0)
        self.assertEqual(doc['metrics']['artifactLayers'], 0)
        self.assertEqual(doc['metrics']['preOutlineArtifactIslands'], 3)
        self.assertEqual(doc['metrics']['preOutlineArtifactPixels'], 25)
        self.assertTrue(doc['metrics']['coverageVerified'])
        self.assertTrue(all(r.get('isUnlabeled') for r in doc['outputs']))
        self.assertEqual(doc['metrics']['sourcePixels'], sum(doc['metrics'][k] for k in ('assignedPixels', 'unlabeledPixels', 'artifactPixels')))
        self.engine.validate(doc)
        exported = self.engine.export_outlined(doc, self.root / 'clean.psd')
        for path in (exported['path'],):
            self.assertEqual([l.name for l in PSDImage.open(path)[0]], ['unlabeled'])

    def test_threshold_is_strict_and_drops_specks_before_the_outline(self):
        block = self.mask(2, 6, 1, 6)
        self.prepare({'detail': (block | self.mask(15, 16, 12, 13), .9)})
        self.doc.update(artifactThreshold=20, splitIslands=False)
        doc = self.engine.process(self.doc)
        self.assertEqual(doc['metrics']['preOutlineArtifactIslands'], 1)
        self.assertEqual(doc['metrics']['preOutlineArtifactPixels'], 1)
        result = next(r for r in doc['outputs'] if not r.get('isUnlabeled'))
        with Image.open(self.engine.path(result['ownershipMask'])) as mask:
            np.testing.assert_array_equal(np.asarray(mask) > 0, block)
        doc['artifactThreshold'] = 21
        self.assertEqual(self.engine.process(doc)['results'][0]['status'], 'No mask')

    def test_fragment_drops_before_ownership_and_duplicate_detection_shares(self):
        hand = self.mask(3, 15, 2, 12)
        arm = hand | self.mask(18, 19, 2, 9)  # 7 px fragment, below the threshold
        self.prepare({'arm': (arm, .9), 'hand': (hand, .8)})
        self.doc.update(artifactThreshold=20, splitIslands=False)
        doc = self.engine.process(self.doc)
        # The fragment is gone before ownership: arm and hand evidence match,
        # the anatomical child wins the block, and arm has nothing unique left.
        self.assertEqual(next(r for r in doc['results'] if r['prompt'] == 'arm')['status'], 'Shared')
        self.assertEqual(next(r for r in doc['results'] if r['prompt'] == 'hand')['status'], 'Ready')
        self.assertEqual(doc['metrics']['artifactPixels'], 0)

    def test_source_alpha_and_unlabeled_remainder_are_filtered_and_restorable(self):
        rgba = np.array(self.pixels)
        rgba[:, :, 3] = self.fragments().astype(np.uint8)  # Faint alpha still counts.
        self.doc['layers'][0]['image'] = self.engine.png(Image.fromarray(rgba), 'source')
        self.doc['layers'][0]['fingerprint'] = hashlib.sha256(self.engine.path(self.doc['layers'][0]['image']).read_bytes()).hexdigest()
        self.prepare({'tiny': (self.mask(2, 5, 1, 4), .9)})
        self.doc.update(splitIslands=False)
        self.doc = self.engine.process(self.doc)
        self.doc.update(artifactThreshold=20)
        doc = self.engine.process(self.doc)
        self.assertEqual(doc['outputs'], [])
        self.assertEqual(doc['metrics']['rejectedPixels'], 25)
        self.assertEqual(doc['metrics']['artifactLayers'], 0)
        self.engine.validate(doc)
        target = self.root / 'clean.cuttr'
        self.engine.save(doc, target)
        engine = Engine(self.root / 'reopened')
        loaded = engine.load(target)
        self.assertEqual(loaded, doc)
        engine.load_model = lambda: self.fail('Cleanup must reuse cached masks')
        self.assertEqual(engine.process(loaded)['outputs'], [])
        loaded['artifactThreshold'] = 0
        restored = engine.process(loaded)
        self.assertEqual(len(restored['outputs']), 2)
        self.assertTrue(restored['metrics']['coverageVerified'])
        self.assertEqual(restored['metrics']['generated'], 0)
        self.assertEqual(restored['metrics']['artifactPixels'], 0)

    def test_small_islands_drop_out_before_splitting_and_outline(self):
        self.prepare({'eyes': (self.mask(2, 6, 1, 6) | self.mask(10, 13, 10, 13), .9)})
        self.doc.update(artifactThreshold=20, splitIslands=True)
        doc = self.engine.process(self.doc)
        parts = [r for r in doc['results'] if not r.get('isUnlabeled')]
        self.assertEqual([r['status'] for r in parts], ['Ready'])
        # The 9 px island never becomes a cut or part of the remainder.
        with Image.open(self.engine.path(parts[0]['ownershipMask'])) as mask:
            np.testing.assert_array_equal(np.asarray(mask) > 0, self.mask(2, 6, 1, 6))
        remainder = next(r for r in doc['outputs'] if r.get('isUnlabeled'))
        with Image.open(self.engine.path(remainder['ownershipMask'])) as mask:
            self.assertFalse((np.asarray(mask) > 0)[10:13, 10:13].any())
        self.engine.validate(doc)

    def rejected(self, doc, engine=None):
        engine = engine or self.engine
        region = next(r for r in doc['sourceRegions'] if r.get('isRejected'))
        self.assertTrue(region['isAlpha'])  # Diagnostic cannot be selected or edited.
        with Image.open(engine.path(region['rawMask'])) as mask:
            return np.asarray(mask) > 0

    def test_clean_source_reaches_encoder_before_sam_selection(self):
        from types import SimpleNamespace
        from unittest.mock import Mock
        import torch

        solid = self.mask(2, 8, 2, 10)
        tiny = self.mask(12, 13, 2, 3)
        faint = self.mask(15, 19, 6, 10)
        rgba = np.array(self.pixels)
        rgba[:, :, 3] = solid.astype(np.uint8)*255
        rgba[tiny, 3] = 255
        rgba[faint, 3] = 5
        layer = self.doc['layers'][0]
        layer['image'] = self.engine.png(Image.fromarray(rgba), 'source')
        layer['fingerprint'] = hashlib.sha256(self.engine.path(layer['image']).read_bytes()).hexdigest()
        self.doc['layers'][1]['cut'] = False
        self.doc['promptLists'][0]['text'] = 'detail'
        self.doc.update(artifactThreshold=10, minIslandAlpha=4)
        original = copy.deepcopy(self.doc)
        seen = []
        def encode(cleaned):
            with Image.open(self.engine.path(cleaned['image'])) as image:
                seen.append(np.array(image))
            return None
        self.engine.vision_for = encode
        self.engine.load_model = lambda resolution: None
        self.engine.validate_prompt_lengths = lambda prompts: None
        self.engine.processor = lambda **kwargs: SimpleNamespace(to=lambda *args: {})
        self.engine.model = Mock(return_value=SimpleNamespace(pred_logits=torch.tensor([[10.]]),
            presence_logits=torch.tensor([[10.]]), pred_masks=torch.full((1, 1, 20, 16), 10.)))
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=5)
        self.assertEqual(len(seen), 1)
        np.testing.assert_array_equal(seen[0][:, :, 3] > 0, solid)
        np.testing.assert_array_equal(self.rejected(doc), tiny | faint)
        self.assertEqual(self.doc, original)
        self.assertEqual(doc['layers'], original['layers'])
        with Image.open(self.engine.path(layer['image'])) as image:
            np.testing.assert_array_equal(np.asarray(image), rgba)

    def test_rejected_sam_pixels_stay_absent_through_outline_save_and_reuse(self):
        solid = self.mask(2, 8, 2, 10)
        tiny = self.mask(12, 13, 2, 3)
        self.prepare({'detail': (solid | tiny, .9)})
        self.doc.update(artifactThreshold=10, maskOutline=4, maskFeather=1)
        doc = self.engine.process(self.doc, region_outline=4)
        np.testing.assert_array_equal(self.rejected(doc), tiny)
        self.assertEqual(doc['metrics']['rejectedPixels'], 1)
        target = self.root / 'red.cuttr'
        self.engine.save(doc, target)
        engine = Engine(self.root / 'red-reopened')
        loaded = engine.load(target)
        np.testing.assert_array_equal(self.rejected(loaded, engine), tiny)
        engine.load_model = lambda *args: self.fail('Unchanged cleanup must reuse masks')
        for result_doc in (engine.process(loaded, region_outline=4), engine.outlined_document(loaded)):
            for entry in result_doc['outputs']:
                source = result_doc['layers'][0]
                x, y = entry['left']-source['left'], entry['top']-source['top']
                with Image.open(engine.path(entry['image'])) as image:
                    alpha = np.zeros((20, 16), dtype=np.uint8)
                    alpha[y:y+image.height, x:x+image.width] = np.asarray(image.getchannel('A'))
                self.assertFalse(alpha[tiny].any())
        masked = self.root / 'rejected-mask.psd'
        engine.export_outlined(loaded, masked)
        for layer in (l for l in PSDImage.open(masked).descendants() if not l.is_group()):
            source = loaded['layers'][0]
            mask = np.asarray(layer.mask.topil())
            x, y = source['left']-layer.left, source['top']-layer.top
            self.assertEqual(mask[12+y, 2+x], 0)
        loaded['artifactThreshold'] = 0
        restored = engine.process(loaded, region_outline=4)
        self.assertFalse(any(r.get('isRejected') for r in restored['sourceRegions']))
        self.assertEqual(restored['metrics']['rejectedPixels'], 0)

    def test_blank_cleaned_source_skips_sam_and_stays_red(self):
        self.doc['artifactThreshold'] = 1000
        self.engine.load_model = lambda *args: self.fail('Empty cleaned image must not reach SAM')
        doc = self.engine.process(self.doc)
        self.assertEqual(doc['outputs'], [])
        self.assertEqual(doc['metrics']['generated'], 0)
        self.assertTrue(self.rejected(doc)[1:].all())

    def test_refit_and_preview_apply_selection_rejection_and_restore(self):
        solid = self.mask(2, 8, 2, 10)
        tiny = self.mask(12, 13, 2, 3)
        self.prepare({'detail': (solid | tiny, .9)})
        doc = self.engine.process(self.doc, regions_only='editable')
        region = next(r for r in doc['sourceRegions'] if not r.get('isAlpha'))
        doc['artifactThreshold'] = 10
        refitted = self.engine.refit_regions(doc, dict(regionIds=[region['id']], regionOutline=3))
        np.testing.assert_array_equal(self.rejected(refitted), tiny)
        preview = self.engine.preview_prompt(refitted, dict(layerId='layer-0', prompt='detail'))
        with Image.open(self.engine.path(preview['selectionMask'])) as mask:
            self.assertFalse((np.asarray(mask) > 0)[tiny].any())
        with Image.open(self.engine.path(preview['image'])) as image:
            self.assertEqual(image.getpixel((2, 12))[:3], (255, 64, 80))
        refitted['artifactThreshold'] = 0
        restored = self.engine.refit_regions(refitted, dict(regionIds=[region['id']], regionOutline=0))
        self.assertFalse(any(r.get('isRejected') for r in restored['sourceRegions']))

    def test_new_projects_default_to_artifact_filtering(self):
        fresh = self.engine.import_psd(self.source)
        self.assertEqual(fresh['artifactThreshold'], 100)
        self.assertEqual(fresh['minIslandAlpha'], 4)
        self.assertFalse(fresh['capHoles'])

    def test_legacy_default_and_invalid_values(self):
        self.prepare({'remains': (self.fragments(), .9)})
        # Projects saved before artifact filtering lack both keys.
        del self.doc['artifactThreshold'], self.doc['minIslandAlpha']
        doc = self.engine.process(self.doc)
        self.assertTrue(any(not r.get('isUnlabeled') for r in doc['outputs']))
        for value in (-1, 1.5, True, '20', None, 1000001, float('nan')):
            invalid = copy.deepcopy(doc)
            invalid['artifactThreshold'] = value
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, 'Artifact threshold'):
                self.engine.validate(invalid)
        for value in (-1, True, '4', None, 101, float('nan')):
            invalid = copy.deepcopy(doc)
            invalid['minIslandAlpha'] = value
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, 'Minimum island alpha'):
                self.engine.validate(invalid)
        for value in (0, 1, 'true', None):
            invalid = copy.deepcopy(doc)
            invalid['capHoles'] = value
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, 'cap holes'):
                self.engine.validate(invalid)


if __name__ == '__main__':
    unittest.main()
