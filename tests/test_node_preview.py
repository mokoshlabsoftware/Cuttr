"""Cheap raw-mask previews stay separate from final segmentation and RGB cuts."""
import copy
import unittest
from unittest.mock import patch

from PIL import Image
import numpy as np

import test_separation
from worker import Engine


class NodePreview(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def test_cached_raw_preview_does_not_modify_document_or_make_final_assets(self):
        self.prepare({'left arm': (self.mask(), .9), 'hand': (self.mask(9), .8)})
        doc = self.engine.process(self.doc)
        previous = copy.deepcopy(doc); cache = copy.deepcopy(self.engine.cache)
        with patch.object(self.engine, 'png', wraps=self.engine.png) as png:
            result = self.engine.preview_prompt(doc, dict(layerId='layer-0', prompt='left arm'))
        self.assertTrue(result['found'] and result['reused'])
        self.assertLessEqual(max(result['width'], result['height']), 256)
        self.assertTrue(all(call.args[1] == 'node-previews' for call in png.call_args_list))
        # Inspect the raw arm, including pixels subsequently assigned to hand.
        with Image.open(self.engine.path(result['mask'])) as image:
            np.testing.assert_array_equal(np.asarray(image)>0, self.mask())
        self.assertEqual(doc, previous)
        self.assertEqual(self.engine.cache, cache)
        with patch.object(self.engine, 'png', side_effect=AssertionError('Repeated preview was rendered')):
            self.assertEqual(result, self.engine.preview_prompt(doc, dict(layerId='layer-0', prompt='left arm')))

    def test_shared_masks_are_previewable_and_missing_candidate_is_not_an_error(self):
        self.prepare({'left eye': (self.mask(), .7), 'right eye': (self.mask(), .9),
                      'missing': (self.mask(0, 0), .01)})
        doc = self.engine.process(self.doc)
        self.assertEqual(doc['results'][0]['status'], 'Shared')
        self.assertTrue(self.engine.preview_prompt(doc, dict(layerId='layer-0', prompt='left eye'))['found'])
        self.assertFalse(self.engine.preview_prompt(doc, dict(layerId='layer-0', prompt='missing'))['found'])

    def test_selection_outline_excludes_transparent_source_pixels(self):
        self.prepare({'arm': (self.mask(), .9)})
        layer = self.doc['layers'][0]
        with Image.open(self.engine.path(layer['image'])) as source:
            source = source.convert('RGBA')
        source.putpixel((5, 5), (0, 0, 0, 0))
        source.save(self.engine.path(layer['image']))
        result = self.engine.preview_prompt(self.doc, dict(layerId=layer['id'], prompt='arm'))
        with Image.open(self.engine.path(result['selectionMask'])) as outline:
            self.assertEqual(outline.getpixel((5, 5)), 0)
            self.assertEqual(outline.getpixel((6, 5)), 255)
        with Image.open(self.engine.path(result['mask'])) as raw:
            self.assertEqual(raw.getpixel((5, 5)), 255)

    def test_disconnected_unmarked_and_removed_prompts_cannot_be_previewed(self):
        self.prepare({'eye': (self.mask(), .9)})
        for options in (None, {}, dict(layerId='missing',prompt='eye'), dict(layerId='layer-0',prompt='absent')):
            with self.assertRaises(ValueError):self.engine.preview_prompt(self.doc, options)
        self.doc['layers'][0]['cut'] = False
        with self.assertRaises(ValueError):self.engine.preview_prompt(self.doc, dict(layerId='layer-0',prompt='eye'))

    def test_mask_separation_writes_no_rgb_before_final_render(self):
        self.prepare({'arm': (self.mask(3, 17, 2, 14), .9)})
        entries=[]
        for layer, prompt, key in self.engine.desired(self.doc):
            entry=copy.deepcopy(self.engine.cache[key])
            entry.update(id=key,layerId=layer['id'],layerName=layer['name'],prompt=prompt)
            entries.append(entry)
        with patch.object(self.engine, 'png', wraps=self.engine.png) as png:
            coverage=self.engine.separate(self.doc['layers'], entries)
            self.assertTrue(all(call.args[0].mode=='L' and call.args[1]=='masks' for call in png.call_args_list))
        self.assertTrue(all(e['image'] is None for e in entries))
        self.assertEqual(coverage['sourcePixels'], coverage['assignedPixels']+coverage['unlabeledPixels'])
        self.engine.render_cuts(self.doc['layers'], entries)
        self.assertTrue(all(e['image'] for e in entries))

    def test_internal_mask_only_evidence_is_reusable_but_not_a_project_result(self):
        self.prepare({'arm': (self.mask(), .9)})
        key=next(iter(self.engine.cache))
        entry=self.engine.cache[key]
        entry.update(status='Mask ready',rawMask=entry['mask'],mask=None,image=None)
        self.assertTrue(self.engine.cache_valid(entry))
        doc=self.engine.process(self.doc)
        self.assertEqual(doc['metrics']['generated'],0)
        self.assertTrue(all(e['status'] in ('Ready','Shared','No mask') for e in doc['results']))
        self.engine.validate(doc)

    def test_preview_files_are_not_saved_in_portable_projects(self):
        import zipfile
        self.prepare({'arm': (self.mask(), .9)})
        doc=self.engine.process(self.doc)
        self.engine.preview_prompt(doc,dict(layerId='layer-0',prompt='arm'))
        target=self.root/'preview-free.cuttr';self.engine.save(doc,target)
        with zipfile.ZipFile(target) as archive:
            self.assertFalse(any(name.startswith('node-previews/') for name in archive.namelist()))

    def test_preview_cache_and_ephemeral_files_are_bounded(self):
        self.prepare({f'part {i}': (self.mask(), .9) for i in range(65)})
        first=None
        for i in range(65):
            result=self.engine.preview_prompt(self.doc,dict(layerId='layer-0',prompt=f'part {i}'))
            if first is None:first=result
        self.assertEqual(len(self.engine.preview_cache),64)
        self.assertFalse(self.engine.path(first['image']).exists())
        self.assertFalse(self.engine.path(first['mask']).exists())
        self.assertFalse(self.engine.path(first['selectionMask']).exists())
        self.assertTrue(self.engine.path(result['image']).exists())


if __name__=='__main__':unittest.main(verbosity=2)
