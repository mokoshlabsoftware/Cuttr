"""Full SAM outlines and collision-aware remainder expansion.

Named source selections use outline_region: every raw evidence edge gets the
full radius independently. The collision helpers are for ownership/remainders,
where named outlines retain priority.
"""
import numpy as np
from scipy.ndimage import distance_transform_edt


MAX_RADIUS = 64


def validate_radius(radius):
    if type(radius) not in (int, float) or not np.isfinite(radius) or not 0 <= radius <= MAX_RADIUS:
        raise ValueError(f'Region outline must be a finite number from 0 to {MAX_RADIUS} pixels.')


def outline_region(mask, radius):
    """Dilate raw selection evidence by the full Euclidean radius on its canvas.

    Other prompts and islands are deliberately irrelevant. Applying this to
    each original island and unioning the results equals dilating the raw union,
    while preserving island identities for saved edits and deletion.
    """
    validate_radius(radius)
    mask = np.asarray(mask, dtype=bool)
    if radius <= 0 or not mask.any():
        return mask.copy()
    pad = int(np.ceil(radius))
    ys, xs = np.nonzero(mask)
    top, bottom = max(0, ys.min()-pad), min(mask.shape[0], ys.max()+pad+1)
    left, right = max(0, xs.min()-pad), min(mask.shape[1], xs.max()+pad+1)
    grown = mask.copy()
    grown[top:bottom, left:right] = distance_transform_edt(~mask[top:bottom, left:right]) <= radius
    return grown


def expand_regions(masks, radius):
    """Dilate each boolean mask by up to radius pixels without collisions.

    Every result is a superset of its input. Disjoint inputs stay disjoint;
    overlapping inputs may share growth seeded from their shared originals.
    Holes enclosed by a single region fill inward from their own boundary.
    """
    validate_radius(radius)
    if not masks:
        return []
    masks = [np.asarray(mask, dtype=bool) for mask in masks]
    if any(mask.shape != masks[0].shape for mask in masks):
        raise ValueError('Region masks must share one canvas shape.')
    if radius <= 0:
        return [mask.copy() for mask in masks]
    occupied = np.logical_or.reduce(masks)
    if not occupied.any():
        return [mask.copy() for mask in masks]
    # Keep all memberships at the nearest seed, including overlapping prompts.
    distances, nearest = distance_transform_edt(~occupied, return_indices=True)
    rows, cols = np.nonzero(~occupied & (distances <= radius))
    nr, nc = nearest[0][rows, cols], nearest[1][rows, cols]
    expanded = [mask.copy() for mask in masks]
    for index, mask in enumerate(masks):
        pick = mask[nr, nc]
        expanded[index][rows[pick], cols[pick]] = True
    return expanded


def expand_region(mask, others, radius, *, allow_shared_seeds=True):
    """Grow one mask by up to radius pixels, never into others' pixels.

    Free pixels join when their nearest occupied pixel belongs to this mask,
    even when that seed also belongs to another prompt. Existing overlaps are
    retained and may share a halo, but no growth enters sibling-only pixels.
    Set allow_shared_seeds=False for a lower-priority remainder that must yield
    to named outlines even where they already overlap its original pixels.
    """
    validate_radius(radius)
    mask = np.asarray(mask, dtype=bool)
    others = np.asarray(others, dtype=bool)
    if mask.shape != others.shape:
        raise ValueError('Region masks must share one canvas shape.')
    if radius <= 0 or not mask.any():
        return mask.copy()
    # Growth cannot reach past the original bounds plus the radius, but a
    # blocking neighbor within twice the radius still decides ownership, so
    # the distance pass runs on the wider window.
    pad = 2*int(np.ceil(radius)) + 1
    ys, xs = np.nonzero(mask)
    top, bottom = max(0, ys.min()-pad), min(mask.shape[0], ys.max()+pad+1)
    left, right = max(0, xs.min()-pad), min(mask.shape[1], xs.max()+pad+1)
    mine_crop = mask[top:bottom, left:right]
    others_crop = others[top:bottom, left:right]
    distances, nearest = distance_transform_edt(~(mine_crop | others_crop), return_indices=True)
    rows, cols = np.nonzero(distances <= radius)
    owned = ~(mine_crop | others_crop)
    rows, cols = rows[owned[rows, cols]], cols[owned[rows, cols]]
    nr, nc = nearest[0][rows, cols], nearest[1][rows, cols]
    keep = mine_crop[nr, nc]
    if not allow_shared_seeds:
        keep &= ~others_crop[nr, nc]
    expanded = mask.copy()
    expanded[top+rows[keep], left+cols[keep]] = True
    return expanded
