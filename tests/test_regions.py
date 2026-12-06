"""Cubic topology, clipping provenance, edits, and portable region evidence."""
import copy
import json
import unittest
import zipfile
from unittest.mock import patch

import numpy as np
from PIL import Image
from PIL import ImageDraw

import test_separation
from worker import Engine
from regions import trace_region, rasterize, transfer_spans, antialias_owned, validate_regions


class Regions(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def test_smooth_cut_edges_use_editable_cubics_instead_of_pixel_stair_steps(self):
        mask = Image.new('L', (240, 260)); ImageDraw.Draw(mask).ellipse((25, 5, 215, 195), fill=255)
        region = trace_region(np.asarray(mask) > 0, np.full((260, 240), 255), 'source')
        self.assertLess(sum(len(c['vertices']) for c in region['contours']), 32)
        self.assertTrue(any(abs(v['outX']-v['x']) > 1 and abs(v['outY']-v['y']) > 1 for c in region['contours'] for v in c['vertices']))

    def test_alpha_reference_is_a_fitted_bezier_instead_of_a_pixel_staircase(self):
        alpha = Image.new('L', (240, 260)); ImageDraw.Draw(alpha).ellipse((25, 5, 215, 195), fill=255)
        pixels = np.asarray(alpha)
        region = trace_region(pixels > 0, pixels, 'source', is_alpha=True)
        vertices = [v for contour in region['contours'] for v in contour['vertices']]
        self.assertLess(len(vertices), 32)
        self.assertTrue(any(abs(v['outX']-v['x']) > 1 and abs(v['outY']-v['y']) > 1 for v in vertices))

    def test_holes_islands_diagonal_contacts_and_single_pixels(self):
        alpha = np.full((24, 24), 255, dtype=np.uint8)
        mask = np.zeros((24, 24), dtype=bool)
        mask[2:13, 2:13] = True; mask[5:10, 5:10] = False
        mask[18, 18] = True; mask[19, 19] = True
        region = trace_region(mask, alpha, 'source')
        self.assertEqual(len(region['contours']), 4)
        validate_regions([region], {'source'})
        np.testing.assert_array_equal(np.asarray(rasterize(region, (24, 24))) >= 128, mask)

    def test_alpha_boundary_has_priority_including_holes_and_faint_alpha(self):
        alpha = np.zeros((20, 20), dtype=np.uint8); alpha[2:18, 2:18] = 1
        alpha[7:10, 7:10] = 0
        mask = alpha > 0; mask[:, 12:] = False
        region = trace_region(mask, alpha, 'source')
        vertices = [v for c in region['contours'] for v in c['vertices']]
        self.assertTrue(any(v['edgeKind'] == 'cut' for v in vertices))
        self.assertTrue(any(v['edgeKind'] == 'alpha' for v in vertices))
        for c in region['contours']:
            for i, v in enumerate(c['vertices']):
                end = c['vertices'][(i+1) % len(c['vertices'])]
                if v['edgeKind'] == 'cut': self.assertEqual((v['x'], end['x']), (12, 12))
        coverage = np.asarray(antialias_owned(Image.fromarray(mask.astype('uint8')*255), Image.fromarray(alpha), region))
        self.assertTrue(np.all(coverage[mask] == 255))
        self.assertTrue(np.all(coverage[alpha == 0] == 0))

    def test_all_regions_are_generated_transactionally_and_survive_reload_without_sam(self):
        self.prepare({'arm': (self.mask(2, 12, 2, 12), .9), 'hand': (self.mask(10, 18, 5, 14), .8)})
        before = copy.deepcopy(self.doc)
        regions = self.engine.process(self.doc, regions_only=True)
        self.assertEqual(self.doc, before)
        self.assertEqual({r['prompt'] for r in regions if not r['isAlpha']}, {'arm', 'hand'})
        self.assertEqual(sum(r['isAlpha'] for r in regions), 1)
        self.doc['sourceRegions'] = regions
        target = self.root / 'regions.cuttr'; self.engine.save(self.doc, target)
        other = Engine(self.root / 'other'); loaded = other.load(target)
        with patch.object(other, 'load_model', side_effect=AssertionError('Unnecessary SAM inference')):
            result = other.process(loaded)
        self.assertTrue(result['outputs'])
        self.assertTrue(all(c.get('region') for c in result['outputs']))
        self.assertEqual(result['metrics']['generated'], 0)

    def test_creating_regions_does_not_rasterize_unedited_masks(self):
        self.prepare({'detail': (self.mask(3, 15, 3, 12), .9)})
        with patch('worker.rasterize', side_effect=AssertionError('Region-only creation does not need raster masks')):
            regions = self.engine.process(self.doc, regions_only=True)
        self.assertEqual(len(regions), 2)
        self.assertTrue(next(r for r in regions if not r['isAlpha'])['rawMask'])

    def test_edits_change_ownership_without_changing_sam_evidence(self):
        self.prepare({'detail': (self.mask(3, 15, 3, 12), .9)})
        self.doc['sourceRegions'] = self.engine.process(self.doc, regions_only=True)
        region = next(r for r in self.doc['sourceRegions'] if not r['isAlpha'])
        raw = self.engine.path(region['rawMask']).read_bytes()
        first = self.engine.process(self.doc)
        for contour in region['contours']:
            for v in contour['vertices']:
                for key in ('x', 'inX', 'outX'): v[key] += 2
        region['edited'] = True
        second = self.engine.process(self.doc)
        a = next(c for c in first['outputs'] if not c.get('isUnlabeled'))
        b = next(c for c in second['outputs'] if not c.get('isUnlabeled'))
        self.assertEqual(b['left'], a['left']+2)
        self.assertEqual(raw, self.engine.path(region['rawMask']).read_bytes())
        self.assertEqual(b['region']['sourceRegionId'], region['id'])
        self.assertTrue(b['region']['transferredSpans'])

    def test_output_masks_are_rasterized_from_final_bezier_regions(self):
        self.prepare({'detail': (self.mask(3, 15, 3, 12), .9)})
        doc = self.engine.process(self.doc)
        with Image.open(self.engine.path(doc['layers'][0]['image'])) as source:
            alpha = source.getchannel('A').copy()
        saw_subpixel_edge = False
        for output in doc['outputs']:
            with Image.open(self.engine.path(output['ownershipMask'])) as owned, \
                 Image.open(self.engine.path(output['mask'])) as actual:
                expected = antialias_owned(owned, alpha, output['region'])
                if output.get('isUnlabeled'):
                    named = np.zeros(np.asarray(expected).shape, dtype=bool)
                    for region in doc['sourceRegions']:
                        if not region.get('isAlpha') and not region.get('deleted'):
                            named |= np.asarray(rasterize(region, expected.size)) >= 128
                    expected_pixels = np.asarray(expected).copy()
                    expected_pixels[named] = 0
                    expected = Image.fromarray(expected_pixels, mode='L')
                np.testing.assert_array_equal(np.asarray(actual), np.asarray(expected))
                values = np.asarray(actual)
                saw_subpixel_edge |= bool(np.any((values > 0) & (values < 255)))
        self.assertTrue(saw_subpixel_edge)

    def test_manual_regions_need_no_sam_and_clip_to_alpha(self):
        self.prepare({'manual': (self.mask(3, 15, 2, 12), .9)})
        layer = self.doc['layers'][0]
        with Image.open(self.engine.path(layer['image'])) as image: alpha = np.asarray(image.getchannel('A'))
        region = trace_region(self.mask(1, 15, 0, 12), alpha, layer['id'], 'manual', 'manual:'+layer['fingerprint'])
        for v in region['contours'][0]['vertices']:
            for key in ('x', 'inX', 'outX'): v[key] -= 3
        region['edited'] = True; self.doc['sourceRegions'] = [region]; self.engine.cache.clear()
        processed = self.engine.process(self.doc)
        cut = next(c for c in processed['outputs'] if not c.get('isUnlabeled'))
        self.assertEqual(cut['left'], layer['left'])
        self.assertTrue(any(v['edgeKind'] == 'alpha' for c in cut['region']['contours'] for v in c['vertices']))
        for span in cut['region']['transferredSpans']:
            self.assertGreaterEqual(min(span['startX'], span['endX']), 0)

    def test_curve_transfer_splits_at_competitor_and_keeps_source_vertex_identity(self):
        alpha = np.full((24, 24), 255, dtype=np.uint8)
        selected = np.zeros((24, 24), dtype=bool); selected[3:20, 3:20] = True
        region = trace_region(selected, alpha, 's')
        part = selected.copy(); part[:, 12:] = False
        spans = transfer_spans(region, Image.fromarray(part.astype('uint8')*255), alpha)
        ids = {v['id'] for c in region['contours'] for v in c['vertices']}
        self.assertTrue(spans)
        self.assertTrue(any(s['startT'] > 0 or s['endT'] < 1 for s in spans))
        self.assertTrue(all(s['sourceVertexId'] in ids for s in spans))
        self.assertTrue(all(max(s['startX'], s['endX']) <= 12.8 for s in spans))

    def test_shared_cut_boundary_is_transferred_to_both_adjacent_parts(self):
        self.prepare({'face': (self.mask(2, 19, 1, 15), .9), 'eye': (self.mask(6, 11, 5, 10), .8)})
        processed = self.engine.process(self.doc)
        eye = next(r for r in processed['sourceRegions'] if r['prompt'] == 'eye')
        for name in ('face', 'eye'):
            part = next(c for c in processed['outputs'] if c['prompt'] == name)
            self.assertTrue(any(s['sourceRegionId'] == eye['id'] for s in part['region']['transferredSpans']))

    def test_rejects_bad_geometry_and_multiple_prompt_nodes(self):
        region = trace_region(self.mask(), np.ones((20, 16)), 'layer-0')
        region['contours'][0]['vertices'][0]['outX'] = float('nan')
        with self.assertRaises(ValueError): validate_regions([region], {'layer-0'})
        self.doc['promptLists'].append(dict(id='second', name='Second', text='leg', x=0, y=0))
        self.doc['connections'].append(dict(id='second-link', promptListId='second', layerId='layer-0'))
        with self.assertRaisesRegex(ValueError, 'only one'): self.engine.validate(self.doc)
        target = self.root / 'old.cuttr'
        # Legacy migration is intentionally restricted to archive loading.
        legacy = copy.deepcopy(self.doc); self.doc['connections'].pop(); self.doc['promptLists'].pop()
        self.engine.save(self.doc, target)
        with zipfile.ZipFile(target) as z: entries = {n: z.read(n) for n in z.namelist()}
        entries['project.json'] = json.dumps(legacy).encode()
        with zipfile.ZipFile(target, 'w') as z:
            for name, value in entries.items(): z.writestr(name, value)
        loaded = Engine(self.root / 'migrate').load(target)
        links = [c for c in loaded['connections'] if c['layerId'] == 'layer-0']
        self.assertEqual(len(links), 1)
        node = next(n for n in loaded['promptLists'] if n['id'] == links[0]['promptListId'])
        self.assertEqual(set(node['text'].splitlines()), {'hand', 'hair', 'leg'})


if __name__ == '__main__': unittest.main()
