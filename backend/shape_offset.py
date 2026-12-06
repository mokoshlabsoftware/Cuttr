"""Signed, round offsets of antialiased shape coverage in document pixels."""
from math import isqrt

import numpy as np
from PIL import Image
from scipy.ndimage import maximum_filter1d, minimum_filter1d


def offset_coverage(padded, amount):
    """Reduce a disk of coverage samples at each pixel, discarding the input halo."""
    radius = abs(amount)
    samples = np.asarray(padded)
    height, width = samples.shape[0] - 2*radius, samples.shape[1] - 2*radius
    filter_row = maximum_filter1d if amount > 0 else minimum_filter1d
    combine = np.maximum if amount > 0 else np.minimum
    previous_span = None
    for dy in range(radius + 1):
        span = isqrt(radius*radius - dy*dy)
        if span != previous_span:
            rows = filter_row(samples, 2*span + 1, axis=1)[:, radius:radius+width]
            previous_span = span
        if dy == 0:
            result = rows[radius:radius+height].copy()
        else:
            for start in (radius-dy, radius+dy):
                combine(result, rows[start:start+height], out=result)
    return Image.fromarray(result)


def expanded_bounds(shape, bounds):
    margin = max(0, shape.get('pushPull', 0))
    l, t, r, b = bounds
    return l-margin, t-margin, r+margin, b+margin
