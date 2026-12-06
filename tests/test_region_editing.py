"""Editor transactions must work offline and preserve exclusive pixel coverage."""
import copy
import unittest
from unittest.mock import patch

import numpy as np
from PIL import Image

import test_separation
from worker import Engine
from regions import trace_region
from PIL import ImageDraw


class RegionEditing(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def created(self):
        self.prepare({'detail': (self.mask(3, 15, 3, 12), .9)})
        return self.engine.process(self.doc, regions_only='editable')

    def assert_coverage(self, doc):
        for layer in doc['layers']:
            if not layer['cut']: continue
            with Image.open(self.engine.path(layer['image'])) as source:
                alpha = np.asarray(source.getchannel('A')) > 0
            owned = np.zeros(alpha.shape, dtype=int)
            for entry in doc['outputs']:
                if entry['layerId'] != layer['id']: continue
                with Image.open(self.engine.path(entry['ownershipMask'])) as mask: owned += np.asarray(mask) > 0
            np.testing.assert_array_equal(owned, alpha.astype(int))

    def test_create_exposes_unlabeled_and_islands_without_replacing_outputs(self):
        before = copy.deepcopy(self.doc)
        doc = self.created()
        self.assertTrue(any(r.get('isUnlabeled') for r in doc['partRegions']))
        self.assertTrue(any(not r.get('isUnlabeled') for r in doc['partRegions']))
        self.assertEqual(doc['outputs'], self.doc['outputs'])
        self.assertNotIn('partRegions', before)

    def test_refit_saved_masks_is_transactional_and_never_calls_sam(self):
        doc = self.created()
        target = self.root/'editable.cuttr'
        self.engine.save(doc, target)
        self.engine = Engine(self.root/'offline')
        doc = self.engine.load(target)
        before = copy.deepcopy(doc)
        evidence = {r['rawMask']: self.engine.path(r['rawMask']).read_bytes()
                    for r in doc['sourceRegions']+doc['partRegions'] if r.get('rawMask')}
        ids = [r['id'] for r in doc['sourceRegions']+doc['partRegions'] if r.get('rawMask')]
        doc.update(curveTolerance=.25, curveMaxSpan=16)
        with patch.object(self.engine, 'load_model', side_effect=AssertionError('SAM was called')):
            result = self.engine.refit_regions(doc, {'regionIds': ids})
        self.assertEqual([r['id'] for r in result['partRegions']], [r['id'] for r in before['partRegions']])
        self.assertTrue(result['outputStale'])
        self.assertFalse(any(r.get('edited') for r in doc['partRegions']))
        for path, data in evidence.items(): self.assertEqual(self.engine.path(path).read_bytes(), data)

    def test_deleted_prompt_stays_deleted_after_reload_and_threshold_change(self):
        doc = self.created()
        next(r for r in doc['sourceRegions'] if not r['isAlpha'])['deleted'] = True
        target = self.root/'deleted.cuttr'; self.engine.save(doc, target)
        self.engine = Engine(self.root/'restart'); doc = self.engine.load(target)
        doc['threshold'] = .5
        with patch.object(self.engine, 'load_model', side_effect=AssertionError('Deleted prompt queried SAM')):
            result = self.engine.process(doc)
        self.assertTrue(all(r.get('isUnlabeled') for r in result['outputs']))
        self.assertTrue(any(r.get('deleted') for r in result['sourceRegions']))
        self.assert_coverage(result)

    def test_explicit_calculation_replaces_all_deleted_regions(self):
        doc = self.created()
        old_source_ids = {r['id'] for r in doc['sourceRegions']}
        for region in doc['sourceRegions'] + doc['partRegions']:
            if not region.get('isAlpha'):
                region['deleted'] = True
                region['edited'] = True
        with patch.object(self.engine, 'load_model', side_effect=AssertionError('Saved evidence should be reused')):
            result = self.engine.process(doc, regions_only='editable')
        self.assertTrue(result['sourceRegions'])
        self.assertTrue(result['partRegions'])
        self.assertFalse(any(r.get('deleted') or r.get('edited') for r in result['sourceRegions'] + result['partRegions']))
        self.assertFalse(old_source_ids.intersection(r['id'] for r in result['sourceRegions']))

    def test_delete_part_and_delete_unlabeled_merge_without_cracks(self):
        original = self.created()
        for unlabeled in (False, True):
            doc = copy.deepcopy(original)
            region = next(r for r in doc['partRegions'] if r.get('isUnlabeled', False) == unlabeled)
            region['deleted'] = True
            result = self.engine.process(doc)
            self.assertFalse(any(r['id'] == region['partId'] for r in result['outputs']))
            self.assert_coverage(result)
            target = self.root/f'deleted-{unlabeled}.cuttr'; self.engine.save(result, target)
            result = self.engine.process(self.engine.load(target))
            self.assertFalse(any(r['id'] == region['partId'] for r in result['outputs']))
            self.assert_coverage(result)

    def test_part_edits_change_output_and_keep_original_mask(self):
        doc = self.created()
        region = next(r for r in doc['partRegions'] if not r.get('isUnlabeled'))
        raw = self.engine.path(region['rawMask']).read_bytes()
        for c in region['contours']:
            for v in c['vertices']:
                for key in ('x', 'inX', 'outX'): v[key] += 2
        region['edited'] = True
        result = self.engine.process(doc)
        part = next(r for r in result['outputs'] if r['id'] == region['partId'])
        layer = next(l for l in doc['layers'] if l['id'] == region['layerId'])
        with Image.open(self.engine.path(part['ownershipMask'])) as mask:
            self.assertEqual(mask.getbbox()[0] + layer['left'], layer['left']+5)
        self.assertLessEqual(part['left'], layer['left']+5,
                             'Bezier antialiasing may extend beyond binary ownership')
        self.assertEqual(raw, self.engine.path(region['rawMask']).read_bytes())
        self.assert_coverage(result)

    def test_invalid_refit_does_not_modify_document(self):
        doc = self.created(); before = copy.deepcopy(doc)
        with self.assertRaises(ValueError): self.engine.refit_regions(doc, {'regionIds': ['missing']})
        self.assertEqual(doc, before)
        doc['curveTolerance'] = float('nan')
        with self.assertRaises(ValueError): self.engine.refit_regions(doc, {'regionIds': ['missing']})

    def test_fitting_parameters_control_curve_detail(self):
        mask = Image.new('L', (240, 260)); ImageDraw.Draw(mask).ellipse((25, 5, 215, 195), fill=255)
        alpha = np.full((260, 240), 255)
        coarse = trace_region(np.asarray(mask)>0, alpha, 's', tolerance=2, max_span=128)
        fine = trace_region(np.asarray(mask)>0, alpha, 's', tolerance=.25, max_span=16)
        self.assertGreater(sum(len(c['vertices']) for c in fine['contours']), sum(len(c['vertices']) for c in coarse['contours']))


if __name__ == '__main__': unittest.main()
