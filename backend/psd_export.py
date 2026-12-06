"""Prepare editable PSD layer masks from final Cuttr coverage."""
from dataclasses import dataclass

from PIL import Image, ImageChops
from psd_tools import PSDImage


DEFAULT_MASK_RING = 100
MIN_MASK_RING = 100
MAX_MASK_RING = 4096


class ExportPSD(PSDImage):
    """Bound the floating-point working set while PSDImage.save builds its preview."""
    preview_pixel_budget = 2_000_000

    def composite(self, viewport=None, *args, **kwargs):
        if viewport is not None or not self.is_updated() or self.width*self.height <= self.preview_pixel_budget:
            return super().composite(viewport, *args, **kwargs)
        height = max(1,self.preview_pixel_budget//self.width)
        preview = Image.new(self.pil_mode,self.size)
        for top in range(0,self.height,height):
            box = (0,top,self.width,min(top+height,self.height))
            band = super().composite(box,*args,**kwargs)
            preview.paste(band,(0,top))
        return preview


def export_settings(doc):
    enabled = doc.get('exportWithMask', True)
    ring = doc.get('maskRing', DEFAULT_MASK_RING)
    if type(enabled) is not bool:
        raise ValueError('Export with mask must be enabled or disabled.')
    # bool is an int in Python, so use an exact type check here.
    if type(ring) is not int or not MIN_MASK_RING <= ring <= MAX_MASK_RING:
        raise ValueError(f'Mask ring must be a whole number from {MIN_MASK_RING} to {MAX_MASK_RING} pixels.')
    return enabled, ring


@dataclass
class MaskedLayer:
    pixels: Image.Image
    mask: Image.Image
    left: int
    top: int


def rejection_mask(engine, doc, layer, size):
    """Return saved cleanup rejection in immutable source-local coordinates."""
    combined = Image.new('L', size)
    for region in doc.get('sourceRegions', []):
        if region.get('layerId') != layer['id'] or not region.get('isRejected'):
            continue
        asset = region.get('rawMask')
        if not asset:
            raise ValueError(f"Saved cleanup data is missing for {layer['name']}.")
        with Image.open(engine.path(asset)) as rejected:
            if rejected.size != size:
                raise ValueError(f"Saved cleanup data does not match {layer['name']}.")
            combined = ImageChops.lighter(combined, rejected.convert('L'))
    return combined


def prepare_masked_layer(source, coverage, rejected, layer, entry, ring):
    """Return one padded original crop and its separate final-coverage mask."""
    if source.mode != 'RGBA':
        source = source.convert('RGBA')
    if coverage.size != source.size or rejected.size != source.size:
        raise ValueError(f"Prepared mask dimensions do not match {entry['prompt']}.")

    # Cleanup is appearance, not destructive source editing. Keep the original
    # RGBA below the layer mask while excluding saved rejected pixels from it.
    coverage = coverage.convert('L').copy()
    if rejected.getbbox() is not None:
        coverage.paste(0, mask=rejected)
    bounds = coverage.getbbox()
    label = entry.get('displayName') or entry['prompt']
    if bounds is None:
        raise ValueError(f'Prepared mask has no coverage for {label}.')
    if ImageChops.multiply(source.getchannel('A'), coverage).getbbox() is None:
        raise ValueError(f'Prepared mask has no visible pixels for {label}.')

    left = max(0, bounds[0] - ring)
    top = max(0, bounds[1] - ring)
    right = min(source.width, bounds[2] + ring)
    bottom = min(source.height, bounds[3] + ring)
    crop = (left, top, right, bottom)
    return MaskedLayer(source.crop(crop), coverage.crop(crop),
                       layer['left'] + left, layer['top'] + top)
