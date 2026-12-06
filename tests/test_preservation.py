"""Reconstruct original source pixels from outputs; guard eager outline caches."""
import copy
import hashlib
import unittest
import zipfile
from unittest.mock import patch

import numpy as np
from PIL import Image
from psd_tools import PSDImage

import test_separation
from worker import Engine


class Preservation(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def assert_reconstructs(self, doc, engine=None):
        """Ownership is exact; visible output follows antialiased Bezier coverage."""
        engine = engine or self.engine
        for source in doc['layers']:
            if not source['cut'] or not source['hasPixels']:
                continue
            with Image.open(engine.path(source['image'])) as image:
                original = np.array(image)
            owners = np.zeros(original.shape[:2], dtype=np.uint16)
            for cut in doc['outputs']:
                if cut['layerId'] != source['id']:
                    continue
                with Image.open(engine.path(cut['ownershipMask'])) as mask:
                    owned = np.asarray(mask) > 0
                owners += owned
                x, y = cut['left']-source['left'], cut['top']-source['top']
                with Image.open(engine.path(cut['image'])) as image:
                    pixels = np.array(image)
                h, w = pixels.shape[:2]
                expected = original[y:y+h, x:x+w]
                np.testing.assert_array_equal(pixels[:, :, :3], expected[:, :, :3])
                self.assertTrue(np.all(pixels[:, :, 3] <= expected[:, :, 3]))
                visible = np.zeros(original.shape[:2], dtype=np.uint8)
                visible[y:y+h, x:x+w] = pixels[:, :, 3]
                self.assertTrue(np.all(visible[owned] > 0))
            np.testing.assert_array_equal(owners, (original[:, :, 3] > 0).astype(np.uint16))
        self.assertTrue(doc['metrics']['coverageVerified'])
        self.assertEqual(doc['metrics']['sourcePixels'], doc['metrics']['assignedPixels']+doc['metrics']['unlabeledPixels'])

    def test_overlap_only_removes_duplicates_and_all_remainder_is_retained(self):
        self.prepare({'arm': (self.mask(3, 16, 2, 13), .9), 'hand': (self.mask(11, 18, 5, 15), .8)}, both=True)
        doc = self.engine.process(self.doc)
        self.assert_reconstructs(doc)
        remainder = [r for r in doc['outputs'] if r.get('isUnlabeled')]
        self.assertEqual(len(remainder), 2)
        self.assertTrue(all(r['prompt'] == r['displayName'] == 'unlabeled' for r in remainder))
        self.assertEqual(len(self.engine.cache), 4, 'Remainders must not become SAM cache entries')

    def test_no_masks_and_no_prompts_preserve_whole_marked_sources(self):
        self.prepare({'missing part': (np.zeros((20, 16), dtype=bool), .1)})
        doc = self.engine.process(self.doc)
        self.assertEqual(doc['results'][0]['status'], 'No mask')
        self.assertEqual(len(doc['outputs']), 1)
        self.assertTrue(doc['outputs'][0]['isUnlabeled'])
        self.assert_reconstructs(doc)
        doc['connections'] = []
        empty = self.engine.process(doc)
        self.assertTrue(all(r.get('isUnlabeled') for r in empty['results']))
        self.assertEqual(empty['metrics']['requested'], 0)
        self.assert_reconstructs(empty)
        empty['layers'][0]['cut'] = False
        self.assertEqual(self.engine.process(empty)['outputs'], [])

    def test_faint_single_pixels_survive_segmentation_and_large_feather(self):
        rgba = np.array(self.pixels)
        rgba[:, :, 3] = 0
        rgba[4, 3, 3] = 1
        rgba[12, 11, 3] = 7
        source = self.doc['layers'][0]
        source['image'] = self.engine.png(Image.fromarray(rgba), 'source')
        source['fingerprint'] = hashlib.sha256(self.engine.path(source['image']).read_bytes()).hexdigest()
        selected = np.zeros((20, 16), dtype=bool);selected[4, 3] = True
        self.prepare({'tiny detail': (selected, .9)})
        self.doc.update(maskOutline=0, maskFeather=100)
        doc = self.engine.process(self.doc)
        self.assert_reconstructs(doc)
        outlined = self.engine.outlined_document(doc)
        detail = next(r for r in outlined['outputs'] if not r.get('isUnlabeled'))
        with Image.open(self.engine.path(detail['image'])) as image:
            self.assertEqual(image.getpixel((3+source['left']-detail['left'], 4+source['top']-detail['top'])), tuple(rgba[4, 3]))
        a = next(r for r in doc['outputs'] if r.get('isUnlabeled'))
        b = next(r for r in outlined['outputs'] if r.get('isUnlabeled'))
        self.assertEqual(a['image'], b['image'])

    def test_process_prepares_outlines_and_exports_reuse_them_after_reload(self):
        self.prepare({'arm': (self.mask(3, 17, 2, 14), .9)})
        self.doc.update(maskOutline=2.5, maskFeather=1.5)
        doc = self.engine.process(self.doc)
        self.assertTrue(all(r.get('outlineData') for r in doc['outputs']))
        self.assert_reconstructs(doc)
        target = self.root / 'preserved.cuttr'
        self.engine.save(doc, target)
        engine = Engine(self.root / 'reopened')
        loaded = engine.load(target)
        self.assertEqual(loaded, doc)
        self.assert_reconstructs(loaded, engine)
        with patch('worker.adjusted_mask', side_effect=AssertionError('Outline was recalculated')):
            engine.export_outlined(loaded, self.root / 'preserved.psd')
            engine.outlined_document(loaded)
        psd = PSDImage.open(self.root / 'preserved.psd')
        self.assertIn('unlabeled', [l.name for l in psd[0]])
        # Changing settings invalidates the prepared cache without changing SAM evidence.
        loaded['maskOutline'] = 4
        with patch('worker.adjusted_mask', wraps=__import__('outline').adjusted_mask) as adjusted:
            engine.outlined_document(loaded)
            self.assertEqual(adjusted.call_count, 1)

    def test_unlabeled_identity_visibility_and_folder_survive_reprocessing(self):
        self.prepare({'unlabeled': (self.mask(3, 17, 2, 14), .9)})
        doc = self.engine.process(self.doc)
        self.assertEqual(len({r['id'] for r in doc['outputs']}), 2)
        remainder = next(r for r in doc['outputs'] if r.get('isUnlabeled'))
        doc['layerFolders'] = [dict(id='rest', name='Rest', scope='Output', sourceLayerId='layer-0', visible=True)]
        for result in doc['results']+doc['outputs']:
            if result['id'] == remainder['id']:
                result.update(visible=False, folderId='rest')
        target = self.root / 'rest.cuttr';self.engine.save(doc, target)
        engine = Engine(self.root / 'reload');loaded = engine.load(target)
        engine.load_model = lambda: self.fail('Unexpected SAM inference')
        again = engine.process(loaded)
        restored = next(r for r in again['outputs'] if r.get('isUnlabeled'))
        self.assertEqual(restored['id'], remainder['id'])
        self.assertFalse(restored['visible'])
        self.assertEqual(restored['folderId'], 'rest')
        self.assert_reconstructs(again, engine)

    def test_loss_in_ownership_aborts_without_replacing_previous_document(self):
        self.prepare({'arm': (self.mask(3, 17, 2, 14), .9)})
        doc = self.engine.process(self.doc)
        # Force the ownership path; an unchanged cached build correctly skips it.
        doc['outputBuilds'].clear()
        previous = copy.deepcopy(doc)
        def damage(candidates):
            candidates[0]['pixels'][:] = False
        with patch('worker.merge_duplicate_islands', side_effect=damage):
            with self.assertRaisesRegex(RuntimeError, 'Pixel preservation failed'):
                self.engine.process(doc)
        self.assertEqual(doc, previous)
        self.assert_reconstructs(doc)

    def test_outline_assets_are_required_and_paths_validated(self):
        self.prepare({'arm': (self.mask(3, 17, 2, 14), .9)})
        self.doc.update(maskOutline=2, maskFeather=1)
        doc = self.engine.process(self.doc)
        bad = copy.deepcopy(doc);bad['results'][0]['outlineData']['image'] = '../outside.png'
        with self.assertRaises(ValueError):self.engine.validate(bad)
        path = self.root / 'missing.cuttr';self.engine.save(doc, path)
        with zipfile.ZipFile(path) as archive:
            content = {n: archive.read(n) for n in archive.namelist() if n != doc['outputs'][0]['outlineData']['image']}
        with zipfile.ZipFile(path, 'w') as archive:
            for name, data in content.items():archive.writestr(name, data)
        with self.assertRaisesRegex(ValueError, 'missing'):self.engine.load(path)


if __name__ == '__main__':unittest.main(verbosity=2)
