"""Second-pass masks: grow separated selections, then soften their edges."""
import numpy as np
from PIL import Image, ImageChops, ImageFilter
from scipy.ndimage import distance_transform_edt


MAX_RADIUS = 256


def validate_radius(value):
    if type(value) not in (int, float) or not np.isfinite(value) or not 0 <= value <= MAX_RADIUS:
        raise ValueError(f'Mask outline and feather must be finite numbers from 0 to {MAX_RADIUS} pixels.')


def adjusted_mask(mask, outline, feather):
    """Distances are in source pixels; fractional expansion adds partial coverage.

    This receives the final Bezier-rasterized output mask, never raw SAM
    evidence, binary ownership, or a cropped cutout. Each part is independent,
    so overlap is intentionally retained.
    """
    validate_radius(outline)
    validate_radius(feather)
    mask = mask.convert('L')
    original = mask
    if not mask.getbbox():
        return mask
    if outline > 0:
        pixels = np.asarray(mask) >= 128
        distances = distance_transform_edt(~pixels)
        coverage = np.clip(outline + 1 - distances, 0, 1)
        mask = Image.fromarray(np.rint(coverage * 255).astype(np.uint8))
    if feather > 0:
        mask = mask.filter(ImageFilter.GaussianBlur(float(feather)))
    # Feather only the added edge. Never erode the source selection or reduce
    # its original opacity (thin, faint details otherwise disappear entirely).
    return ImageChops.lighter(original, mask)


def settings_for(doc, entry):
    if entry.get('isUnlabeled'):
        return 0.0, 0.0
    matches = [s for s in doc.get('maskAdjustments', []) if s['layerId'] == entry['layerId'] and
               s['prompt'].casefold() == entry['prompt'].casefold()]
    setting = next((s for s in matches if s.get('cutId') == entry['id']), None)
    if setting is None:
        setting = next((s for s in matches if not s.get('cutId')), doc)
    return float(setting.get('maskOutline', 0)), float(setting.get('maskFeather', 0))
