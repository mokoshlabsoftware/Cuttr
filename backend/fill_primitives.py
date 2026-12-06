"""Editable cubic primitives in the owning layer's native Fill shape."""
import math
import uuid
from extraction_settings import fill_defaults


def primitive(kind, bounds):
    left, top, right, bottom = bounds
    width, height = right - left, bottom - top
    if not all(map(math.isfinite, bounds)) or not (0 < width <= 30000 and 0 < height <= 30000):
        raise ValueError('Choose a finite, positive shape up to 30,000 pixels across.')
    k = 4 * (math.sqrt(2) - 1) / 3

    def point(x, y, ix=0, iy=0, ox=0, oy=0):
        return dict(id=uuid.uuid4().hex, x=x, y=y, inX=x+ix, inY=y+iy, outX=x+ox, outY=y+oy, edgeKind='cut')

    if kind == 'rectangle':
        return [point(left, top), point(right, top), point(right, bottom), point(left, bottom)]
    side = min(width, height)
    left += (width-side)/2
    top += (height-side)/2
    right, bottom = left+side, top+side
    if kind == 'circle':
        radius = side/2
        h = k*radius
        return [point(left+radius, top, -h, 0, h, 0), point(right, top+radius, 0, -h, 0, h),
                point(left+radius, bottom, h, 0, -h, 0), point(left, top+radius, 0, h, 0, -h)]
    if kind != 'rounded_square':
        raise ValueError('Choose circle, rectangle or rounded_square.')
    r = side/4
    h = k*r
    return [point(left+r, top, -h), point(right-r, top, ox=h), point(right, top+r, iy=-h),
            point(right, bottom-r, oy=h), point(right-r, bottom, ix=h), point(left+r, bottom, ox=-h),
            point(left, bottom-r, iy=h), point(left, top+r, oy=-h)]


def edit_primitive(engine, doc, layer_id, kind, bounds=None, anchor_id=None):
    layer = engine.workspace_split_target(doc, layer_id)
    if layer.get('isInitialImage') or not layer.get('layerOutline'):
        raise ValueError('Choose an editable working layer with an Outline shape.')
    shape = layer.get('fillerOutline')
    if kind == 'delete':
        if bounds is not None or not anchor_id:
            raise ValueError('Choose one existing Fill shape contour by anchor ID.')
        contour = next((c for c in (shape or {}).get('contours', []) if
                        any(v['id'] == anchor_id for v in c['vertices'])), None)
        if contour is None:
            raise ValueError('This Fill shape does not contain the selected contour.')
        shape['contours'].remove(contour)
    else:
        if anchor_id or bounds is None or len(bounds) != 4:
            raise ValueError('Supply document bounds for the new shape.')
        x, y = layer['left'], layer['top']
        l, t, r, b = bounds
        if max(x+layer['width'], r)-min(x, l) > 30000 or max(y+layer['height'], b)-min(y, t) > 30000:
            raise ValueError('The combined layer exceeds the maximum layer size.')
        vertices = primitive(kind, (l-x, t-y, r-x, b-y))
        if shape is None:
            engine.initialize_remainder_fill(layer, doc)
            shape = layer['fillerOutline']
        if not layer.get('fillerSettings'):
            layer['fillerSettings'] = fill_defaults()
        group = max((c.get('fillGroup', 0) for c in shape['contours']), default=-1)+1
        shape['contours'].append(dict(fillGroup=group, vertices=vertices))
        anchor_id = vertices[0]['id']
    if not layer.get('vectorSource'):
        layer['vectorSource'] = {k: layer[k] for k in ('image','left','top','width','height')}
    shape.update(edited=True, transferredSpans=[])
    layer.pop('fillShapeFromCut', None)
    engine.edit_workspace_outline(doc, layer_id)
    return anchor_id
