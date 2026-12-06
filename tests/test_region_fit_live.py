"""Live Bézier fitting: territory escape, fill, alpha certification, shared cubics."""
import copy
import sys
import unittest
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from regions import rasterize, trace_region, validate_regions
from region_fit_live import fit_live, live_settings, _span_certified, FitControl


def box(mask, ident, alpha=None):
    source = alpha if alpha is not None else np.where(mask, 255, 0).astype(np.uint8)
    return dict(trace_region(mask, source, 'layer', ident, ident), id=ident)


class LiveFit(unittest.TestCase):
    def test_settings_defaults_and_reject_invalid(self):
        self.assertEqual(live_settings({})['liveFitSpeed'], 1)
        with self.assertRaises(ValueError):
            live_settings({'liveFitSpeed': 0})
        with self.assertRaises(ValueError):
            live_settings({'liveFitJoinDistance': 17})

    def test_misplaced_vertex_escapes_and_keeps_ids(self):
        alpha = np.full((40, 80), 255, np.uint8)
        left = np.zeros(alpha.shape, bool); left[8:32, 4:30] = True
        right = np.zeros(alpha.shape, bool); right[8:32, 50:76] = True
        a, b = box(left, 'a', alpha), box(right, 'b', alpha)
        victim = a['contours'][0]['vertices'][0]
        identity = victim['id']
        victim.update(x=63, y=20, inX=63, inY=18, outX=63, outY=22)
        frames = []
        result = fit_live([a, b], alpha, {'collapseSharedSpaces': True, 'liveFitRuntimeLimit': 3, 'liveFitSpeed': 2}, 'layer',
                          {'a', 'b'}, emit_frame=frames.append)
        ids = {v['id'] for c in result[0]['contours'] for v in c['vertices']}
        self.assertIn(identity, ids)
        moved = next(v for c in result[0]['contours'] for v in c['vertices'] if v['id'] == identity)
        self.assertLess(moved['x'], 56)
        self.assertGreater(len(frames), 2)
        self.assertTrue(any(f['phase'] == 'running' for f in frames))
        self.assertEqual({v['id'] for f in frames for r in f['regions'] if r['id']=='a' for c in r['contours'] for v in c['vertices'] if v['id']==identity}, {identity})

    def test_two_regions_fill_gap_and_share_reversed_cubic(self):
        alpha = np.full((36, 80), 255, np.uint8)
        left = np.zeros(alpha.shape, bool); left[8:28, 6:28] = True
        right = np.zeros(alpha.shape, bool); right[8:28, 52:74] = True
        regions = [box(left, 'a', alpha), box(right, 'b', alpha)]
        result = fit_live(regions, alpha, {'collapseSharedSpaces': True, 'liveFitJoinDistance': 6,
                                           'liveFitRuntimeLimit': 4, 'liveFitAttractAlpha': False, 'liveFitSpeed': 2}, 'layer', {'a', 'b'})
        named = [r for r in result if not r.get('isAlpha')]
        seams = {}
        for region in named:
            for contour in region['contours']:
                for i, v in enumerate(contour['vertices']):
                    if not v.get('seamId'):
                        continue
                    end = contour['vertices'][(i + 1) % len(contour['vertices'])]
                    curve = ((v['x'], v['y']), (v['outX'], v['outY']), (end['inX'], end['inY']), (end['x'], end['y']))
                    if v.get('seamReverse'):
                        curve = curve[::-1]
                    if v['seamId'] in seams:
                        self.assertTrue(np.allclose(seams[v['seamId']], curve, atol=1e-8))
                    seams[v['seamId']] = curve
        self.assertGreater(len(seams), 0)
        validate_regions(result, {'layer'})

    def test_outside_bulge_is_confined_and_alpha_is_unchanged(self):
        alpha = np.zeros((40, 40), np.uint8); alpha[6:34, 6:34] = 255
        inner = np.zeros_like(alpha, bool); inner[12:28, 12:28] = True
        region = box(inner, 'shape', alpha)
        saved_alpha = alpha.copy()
        a = region['contours'][0]['vertices'][0]
        b = region['contours'][0]['vertices'][1]
        a['outX'], a['outY'] = 2, 2
        b['inX'], b['inY'] = 3, 3
        self.assertFalse(_span_certified(alpha > 0, a, b))
        result = fit_live([region], alpha, {'collapseSharedSpaces': True, 'liveFitRuntimeLimit': 2}, 'layer', {'shape'})
        np.testing.assert_array_equal(alpha, saved_alpha)
        aa, bb = result[0]['contours'][0]['vertices'][0], result[0]['contours'][0]['vertices'][1]
        self.assertTrue(_span_certified(alpha > 0, aa, bb) or any(i.get('kind')=='blocked' for i in (result[0].get('collapseReport') or {}).get('issues', [])))

    def test_hole_and_disconnected_islands_do_not_bridge(self):
        alpha = np.zeros((50, 80), np.uint8)
        alpha[4:24, 4:24] = 255
        alpha[4:24, 50:70] = 255
        alpha[10:14, 10:14] = 0
        left = np.zeros_like(alpha, bool); left[4:24, 4:24] = True; left[10:14, 10:14] = False
        right = np.zeros_like(alpha, bool); right[4:24, 50:70] = True
        regions = [box(left, 'a', alpha), box(right, 'b', alpha)]
        saved = copy.deepcopy([c for r in regions for c in r['contours']])
        result = fit_live(regions, alpha, {'collapseSharedSpaces': True, 'liveFitJoinDistance': 8,
                                           'liveFitRuntimeLimit': 1.5}, 'layer', {'a', 'b'})
        seams = [v.get('seamId') for r in result if not r.get('isAlpha') for c in r['contours'] for v in c['vertices'] if v.get('seamId')]
        self.assertEqual(seams, [])
        self.assertTrue(any(r.get('uncollapsedContours') for r in result if not r.get('isAlpha')))

    def test_duplicate_evidence_is_ambiguous_not_deleted(self):
        alpha = np.full((30, 30), 255, np.uint8)
        blob = np.zeros_like(alpha, bool); blob[8:22, 8:22] = True
        a, b = box(blob, 'a', alpha), box(blob.copy(), 'b', alpha)
        result = fit_live([a, b], alpha, {'collapseSharedSpaces': True, 'liveFitRuntimeLimit': 1}, 'layer', {'a', 'b'})
        self.assertEqual({r['id'] for r in result if not r.get('isAlpha')}, {'a', 'b'})
        report = next(r['collapseReport'] for r in result if r.get('collapseReport'))
        self.assertTrue(report['reasons'].get('containment') or any(i.get('kind')=='ambiguous' for i in report.get('issues', [])))

    def test_pause_keep_and_cancel_controls(self):
        alpha = np.full((24, 24), 255, np.uint8)
        mask = np.zeros_like(alpha, bool); mask[6:18, 6:18] = True
        region = box(mask, 'a', alpha)
        control = FitControl(); control.command = 'cancel'
        with self.assertRaises(InterruptedError):
            fit_live([region], alpha, {'collapseSharedSpaces': True, 'liveFitRuntimeLimit': 2}, 'layer', {'a'},
                     control=control)
        control = FitControl(); control.command = 'keep'
        kept = fit_live([copy.deepcopy(region)], alpha, {'collapseSharedSpaces': True, 'liveFitRuntimeLimit': 2},
                        'layer', {'a'}, control=control)
        self.assertTrue(any(not r.get('isAlpha') for r in kept))
