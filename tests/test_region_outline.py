"""SAM selection outlines grow by the full radius independently of siblings."""
import contextlib
import copy
import hashlib
import io
import re
import unittest

import numpy as np
from PIL import Image, ImageChops

import test_separation
from regions import rasterize, antialias_owned


class RegionOutline(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def test_unmatched_island_outline_assigns_remaining_pixels_without_tuple_assignment(self):
        raw = self.mask(3,7,2,5) | self.mask(12,16,10,14)
        outlined = self.mask(2,8,1,6) | self.mask(11,17,9,15)
        self.prepare({'arms':(raw,.9)})
        layer,prompt,key = self.engine.desired(self.doc)[0]
        entry = copy.deepcopy(self.engine.cache[key])
        raw_path = entry['mask']; original = self.engine.path(raw_path).read_bytes()
        entry.update(id=key,layerId=layer['id'],layerName=layer['name'],prompt=prompt,rawMask=raw_path,
            _outlinedRegionMasks=[dict(islandKey='f'*64,mask=self.engine.png(Image.fromarray(outlined.astype(np.uint8)*255),'masks'))])
        results=[entry]
        counts=self.engine.separate([layer],results,split_islands=True)
        named=[r for r in results if not r.get('isUnlabeled') and r['status']=='Ready']
        self.assertEqual(len(named),2)
        assigned=np.zeros(raw.shape,np.uint16)
        for result in named:
            with Image.open(self.engine.path(result['mask'])) as mask:assigned += np.asarray(mask)>0
        self.assertTrue(np.all(assigned<=1))
        np.testing.assert_array_equal(assigned>0,outlined)
        self.assertEqual(counts['assignedPixels'],int(outlined.sum()))
        self.assertEqual(self.engine.path(raw_path).read_bytes(),original)

    def region_pixels(self, doc, prompt):
        region = next(r for r in doc['sourceRegions'] if r['prompt'] == prompt and not r.get('isAlpha'))
        return region, np.asarray(rasterize(region, (16, 20))) >= 128

    def pair(self):
        a = np.zeros((20, 16), dtype=bool)
        a[2:8, 2:14] = True
        b = np.zeros((20, 16), dtype=bool)
        b[10:16, 2:14] = True
        return a, b

    def test_outline_grows_full_radius_across_other_regions(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        (region_a, pixels_a), (region_b, pixels_b) = self.region_pixels(doc, 'arms'), self.region_pixels(doc, 'legs')
        self.assertEqual((region_a.get('outlineRadius'), region_b.get('outlineRadius')), (3, 3))
        self.assertTrue(np.any(pixels_a & pixels_b), 'Nearby outlines should overlap')
        self.assertTrue(np.any(pixels_a & b) and np.any(pixels_b & a), 'Sibling evidence blocked the full radius')
        self.assertTrue(np.all(pixels_a >= a) and np.all(pixels_b >= b), 'Expansion erased original pixels')
        # Both masks grow 3 px through the gap and into the neighboring evidence.
        self.assertTrue(pixels_a[10, 7] and not pixels_a[11, 7])
        self.assertTrue(pixels_b[7, 7] and not pixels_b[6, 7])
        # Unlabeled territory is never an obstacle: named outlines grow into it.
        self.assertTrue(pixels_a[1, 7])
        self.engine.validate(doc)

    def test_outline_extends_into_transparent_space(self):
        a, _ = self.pair()  # Rows 2-7; fixture row 0 is fully transparent.
        self.prepare({'arms': (a, .9)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        _, pixels = self.region_pixels(doc, 'arms')
        self.assertTrue(pixels[0, 7], 'Outline must cross the transparent source boundary')
        self.assertTrue(pixels[0].all(), 'Every transparent pixel here sits within the radius')
        exact = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        _, exact_pixels = self.region_pixels(exact, 'arms')
        self.assertFalse(exact_pixels[0].any(), 'Without an outline the silhouette stays exact')

    def test_zero_outline_keeps_exact_evidence(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        _, pixels_a = self.region_pixels(doc, 'arms')
        _, pixels_b = self.region_pixels(doc, 'legs')
        np.testing.assert_array_equal(pixels_a, a)
        np.testing.assert_array_equal(pixels_b, b)

    def test_radius_change_retraces_from_cached_evidence_without_sam(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        doc = self.engine.process(doc, regions_only='editable', region_outline=0)
        region, pixels = self.region_pixels(doc, 'arms')
        self.assertEqual(region.get('outlineRadius', 0), 0)
        np.testing.assert_array_equal(pixels, a)

    def test_radius_change_replaces_edited_island_and_retraces_every_region(self):
        a, b = self.pair()
        self.prepare({'eyes': (a | b, .9)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        regions = sorted((r for r in doc['sourceRegions'] if r['prompt'] == 'eyes'), key=lambda r: r['islandIndex'])
        edited_id = regions[0]['id']
        regions[0]['edited'] = True
        changed = self.engine.process(doc, regions_only='editable', region_outline=3)
        regions = sorted((r for r in changed['sourceRegions'] if r['prompt'] == 'eyes'), key=lambda r: r['islandIndex'])
        self.assertNotEqual(regions[0]['id'], edited_id)
        self.assertFalse(regions[0].get('edited', False))
        self.assertEqual(regions[0].get('outlineRadius'), 3)
        self.assertEqual(regions[1].get('outlineRadius'), 3)

    def test_refit_reapplies_the_current_outline(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        region, grown = self.region_pixels(doc, 'arms')
        refitted = self.engine.refit_regions(doc, {'regionIds': [region['id']], 'regionOutline': 3})
        region, pixels = self.region_pixels(refitted, 'arms')
        self.assertEqual(region.get('outlineRadius'), 3)
        self.assertTrue(np.any(pixels & b))
        np.testing.assert_array_equal(pixels, grown)
        shrunk = self.engine.refit_regions(doc, {'regionIds': [region['id']], 'regionOutline': 0})
        _, pixels = self.region_pixels(shrunk, 'arms')
        np.testing.assert_array_equal(pixels, a)

    def test_region_log_proves_expansion_with_bounding_boxes(self):
        a, b = self.pair()  # arms rows 2-7, legs rows 10-15; both cols 2-13.
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})

        def run(outline):
            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                self.engine.process(self.doc, regions_only='editable', region_outline=outline)
            lines = [line for line in stderr.getvalue().splitlines() if line.startswith('[region]')]
            return {line.split(' / ')[1].split(':')[0]: line for line in lines}

        def growth(line):
            return [float(v) for v in re.search(r'growth=\[([^\]]+)\]', line).group(1).split(',')]

        lines = run(3)
        self.assertEqual(set(lines), {'arms', 'legs', 'unlabeled'})
        for line in lines.values():
            self.assertIn('outline=3', line)
        self.assertIn('evidence=[2,2,14,8]', lines['arms'])
        self.assertIn('evidence=[2,10,14,16]', lines['legs'])
        # The mask bbox right after outline application, before tracing: exact
        # pixel proof, free of curve-fitting tolerance and handle overshoot.
        self.assertIn('grown=[0,0,16,11]', lines['arms'])
        self.assertIn('grown=[0,7,16,19]', lines['legs'])
        # The remainder is created after both named outlines are rasterized.
        # Only the final two source rows remain in this fixture.
        self.assertIn('evidence=[0,18,16,20]; grown=[0,18,16,20]', lines['unlabeled'])
        arms, legs = growth(lines['arms']), growth(lines['legs'])
        # Every side gets the full radius, clamped only by the 16x20 canvas.
        for side in (0, 1, 2):
            self.assertGreaterEqual(arms[side], 1.9)
        self.assertTrue(2.9 <= arms[3] <= 3.1)
        # Handles can overshoot; the grown bbox above proves the exact 3 px.
        self.assertGreaterEqual(legs[1], 2.9)
        for side in (0, 2, 3):
            self.assertGreaterEqual(legs[side], 1.9)
        # A zero outline traces the exact evidence: no expansion, no grown bbox.
        for line in run(0).values():
            self.assertIn('outline=0', line)
            self.assertNotIn('grown=', line)
            self.assertTrue(all(abs(side) <= .5 for side in growth(line)))

    def test_invalid_outline_is_rejected(self):
        self.prepare({'arms': (self.pair()[0], .9)})
        self.assertRaises(ValueError, self.engine.process, self.doc, True, -1)
        self.assertRaises(ValueError, self.engine.process, self.doc, True, 65)

    def test_document_recalculation_matches_each_layer_at_default_six_pixels(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)}, both=True)
        # Exercise both initial creation and rebuilding a saved 0 px document.
        old = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        for starting in (self.doc, old):
            with self.subTest(saved_regions=bool(starting.get('sourceRegions'))):
                whole = self.engine.process(starting, regions_only='editable', region_outline=6)
                for layer in starting['layers']:
                    request = copy.deepcopy(starting)
                    for target in request['layers']:
                        target['cut'] = target['id'] == layer['id']
                    single = self.engine.process(request, regions_only='editable', region_outline=6)
                    def selections(doc):
                        return {r['prompt']: r for r in doc['sourceRegions']
                                if r['layerId'] == layer['id'] and not r.get('isAlpha')}
                    batch_regions, layer_regions = selections(whole), selections(single)
                    self.assertEqual(set(batch_regions), {'arms', 'legs'})
                    for prompt, region in batch_regions.items():
                        self.assertEqual(region['outlineRadius'], 6)
                        pixels = np.asarray(rasterize(region, (16, 20))) >= 128
                        np.testing.assert_array_equal(pixels,
                            np.asarray(rasterize(layer_regions[prompt], (16, 20))) >= 128)
                        original = a if prompt == 'arms' else b
                        self.assertTrue(np.all(pixels >= original))
                        self.assertTrue(np.any(pixels & ~original), '6 px expansion was skipped')

    def test_outline_claims_only_the_pixels_removed_from_unlabeled(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        plain = self.engine.process(self.doc)
        grown = self.engine.process(copy.deepcopy(self.doc), region_outline=3)
        def ownership(doc):
            owned = {}
            for entry in doc['outputs']:
                with Image.open(self.engine.path(entry['ownershipMask'])) as mask:
                    owned[(entry['prompt'], entry.get('isUnlabeled', False))] = np.asarray(mask) > 0
            return owned
        plain_ownership, grown_ownership = ownership(plain), ownership(grown)
        self.assertEqual(set(plain_ownership), set(grown_ownership))
        for key, pixels in plain_ownership.items():
            if key[1]:
                self.assertTrue(np.all(grown_ownership[key] <= pixels))
            else:
                self.assertTrue(np.all(grown_ownership[key] >= pixels))
        masks = list(grown_ownership.values())
        self.assertFalse(any(np.any(a & b) for i, a in enumerate(masks) for b in masks[i+1:]))
        alpha = np.zeros((20, 16), dtype=bool); alpha[1:] = True
        np.testing.assert_array_equal(np.logical_or.reduce(masks), alpha)
        named = np.logical_or.reduce([np.asarray(rasterize(r, (16, 20))) >= 128
            for r in grown['sourceRegions'] if not r.get('isAlpha') and not r.get('deleted')])
        np.testing.assert_array_equal(grown_ownership[('unlabeled', True)], alpha & ~named)

    def assert_source_output(self, doc):
        visible = {}
        for entry in doc['outputs']:
            if entry.get('isUnlabeled'):
                continue
            source = next(r for r in doc['sourceRegions'] if r['id'] == entry['region']['sourceRegionId'])
            self.assertEqual(entry['region']['contours'], source['contours'])
            layer = next(l for l in doc['layers'] if l['id'] == entry['layerId'])
            with Image.open(self.engine.path(layer['image'])) as image, \
                 Image.open(self.engine.path(entry['ownershipMask'])) as owned, \
                 Image.open(self.engine.path(entry['mask'])) as mask:
                expected = antialias_owned(owned, image.getchannel('A'), source, preserve_ownership=False)
                np.testing.assert_array_equal(np.asarray(mask), np.asarray(expected))
                visible[source['id']] = np.array(mask)
                # Verify the rendered cut too, including its source-relative crop.
                x, y = entry['left']-layer['left'], entry['top']-layer['top']
                bounds = (x, y, x+entry['width'], y+entry['height'])
                expected_alpha = ImageChops.multiply(image.getchannel('A'), expected).crop(bounds)
                with Image.open(self.engine.path(entry['image'])) as cut:
                    np.testing.assert_array_equal(np.asarray(cut.getchannel('A')), np.asarray(expected_alpha))
        return visible

    def test_output_uses_expanded_source_curves_for_creation_recalculation_and_refit(self):
        self.prepare({'detail': (self.mask(6, 12, 5, 11), .9)})
        plain = self.engine.process(self.doc)
        created = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        region = next(r for r in created['sourceRegions'] if not r.get('isAlpha'))
        raw = self.engine.path(region['rawMask']).read_bytes()
        for starting in (self.doc, created,
                         self.engine.refit_regions(created, dict(regionIds=[region['id']], regionOutline=3))):
            with self.subTest(saved=bool(starting.get('sourceRegions')), edited=any(
                    r.get('edited') for r in starting.get('sourceRegions', []))):
                result = self.engine.process(starting, region_outline=3)
                visible = next(iter(self.assert_source_output(result).values()))
                self.assertGreater(np.count_nonzero(visible >= 128), 100)
                self.assertGreater(visible[4, 7], 128, 'Expanded boundary was lost during output fitting')
        with Image.open(self.engine.path(next(e for e in plain['outputs'] if e['prompt']=='detail')['mask'])) as mask:
            self.assertEqual(np.count_nonzero(np.asarray(mask) >= 128), 36)
        self.assertEqual(self.engine.path(region['rawMask']).read_bytes(), raw)

    def test_named_output_regions_keep_their_overlapping_outlines(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        result = self.engine.process(self.doc, region_outline=3)
        first, second = self.assert_source_output(result).values()
        self.assertTrue(np.any((first >= 128) & (second >= 128)))

    def test_identical_source_curves_render_identically_regardless_of_edited_flag(self):
        self.prepare({'detail': (self.mask(6, 12, 5, 11), .9)})
        created = self.engine.process(self.doc, regions_only='editable', region_outline=6)
        first = self.assert_source_output(self.engine.process(created, region_outline=6))
        region = next(r for r in created['sourceRegions'] if not r.get('isAlpha'))
        region['edited'] = True
        second = self.assert_source_output(self.engine.process(created, region_outline=6))
        np.testing.assert_array_equal(first[region['id']], second[region['id']])

    def test_expanded_output_islands_keep_their_own_source_curves(self):
        evidence = self.mask(3, 6, 3, 6) | self.mask(9, 17, 7, 14)
        self.prepare({'eyes': (evidence, .9)})
        created = self.engine.process(self.doc, regions_only='editable', region_outline=6)
        result = self.engine.process(created, region_outline=6)
        self.assertEqual(len(self.assert_source_output(result)), 2)
        for entry in result['outputs']:
            if entry.get('isUnlabeled'):
                continue
            self.assertEqual(entry['islandKey'], entry['region']['islandKey'])

    def test_output_preserves_subpixel_handles_and_edited_part_overrides(self):
        self.prepare({'detail': (self.mask(6, 12, 5, 11), .9)})
        created = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        region = next(r for r in created['sourceRegions'] if not r.get('isAlpha'))
        region['contours'][0]['vertices'][0]['outX'] += .35
        region['edited'] = True
        self.assert_source_output(self.engine.process(created, region_outline=3))
        part = next(r for r in created['partRegions'] if not r.get('isUnlabeled'))
        for contour in part['contours']:
            for vertex in contour['vertices']:
                for key in ('x', 'inX', 'outX'):
                    vertex[key] += .4
        part['edited'] = True
        result = self.engine.process(created, region_outline=3)
        output = next(e for e in result['outputs'] if e['id']==part['partId'])
        self.assertEqual(output['region']['contours'], part['contours'])

    def test_combining_output_islands_unions_their_overlapping_source_curves(self):
        evidence = self.mask(3, 6, 3, 6) | self.mask(9, 17, 7, 14)
        self.prepare({'eyes': (evidence, .9)})
        created = self.engine.process(self.doc, regions_only='editable', region_outline=6)
        created['splitIslands'] = False
        result = self.engine.process(created, region_outline=6)
        output = next(e for e in result['outputs'] if e['prompt']=='eyes')
        expected = np.maximum.reduce([np.asarray(rasterize(r, (16, 20)))
            for r in created['sourceRegions'] if r['prompt']=='eyes' and not r.get('isAlpha')])
        np.testing.assert_array_equal(np.asarray(rasterize(output['region'], (16, 20))), expected)
        self.assertEqual({c['fillGroup'] for c in output['region']['contours']}, {0, 1})
        with Image.open(self.engine.path(output['mask'])) as mask:
            self.assertTrue(np.all((np.asarray(mask) >= 128)[evidence]))
        filename = self.root / 'combined-curves.cuttr'
        self.engine.save(result, filename)
        reopened = self.engine.load(filename)
        saved = next(e for e in reopened['outputs'] if e['prompt']=='eyes')
        np.testing.assert_array_equal(np.asarray(rasterize(saved['region'], (16, 20))), expected)

    def test_single_prompt_creation_ignores_existing_sibling_blockers(self):
        a, b = self.pair()
        self.prepare({'arms': (a, .9), 'legs': (b, .8)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        doc['promptLists'][0]['text'] = 'arms'
        grown = self.engine.process(doc, regions_only=True, region_outline=3)
        region = next(r for r in grown if r['prompt'] == 'arms' and not r.get('isAlpha'))
        pixels = np.asarray(rasterize(region, (16, 20))) >= 128
        self.assertTrue(np.any(pixels & b), 'Existing sibling blocked the raw selection outline')
        self.assertTrue(pixels[10, 7])
        self.assertFalse(pixels[11, 7])

    def test_split_islands_each_get_full_outline(self):
        evidence = np.zeros((20, 16), dtype=bool)
        evidence[2:6, 2:6] = True
        evidence[12:18, 9:15] = True
        self.prepare({'eyes': (evidence, .9)})
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=6)
        islands = [r for r in doc['sourceRegions'] if r.get('islandKey')]
        self.assertEqual(len(islands), 2)
        self.assertTrue(all(r.get('outlineRadius') == 6 for r in islands))
        grown = [np.asarray(rasterize(r, (16, 20))) >= 128 for r in islands]
        self.assertTrue(np.any(grown[0] & grown[1]), 'Island splitting suppressed overlapping halos')
        for pixels in grown:
            self.assertTrue(np.any(pixels & ~evidence), 'Island did not expand')
        np.testing.assert_array_equal(grown[0] | grown[1] | evidence, grown[0] | grown[1],
                                      'Expansion must contain the original evidence')

    def test_overlapping_evidence_grows_for_layer_document_and_refit(self):
        a, b = self.mask(5, 12, 3, 9), self.mask(5, 12, 6, 12)
        self.prepare({'arms': (a, .9), 'legs': (b, .8)}, both=True)
        whole = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        plain = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        ids = [r['id'] for r in plain['sourceRegions'] if not r.get('isAlpha')]
        refitted = self.engine.refit_regions(plain, dict(regionIds=ids, regionOutline=3))
        for layer in self.doc['layers']:
            request = copy.deepcopy(self.doc)
            for target in request['layers']:
                target['cut'] = target['id'] == layer['id']
            single = self.engine.process(request, regions_only='editable', region_outline=3)
            for prompt, original, sibling in [('arms', a, b), ('legs', b, a)]:
                images = []
                for result in (whole, single, refitted):
                    region = next(r for r in result['sourceRegions'] if r['layerId'] == layer['id']
                                  and r['prompt'] == prompt and not r.get('isAlpha'))
                    pixels = np.asarray(rasterize(region, (16, 20))) >= 128
                    self.assertTrue(pixels[14, 7], 'Overlap prevented growth from the shared edge')
                    self.assertTrue(np.any((pixels & ~original) & sibling), 'Sibling clipped the full outline')
                    images.append(pixels)
                np.testing.assert_array_equal(images[0], images[1])
                np.testing.assert_array_equal(images[0], images[2])

    def test_explicit_recalculation_rebuilds_old_outlines_with_matching_settings(self):
        a = self.mask(5, 12, 3, 12)
        self.prepare({'arms': (a, .9), 'legs': (a, .8)})
        # Identical masks previously produced no halo even with outline=3.
        old = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        for region in old['sourceRegions']:
            if not region.get('isAlpha'):
                region['outlineRadius'] = 3
                region.pop('calculationVersion', None)  # Simulate geometry saved by the old expansion pass.
        refreshed = self.engine.process(old, regions_only='editable', region_outline=3)
        for prompt in ('arms', 'legs'):
            _, pixels = self.region_pixels(refreshed, prompt)
            self.assertTrue(pixels[14, 7], 'Same settings retained the previously suppressed halo')

    def test_overlap_outline_keeps_named_ownership_exclusive_and_logs_added_pixels(self):
        a = self.mask(5, 12, 3, 12)
        self.prepare({'arms': (a, .9), 'legs': (a, .8)})
        plain = self.engine.process(self.doc, region_outline=0)
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            grown = self.engine.process(self.doc, region_outline=3)
        for prompt in ('arms', 'legs'):
            line = next(line for line in stderr.getvalue().splitlines() if f'/ {prompt}: contours=' in line)
            self.assertIn('evidencePixels=63', line)
            self.assertGreater(int(re.search(r'addedPixels=(\d+)', line)[1]), 0)
        self.assertFalse(any(k.startswith('_') for r in grown['sourceRegions'] for k in r))
        def ownership(doc):
            return {r['prompt']: np.array(Image.open(self.engine.path(r['ownershipMask'])))
                    for r in doc['outputs']}
        before, after = ownership(plain), ownership(grown)
        self.assertEqual(set(before), set(after))
        # Identical named outlines remain separate ownership records, while
        # their added coverage is assigned once and removed from unlabeled.
        named = [pixels > 0 for prompt, pixels in after.items() if prompt != 'unlabeled']
        self.assertFalse(any(np.any(a & b) for i, a in enumerate(named) for b in named[i+1:]))
        self.assertGreater(sum(np.count_nonzero(pixels) for pixels in named),
                           sum(np.count_nonzero(pixels) for prompt, pixels in before.items()
                               if prompt != 'unlabeled'))

    def test_one_pixel_sam_strip_inside_parent_becomes_thirteen_pixels_thick(self):
        thin, parent = self.mask(10, 11, 5, 11), self.mask()
        self.prepare({'hand': (thin, .9), 'arm': (parent, .8)}, both=True)
        old = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        grown = self.engine.process(old, regions_only='editable', region_outline=6)
        ids = [r['id'] for r in old['sourceRegions'] if r['prompt'] == 'hand']
        refitted = self.engine.refit_regions(old, dict(regionIds=ids, regionOutline=6))
        for result in (grown, refitted):
            for region in result['sourceRegions']:
                if region['prompt'] != 'hand':
                    continue
                pixels = np.asarray(rasterize(region, (16, 20))) >= 128
                np.testing.assert_array_equal(np.flatnonzero(pixels[:, 8]), np.arange(4, 17))
        # The SAM cache itself stays narrow, so recalculation cannot accumulate
        # repeated dilation and 0 px can always restore the original selection.
        for region in grown['sourceRegions']:
            if region['prompt'] == 'hand':
                with Image.open(self.engine.path(region['rawMask'])) as image:
                    np.testing.assert_array_equal(np.asarray(image) >= 128, thin)

    def test_unlabeled_remainder_grows_second_and_yields_to_named_outlines(self):
        a, _ = self.pair()  # Rows 2-7; the rest of the alpha is unlabeled.
        self.prepare({'arms': (a, .9)})
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        # The remainder's outline gets the same before/after bbox proof.
        self.assertIn('/ unlabeled: outline=3; evidence=[0,10,16,20]; grown=[0,10,16,20]',
                      stderr.getvalue())
        remainder = next(r for r in doc['partRegions'] if r.get('isUnlabeled'))
        self.assertEqual(remainder.get('outlineRadius'), 3)
        pixels = np.asarray(rasterize(remainder, (16, 20))) >= 128
        alpha = np.zeros((20, 16), dtype=bool)
        alpha[1:] = True  # Fixture row 0 is transparent.
        arms = np.asarray(rasterize(next(r for r in doc['sourceRegions']
                                         if r['prompt'] == 'arms' and not r.get('isAlpha')), (16, 20))) >= 128
        owned = alpha & arms
        self.assertTrue(np.all((pixels & alpha) >= (alpha & ~owned)),
                        'Remainder keeps all unclaimed alpha pixels')
        self.assertFalse(np.any(pixels & arms), 'Remainder entered the named outline')
        with Image.open(self.engine.path(remainder['rawMask'])) as mask:
            np.testing.assert_array_equal(np.asarray(mask) > 0, alpha & ~arms)
        # Second step: the named outline finished first and claimed the
        # transparent row 0, so the remainder's outline stops there.
        self.assertTrue(arms[0].all())
        self.assertFalse(pixels[0].any(), 'Remainder outline overlaps a finished named outline')
        exact = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        exact_pixels = np.asarray(rasterize(next(r for r in exact['partRegions'] if r.get('isUnlabeled')), (16, 20))) >= 128
        exact_named = np.asarray(rasterize(next(r for r in exact['sourceRegions']
            if r['prompt'] == 'arms' and not r.get('isAlpha')), (16, 20))) >= 128
        np.testing.assert_array_equal(exact_pixels, alpha & ~exact_named)
        # The parallel tracing pool applies the same growth and clip override.
        full = self.engine.process(copy.deepcopy(self.doc), region_outline=3)
        full_pixels = np.asarray(rasterize(next(r for r in full['partRegions'] if r.get('isUnlabeled')), (16, 20))) >= 128
        np.testing.assert_array_equal(full_pixels, pixels)
        unlabeled_output = next(r for r in full['results'] if r.get('isUnlabeled'))
        with Image.open(self.engine.path(unlabeled_output['mask'])) as mask:
            self.assertFalse(np.any((np.asarray(mask) > 0) & arms),
                             'Rendered remainder spills back into a named Bezier outline')

    def test_artifact_islands_are_removed_before_the_outline(self):
        a, _ = self.pair()
        speck = np.zeros((20, 16), dtype=bool)
        speck[18, 15] = True
        self.prepare({'arms': (a | speck, .9)})
        self.doc['artifactThreshold'] = 10
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            doc = self.engine.process(self.doc, regions_only='editable', region_outline=3)
        _, pixels = self.region_pixels(doc, 'arms')
        self.assertFalse(pixels[18, 15], 'Artifact island survived into the region')
        self.assertTrue(pixels[0].all(), 'Outline still grows around the kept island')
        cleanup = stderr.getvalue()
        self.assertIn('[artifact cleanup]', cleanup)
        self.assertIn('deleted 1 clumps / 1 selection pixels before region outline', cleanup)
        self.assertIn('1px@[15,18,16,19] (area; alpha=disabled)', cleanup)
        self.assertIn('raw SAM mask retained; deleted pixels excluded from output', cleanup)
        region_ids = [r['id'] for r in doc['sourceRegions'] if r['prompt'] == 'arms' and not r.get('isAlpha')]
        refit_log = io.StringIO()
        with contextlib.redirect_stderr(refit_log):
            self.engine.refit_regions(doc, dict(regionIds=region_ids, regionOutline=3))
        self.assertIn('deleted 1 clumps / 1 selection pixels before region refit outline',
                      refit_log.getvalue())
        # The speck is never erased from coverage: it joins the remainder.
        remainder = next(r for r in doc['partRegions'] if r.get('isUnlabeled'))
        self.assertTrue((np.asarray(rasterize(remainder, (16, 20))) >= 128)[18, 15])

    def test_faint_island_removed_by_minimum_average_alpha(self):
        a, _ = self.pair()
        faint = np.zeros((20, 16), dtype=bool)
        faint[12:16, 2:6] = True  # 16 px island
        rgba = np.array(self.pixels)
        rgba[12:16, 2:6, 3] = 5  # ~2% average alpha, below the 4% floor
        self.doc['layers'][0]['image'] = self.engine.png(Image.fromarray(rgba), 'source')
        self.doc['layers'][0]['fingerprint'] = hashlib.sha256(
            self.engine.path(self.doc['layers'][0]['image']).read_bytes()).hexdigest()
        self.prepare({'arms': (a | faint, .9)})
        self.doc['minIslandAlpha'] = 4
        doc = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        _, pixels = self.region_pixels(doc, 'arms')
        self.assertFalse(pixels[12:16, 2:6].any(), 'Faint island survived the alpha floor')
        self.assertTrue(pixels[2:8, 2:14].all(), 'Solid island is kept')
        self.doc['minIslandAlpha'] = 0
        kept = self.engine.process(self.doc, regions_only='editable', region_outline=0)
        union = np.zeros((20, 16), dtype=bool)
        for region in kept['sourceRegions']:
            if region['prompt'] == 'arms' and not region.get('isAlpha'):
                union |= np.asarray(rasterize(region, (16, 20))) >= 128
        self.assertTrue(union[12:16, 2:6].all(), 'Zero disables alpha filtering')


if __name__ == '__main__':
    unittest.main()
