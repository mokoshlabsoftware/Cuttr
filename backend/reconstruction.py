"""Registered filler guides and pixel patches in the owner's document frame."""
import hashlib
import re
import uuid
import numpy as np
from PIL import Image, ImageChops
from scipy.ndimage import distance_transform_edt, label, map_coordinates, uniform_filter


FILL_BUCKET = 64


def resolve_effect(layers, source):
    """Resolve the exact reconstruction stage, including its registered frame."""
    keys = ('layerId', 'attachmentId', 'effectId')
    if not isinstance(source, dict) or not all(isinstance(source.get(k), str) and source[k] for k in keys):
        raise ValueError('Choose a reconstruction owner, attachment and effect by ID.')
    if type(source.get('useEffectMask', False)) is not bool:
        raise ValueError('Invalid reconstruction source mask setting.')
    owner = layers.get(source['layerId'])
    patches = [p for p in (owner or {}).get('reconstructions', []) if p.get('id') == source['attachmentId']]
    if len(patches) == 1:
        stack = patches[0].get('effects', [])
        indices = [i for i, effect in enumerate(stack) if effect.get('id') == source['effectId']]
        if len(indices) == 1 and stack[indices[0]]['kind'] == 'reconstruction':
            return owner, patches[0], indices[0]
    raise ValueError('Choose an existing reconstruction effect on the specified attachment and layer.')


def fill_buckets(mask, focus=None):
    """Segment this revision's missing pixels; every donor remains globally available."""
    height, width = mask.shape
    rows = np.maximum.reduceat(mask, np.arange(0, height, FILL_BUCKET), axis=0)
    active = np.maximum.reduceat(rows, np.arange(0, width, FILL_BUCKET), axis=1)
    ys, xs = np.nonzero(active)
    if not len(xs):
        return []
    boxes = [(int(x), int(y), min(int(x)+FILL_BUCKET,width), min(int(y)+FILL_BUCKET,height))
             for x,y in zip(xs*FILL_BUCKET,ys*FILL_BUCKET)]
    if focus is None:
        focus = ((min(b[0] for b in boxes)+max(b[2] for b in boxes))/2,
                 (min(b[1] for b in boxes)+max(b[3] for b in boxes))/2)
    x,y = focus
    return sorted(boxes,key=lambda b: (max(b[0]-x,0,x-b[2])**2 + max(b[1]-y,0,y-b[3])**2,
                                       (b[0]+b[2]-2*x)**2 + (b[1]+b[3]-2*y)**2))


def fill_color_buckets(pixels, support, missing, sampling_radius, distance_blur, boxes, cross_blur=0):
    nearest = distance_transform_edt(~support, return_distances=False, return_indices=True)
    buckets = _sample_fill_buckets(pixels, support, missing, sampling_radius, distance_blur, boxes, nearest)
    if not cross_blur:
        yield from buckets
        return

    field = np.zeros((*missing.shape, 3), dtype=np.uint8)
    seams = np.zeros_like(missing)
    height, width = missing.shape
    for (left, top, right, bottom), y, x, colors in buckets:
        field[y, x] = colors
        # Include the next row and column so a meeting on a tile edge is detected.
        area = np.s_[top:min(bottom+1,height), left:min(right+1,width)]
        local_missing = missing[area]
        local_seams = seams[area]
        for axis in (0, 1):
            before, after = ((np.s_[:-1,:], np.s_[1:,:]) if axis == 0 else
                             (np.s_[:,:-1], np.s_[:,1:]))
            # Adjacent samples along the same rasterized border follow one another.
            # A jump in donor coordinates marks competing parts of the outline.
            jump = np.any(np.abs(np.diff(nearest[:,area[0],area[1]], axis=axis+1)) > 1, axis=0)
            meeting = jump & local_missing[before] & local_missing[after]
            local_seams[before] |= meeting
            local_seams[after] |= meeting

    del nearest
    components = label(missing)[0] if seams.any() else None
    for box in boxes:
        left, top, right, bottom = box
        y, x = np.nonzero(missing[top:bottom,left:right])
        y += top
        x += left
        colors = field[y,x]
        x0, y0 = max(0,left-cross_blur), max(0,top-cross_blur)
        area = np.s_[y0:bottom+cross_blur, x0:right+cross_blur]
        if components is not None and seams[area].any():
            _blend_fill_meetings(colors, field[area], components[area], seams[area], y-y0, x-x0, cross_blur)
        yield box, y, x, colors


def _blend_fill_meetings(colors, field, components, seams, y, x, radius):
    # Work in connected fill only. A hole or a nearby disconnected patch must
    # never contribute hidden RGB, even if it is inside the filter's footprint.
    for component in np.unique(components[seams]):
        mask = components == component
        selected = np.flatnonzero(mask[y,x])
        if not selected.size:
            continue
        distance = distance_transform_edt(~(seams & mask))[y[selected],x[selected]]
        active = distance < radius
        selected = selected[active]
        if not selected.size:
            continue
        t = distance[active] / radius
        blend = 1 - t*t*(3-2*t)
        coords = y[selected], x[selected]

        # Two box passes give a tapered kernel with exactly the requested reach.
        def filter_at_targets(values):
            result = values.astype(np.float32)
            for reach in (radius//2, radius-radius//2):
                if reach:
                    uniform_filter(result, size=2*reach+1, mode='constant', output=result)
            return result[coords]

        weights = filter_at_targets(mask)
        for channel in range(3):
            smooth = filter_at_targets(field[:,:,channel] * mask) / weights
            original = colors[selected,channel]
            colors[selected,channel] = np.rint(original + blend*(smooth-original)).clip(0,255)


def _sample_fill_buckets(pixels, support, missing, sampling_radius, distance_blur, boxes, nearest):
    height, width = support.shape
    if sampling_radius == 1 and distance_blur == 0:
        for box in boxes:
            left,top,right,bottom = box
            y,x = np.nonzero(missing[top:bottom,left:right])
            y += top
            x += left
            sy,sx = nearest[:,y,x]
            yield box,y,x,pixels[sy,sx,:3]
        return
    weight = support * (pixels[:, :, 3] / np.float32(255))
    planes = [Image.fromarray(weight)] + [
        Image.fromarray(weight * pixels[:, :, channel]) for channel in range(3)]
    levels = []
    while planes[0].size != (1, 1):
        w, h = planes[0].size
        planes = [plane.resize(((w+1)//2, (h+1)//2), Image.Resampling.BILINEAR) for plane in planes]
        levels.append([np.asarray(p) for p in planes])
    # Share the global donor field across buckets. A donor on the other side
    # of a tile boundary must contribute exactly as it would in one full render.
    for box in boxes:
        left,top,right,bottom = box
        y,x = np.nonzero(missing[top:bottom,left:right])
        y += top
        x += left
        sy, sx = nearest[:, y, x]
        edge = pixels[sy, sx, :3].astype(np.float32)
        distance = np.hypot(y - sy, x - sx)
        toward_fill = np.clip((distance - 1) / 24, 0, 1)
        radius = sampling_radius + (distance-1) * (.25 + 1.75*toward_fill**2) * (distance_blur/100)
        lod = np.minimum(np.log2(np.maximum(1, radius)), len(levels))
        colors = edge.copy()
        for level in range(1, int(np.ceil(lod.max()))+1):
            i = np.flatnonzero(np.abs(lod-level) < 1)
            if not i.size:
                continue
            planes = levels[level-1]
            h, w = planes[0].shape
            # Distance widens the filter around the nearest outline sample.
            coordinates = ((sy[i]+.5)*h/height-.5, (sx[i]+.5)*w/width-.5)
            weights = map_coordinates(planes[0], coordinates, order=1, mode='nearest')
            blend = 1 - np.abs(lod[i]-level)
            for channel, plane in enumerate(planes[1:]):
                samples = map_coordinates(plane, coordinates, order=1, mode='nearest')
                local = np.divide(samples, weights, out=edge[i,channel].copy(), where=weights>0)
                colors[i,channel] += blend * (local-edge[i,channel])
        yield box,y,x, np.rint(colors).clip(0,255).astype(np.uint8)



def fill_coverage(fill, occluder, visible):
    return ImageChops.multiply(Image.fromarray(fill), ImageChops.lighter(
        Image.fromarray(occluder), ImageChops.invert(visible)))


def registration(layer, isolated, coverage):
    h = hashlib.sha256()
    h.update(str((layer['id'], layer['left'], layer['top'], isolated.size)).encode())
    h.update(isolated.tobytes())
    h.update(coverage.tobytes())
    return h.hexdigest()


def guide_image(isolated, coverage, color):
    if not re.fullmatch(r'#[0-9a-fA-F]{6}', color):
        raise ValueError('Enter a fill shape color as #RRGGBB.')
    return Image.composite(Image.new('RGBA', isolated.size, color), isolated, coverage)


def reconstruction_effect(layer_id, coverage, outline, feather, **curve_options):
    from regions import trace_region
    alpha = np.asarray(coverage)
    inside = alpha >= 128 if alpha.max() >= 128 else alpha > 0
    shape = trace_region(inside, inside, layer_id, is_alpha=True, compact=True, synthesize=True, **curve_options)
    shape['id'] = 'reconstruction:' + uuid.uuid4().hex
    return dict(id=uuid.uuid4().hex, kind='reconstruction', visible=True, shape=shape,
                maskRenderVersion=2, outlinePx=outline, featherPx=feather, offsets=[0.0]*18, corrections={}, radius=0, threshold=20)


def patch_image(generated, coverage, outline, feather):
    if any(type(n) is not int or not 0 <= n <= 64 for n in (outline, feather)):
        raise ValueError('Outline and feather must be between 0 and 64 source pixels.')
    if generated.size != coverage.size:
        raise ValueError('Register the generated image to the guide dimensions first.')
    alpha = np.asarray(coverage)
    if alpha.any() and (outline or feather):
        # Treat fractional boundary samples as fractional distances. Leaving
        # their old coverage inside an expanded opaque ring creates dark seams.
        padded = alpha.copy()
        reach = outline + feather + 2
        for y in range(0,alpha.shape[0],384):
            for x in range(0,alpha.shape[1],384):
                tile = alpha[y:y+384,x:x+384]
                if tile.min()==255:
                    continue
                x0,y0 = max(0,x-reach),max(0,y-reach)
                part = alpha[y0:y+tile.shape[0]+reach,x0:x+tile.shape[1]+reach]
                if not part.any():
                    continue
                dist, nearest = distance_transform_edt(part==0,return_indices=True)
                section = np.s_[y-y0:y-y0+tile.shape[0],x-x0:x-x0+tile.shape[1]]
                dist = dist[section] + 1 - part[nearest[0][section],nearest[1][section]] / 255.
                ramp = ((outline+feather+1-dist)/(feather+1)).clip(0,1)
                padded[y:y+tile.shape[0],x:x+tile.shape[1]] = np.maximum(tile,np.rint(255*ramp))
        coverage = Image.fromarray(padded)
    result = generated.convert('RGBA')
    result.putalpha(ImageChops.multiply(result.getchannel('A'), coverage))
    return result
