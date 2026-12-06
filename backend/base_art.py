"""Registered base artwork corrections. All writes use fresh project assets."""
import math

import numpy as np
from PIL import Image, ImageChops

from source_reload import replace_source_pixels


def smudge(image, path, diameter, strength):
    """Pull previously painted pixels along the stroke with a soft round tip."""
    radius = diameter / 2
    half = math.ceil(radius)
    axis = np.arange(-half, half + 1)
    distance = np.hypot(axis[:, None], axis)
    tip = Image.fromarray(np.rint(255 * strength * np.clip(1 - (distance/radius)**2, 0, 1)).astype('uint8'))
    # Interpolate in premultiplied space, including at transparent boundaries.
    left = max(0, math.floor(min(x for x,y in path))-half)
    top = max(0, math.floor(min(y for x,y in path))-half)
    right = min(image.width, math.ceil(max(x for x,y in path))+half+1)
    bottom = min(image.height, math.ceil(max(y for x,y in path))+half+1)
    if right <= left or bottom <= top:
        return image
    before = image.crop((left,top,right,bottom)).convert('RGBa')
    surface = before.copy()
    path = [(x-left,y-top) for x,y in path]
    previous = tuple(round(v) for v in path[0])
    for (x0,y0),(x1,y1) in zip(path, path[1:]):
        steps = max(1, math.ceil(math.hypot(x1-x0, y1-y0) / max(1, radius*.35)))
        for i in range(1, steps+1):
            x, y = round(x0+(x1-x0)*i/steps), round(y0+(y1-y0)*i/steps)
            if (x,y) == previous:
                continue
            px, py = previous
            donor = surface.crop((px-half, py-half, px+half+1, py+half+1))
            surface.paste(donor, (x-half, y-half), tip)
            previous = (x,y)
    changed = np.any(np.asarray(before) != np.asarray(surface), axis=2)
    image.paste(surface.convert('RGBA'), (left,top), Image.fromarray(changed))
    return image


def edit_base_art(engine, doc, options):
    root = next((l for l in doc['layers'] if l['id'] == options['layerId']), None)
    if not doc.get('layerWorkspace') or not root or not root.get('isInitialImage') or root['kind'] == 'group':
        raise ValueError('Choose a base image in Art edit.')
    with Image.open(engine.path(root['image'])) as opened:
        image = opened.convert('RGBA')
    original = root.get('baseArtOriginal') or root['image']
    action = options['action']
    if action == 'smudge':
        diameter, strength = options['diameter'], options['opacity']
        if not (1 <= diameter <= 200 and 0 <= strength <= 1):
            raise ValueError('Invalid smudge brush settings.')
        points = [(x-root['left'], y-root['top']) for x,y in options['points']]
        if len(points) < 2:
            return doc
        image = smudge(image, points, diameter, strength)
    elif action in ('brush','restore'):
        with Image.open(engine.path(options['stamp'])) as opened:
            stamp = opened.convert('RGBA')
        x, y = options['x']-root['left'], options['y']-root['top']
        if action == 'brush':
            image.alpha_composite(stamp, (x,y))
        else:
            with Image.open(engine.path(original)) as base:
                patch = base.convert('RGBA').crop((x,y,x+stamp.width,y+stamp.height))
            image.paste(patch, (x,y), stamp.getchannel('A'))
    else:
        raise ValueError('Unknown base artwork tool.')
    with Image.open(engine.path(root['image'])) as prior:
        if ImageChops.difference(image, prior.convert('RGBA')).getbbox(alpha_only=False) is None:
            return doc
    root['baseArtOriginal'] = original
    return replace_source_pixels(engine, doc, root, image)
