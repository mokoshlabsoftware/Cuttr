"""Collision-aware region expansion before Bezier tracing."""
from pathlib import Path
import sys
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from region_expand import MAX_RADIUS, expand_region, expand_regions, outline_region, validate_radius


class FullOutline(unittest.TestCase):
    def test_thin_evidence_gets_full_radius(self):
        mask = np.zeros((40, 40), dtype=bool)
        mask[20, 15:25] = True
        grown = outline_region(mask, 6)
        np.testing.assert_array_equal(np.flatnonzero(grown[:, 20]), np.arange(14, 27))
        self.assertTrue(grown[20, 9:31].all())
        self.assertFalse(grown[14, 9], 'Euclidean corners must stay rounded')

    def test_island_outlines_equal_raw_union_outline_even_when_they_overlap(self):
        a, b = np.zeros((40, 40), dtype=bool), np.zeros((40, 40), dtype=bool)
        a[15:20, 10:18], b[15:20, 22:30] = True, True
        grown_a, grown_b = outline_region(a, 6), outline_region(b, 6)
        self.assertTrue(np.any(grown_a & grown_b))
        self.assertTrue(np.any(grown_a & b))
        np.testing.assert_array_equal(grown_a | grown_b, outline_region(a | b, 6))

    def test_border_fractional_empty_full_and_zero(self):
        mask = np.zeros((8, 8), dtype=bool)
        mask[0, 0] = True
        yy, xx = np.indices(mask.shape)
        np.testing.assert_array_equal(outline_region(mask, 1.5), xx**2 + yy**2 <= 1.5**2)
        np.testing.assert_array_equal(outline_region(mask, 0), mask)
        self.assertIsNot(outline_region(mask, 0), mask)
        for filled in (False, True):
            pixels = np.full((8, 8), filled)
            np.testing.assert_array_equal(outline_region(pixels, 6), pixels)
        for bad in (-1, 65, float('nan'), '6'):
            self.assertRaises(ValueError, outline_region, mask, bad)


class RegionExpand(unittest.TestCase):

    @staticmethod
    def canvas(*rects, shape=(40, 40)):
        masks = []
        for top, left, bottom, right in rects:
            mask = np.zeros(shape, dtype=bool)
            mask[top:bottom, left:right] = True
            masks.append(mask)
        return masks

    def test_expands_into_free_space_by_exactly_the_radius(self):
        (mask,) = self.canvas((15, 15, 25, 25))
        (expanded,) = expand_regions([mask], 3)
        self.assertTrue(np.all(expanded >= mask))
        # Euclidean growth: straight edges advance exactly 3 pixels.
        self.assertTrue(expanded[12, 15:25].all() and expanded[27, 15:25].all())
        self.assertFalse(expanded[11, 15] or expanded[28, 15])
        # Corners are rounded: (12, 12) sits sqrt(18) pixels from the square.
        self.assertFalse(expanded[12, 12])

    def test_zero_radius_returns_copies(self):
        (mask,) = self.canvas((15, 15, 25, 25))
        (expanded,) = expand_regions([mask], 0)
        np.testing.assert_array_equal(expanded, mask)
        self.assertIsNot(expanded, mask)

    def test_adjacent_regions_never_overlap_after_expansion(self):
        left, right = self.canvas((10, 10, 30, 20), (10, 20, 30, 30))
        expanded = expand_regions([left, right], 5)
        self.assertFalse(np.any(expanded[0] & expanded[1]))
        for mask, result in zip([left, right], expanded):
            self.assertTrue(np.all(result >= mask))

    def test_expansion_stops_at_a_neighbors_original_boundary(self):
        left, right = self.canvas((10, 10, 30, 20), (10, 20, 30, 30))
        grown_left, grown_right = expand_regions([left, right], 5)
        # The shared edge column belongs to the right region; neither expands into it.
        self.assertFalse(grown_left[:, 20].any())
        self.assertTrue(grown_right[5:35, 20].all())

    def test_contested_free_space_goes_to_the_nearest_region(self):
        # A two-pixel gap: each side gets the column nearest to it.
        left, right = self.canvas((10, 10, 30, 19), (10, 21, 30, 30))
        grown_left, grown_right = expand_regions([left, right], 5)
        self.assertTrue(grown_left[20, 19] and not grown_right[20, 19])
        self.assertTrue(grown_right[20, 20] and not grown_left[20, 20])

    def test_enclosed_region_blocks_outward_growth_and_fills_its_hole(self):
        outer = np.zeros((40, 40), dtype=bool)
        outer[5:35, 5:35] = True
        inner = np.zeros((40, 40), dtype=bool)
        inner[18:22, 18:22] = True
        outer[16:24, 16:24] = False  # A two-pixel free ring around the inner region.
        grown_outer, grown_inner = expand_regions([outer, inner], 3)
        self.assertFalse(np.any(grown_outer & grown_inner))
        # The ring splits by proximity: outer takes the first column, inner the second.
        self.assertTrue(grown_outer[16, 20] and grown_outer[23, 20])
        self.assertTrue(grown_inner[17, 20] and grown_inner[22, 20])
        self.assertTrue(np.all(grown_outer >= outer) and np.all(grown_inner >= inner))

    def test_radius_larger_than_the_gap_preserves_disjointness(self):
        left, right = self.canvas((10, 10, 30, 18), (10, 22, 30, 30))
        expanded = expand_regions([left, right], MAX_RADIUS)
        self.assertFalse(np.any(expanded[0] & expanded[1]))
        self.assertEqual((expanded[0] | expanded[1]).sum(), 40 * 40)  # Every free pixel is within reach.

    def test_empty_and_missing_masks(self):
        self.assertEqual(expand_regions([], 3), [])
        empty = np.zeros((40, 40), dtype=bool)
        (full,) = self.canvas((0, 0, 40, 40))
        grown_empty, grown_full = expand_regions([empty, full], 3)
        self.assertFalse(grown_empty.any())  # Nothing to grow from.
        np.testing.assert_array_equal(grown_full, full)  # No free space left.

    def test_rejects_invalid_radius_and_mismatched_shapes(self):
        (mask,) = self.canvas((15, 15, 25, 25))
        for bad in (-1, MAX_RADIUS + 1, float('nan'), '3', None):
            self.assertRaises(ValueError, expand_regions, [mask], bad)
        self.assertRaises(ValueError, expand_regions, [mask, np.zeros((10, 10), dtype=bool)], 3)
        self.assertRaises(ValueError, validate_radius, 3.5 + 1j)


class RegionExpandSingle(unittest.TestCase):

    @staticmethod
    def canvas(*rects, shape=(40, 40)):
        masks = []
        for top, left, bottom, right in rects:
            mask = np.zeros(shape, dtype=bool)
            mask[top:bottom, left:right] = True
            masks.append(mask)
        return masks

    def test_grows_into_free_space_but_never_into_others(self):
        mask, others = self.canvas((10, 10, 20, 20), (10, 24, 20, 34))
        expanded = expand_region(mask, others, 3)
        self.assertTrue(np.all(expanded >= mask))
        self.assertFalse(np.any(expanded & others))
        self.assertTrue(expanded[15, 20] and expanded[15, 21])  # Nearer to the mask.
        self.assertFalse(expanded[15, 22])  # Nearer to others, though within radius.
        self.assertFalse(expanded[15, 24])  # The neighbor's own pixel stays its own.

    def test_nearer_neighbor_blocks_a_claim_within_radius(self):
        # Others sit 9 columns past the mask edge: beyond the grown edge, yet
        # near enough to own contested pixels. A narrow crop would miss this.
        mask, others = self.canvas((10, 10, 20, 13), (10, 21, 20, 22))
        expanded = expand_region(mask, others, 5)
        self.assertTrue(expanded[15, 16])   # 4 from the mask, 5 from others.
        self.assertFalse(expanded[15, 17])  # 5 from the mask, 4 from others.

    def test_shared_originals_both_grow_into_free_space(self):
        # Overlap is valid selection evidence, so its exterior edge seeds both
        # halos. Neither region may grow into the other's exclusive originals.
        mask, others = self.canvas((10, 10, 20, 20), (10, 15, 20, 25))
        expanded = expand_region(mask, others, 3)
        self.assertTrue(expanded[22, 12])   # Nearest original is mask-only.
        self.assertTrue(expanded[22, 17])   # Nearest original is the shared span.
        other_side = expand_region(others, mask, 3)
        self.assertTrue(other_side[22, 17])
        self.assertFalse(np.any((expanded & ~mask) & others))
        self.assertFalse(np.any((other_side & ~others) & mask))
        for single, batch in zip((expanded, other_side), expand_regions([mask, others], 3)):
            np.testing.assert_array_equal(single, batch)

    def test_identical_overlapping_regions_get_the_full_outline(self):
        (mask,) = self.canvas((10, 10, 20, 20))
        alone = expand_region(mask, np.zeros_like(mask), 3)
        overlapping = expand_region(mask, mask, 3)
        np.testing.assert_array_equal(overlapping, alone)
        for batch in expand_regions([mask, mask], 3):
            np.testing.assert_array_equal(batch, alone)

    def test_adjacent_originals_still_block_growth(self):
        left, right = self.canvas((10, 10, 30, 20), (10, 20, 30, 30))
        grown_left = expand_region(left, right, 6)
        grown_right = expand_region(right, left, 6)
        self.assertFalse(np.any(grown_left & grown_right))
        self.assertFalse(grown_left[:, 20].any())

    def test_remainder_yields_to_shared_named_outline_seeds(self):
        mask, named = self.canvas((10, 10, 20, 20), (10, 15, 20, 25))
        grown = expand_region(mask, named, 3, allow_shared_seeds=False)
        self.assertTrue(grown[22, 12])
        self.assertFalse(grown[22, 17])
        self.assertFalse(np.any((grown & ~mask) & named))

    def test_zero_radius_and_empty_mask(self):
        mask, others = self.canvas((10, 10, 20, 20), (10, 24, 20, 34))
        np.testing.assert_array_equal(expand_region(mask, others, 0), mask)
        empty = np.zeros((40, 40), dtype=bool)
        self.assertFalse(expand_region(empty, others, 5).any())

    def test_rejects_invalid_input(self):
        mask, others = self.canvas((10, 10, 20, 20), (10, 24, 20, 34))
        self.assertRaises(ValueError, expand_region, mask, others, -1)
        self.assertRaises(ValueError, expand_region, mask, np.zeros((5, 5), dtype=bool), 3)


if __name__ == '__main__':
    unittest.main()
