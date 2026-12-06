"""Read-only render review of the immediate outputs of a layer division."""
import math

import numpy as np
from PIL import Image, ImageDraw

from regions import sample_contour


def split_layers(doc, moving_id, retained_id):
    layers = {layer['id']: layer for layer in doc['layers']}
    moving = layers.get(moving_id)
    if not moving or moving_id == retained_id or not moving.get('vectorParentId'):
        raise ValueError('Choose distinct moving and retained outputs of one division.')
    parent = layers[moving['vectorParentId']]
    siblings = [layer for layer in layers.values() if layer.get('vectorParentId') == parent['id']]
    for step in reversed(doc.get('recipeSteps', [])):
        if step.get('operation') in ('divide', 'divideModel', 'split') and step['target']['id'] == parent['id']:
            ids = {output['id'] for output in step['outputs']}
            if moving_id in ids:
                siblings = [layer for layer in siblings if layer['id'] in ids]
                break
    if retained_id not in {layer['id'] for layer in siblings}:
        raise ValueError('The moving and retained layers must belong to the same division.')
    return parent, siblings


def render_review(engine, doc, moving_id, retained_id, bounds, pivot, swing_degrees, coverage_bounds):
    parent, siblings = split_layers(doc, moving_id, retained_id)
    layers = [parent, *siblings]
    if bounds is None:
        bounds = (max(0, min(l['left'] for l in layers)), max(0, min(l['top'] for l in layers)),
                  min(doc['width'], max(l['left'] + l['width'] for l in layers)),
                  min(doc['height'], max(l['top'] + l['height'] for l in layers)))
    left, top, right, bottom = bounds
    if not (0 <= left < right <= doc['width'] and 0 <= top < bottom <= doc['height']):
        raise ValueError('Review bounds must be a nonempty rectangle inside the canvas.')
    if coverage_bounds:
        x, y, r, b = coverage_bounds
        if not (left <= x < r <= right and top <= y < b <= bottom):
            raise ValueError('The expected coverage rectangle must be inside the review bounds.')
    if pivot and not all(math.isfinite(v) for v in pivot):
        raise ValueError('Supply finite document coordinates for the pivot.')

    pixels = {}
    for layer in layers:
        with Image.open(engine.path(layer['image'])) as opened:
            pixels[layer['id']] = opened.convert('RGBA')

    moving_pixels = pixels[moving_id].convert('RGBa') if pivot else None

    def render(stack, box, angle=0):
        x, y, r, b = box
        result = Image.new('RGBA', (r-x, b-y))
        for layer in stack:
            source = pixels[layer['id']]
            lx, ly = layer['left'], layer['top']
            if angle and layer['id'] == moving_id:
                px, py = pivot
                c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
                inverse = (c, -s, px + c*(x-px) - s*(y-py) - lx,
                           s, c, py + s*(x-px) + c*(y-py) - ly)
                tile = moving_pixels.transform(result.size, Image.Transform.AFFINE, inverse, Image.Resampling.BICUBIC)
                result.alpha_composite(tile.convert('RGBA'))
            else:
                x0, y0 = max(x,lx), max(y,ly)
                x1, y1 = min(r,lx+source.width), min(b,ly+source.height)
                if x0 < x1 and y0 < y1:
                    tile = source.crop((x0-lx, y0-ly, x1-lx, y1-ly))
                    result.alpha_composite(tile, (x0-x,y0-y))
        return result

    # Compare native pixels in strips so the counters are independent of preview size.
    lost = gained = changed = covered = 0
    for y in range(top, bottom, 128):
        box = (left, y, right, min(y + 128, bottom))
        original = np.asarray(render([parent], box))
        assembled = np.asarray(render(siblings, box))
        source_ink = original[:, :, 3] >= 128
        rest_ink = assembled[:, :, 3] >= 128
        covered += int(source_ink.sum())
        lost += int((source_ink & ~rest_ink).sum())
        gained += int((rest_ink & ~source_ink).sum())
        rgb_delta = np.abs(original[:, :, :3].astype(np.int16) - assembled[:, :, :3])
        changed += int(((rgb_delta.max(axis=2) > 8) & source_ink & rest_ink).sum())

    moving = next(l for l in siblings if l['id'] == moving_id)
    retained = next(l for l in siblings if l['id'] == retained_id)
    stationary = [l for l in siblings if l['id'] != moving_id]
    views = [('Source', [parent], 0), ('Split at rest', siblings, 0), ('Moving piece', [moving], 0),
             ('Moving piece hidden', stationary, 0), ('Retained surface', [retained], 0)]
    if pivot:
        for angle in (-swing_degrees, swing_degrees):
            views.append((f'Swing {angle:+g} degrees', siblings, angle))
    scale = min(448/(right-left), 320/(bottom-top), 1)
    size = (max(1, round((right-left)*scale)), max(1, round((bottom-top)*scale)))
    def preview(stack, angle):
        # Composite before downsampling so joined antialiased edges match the native render.
        # Include the Lanczos filter footprint on both sides of each preview band.
        panel = Image.new('RGBA', size)
        ratio = (bottom-top)/size[1]
        rows = max(1, int(256/ratio))
        for row in range(0, size[1], rows):
            end = min(row+rows, size[1])
            y0 = max(top, math.floor(top+(row-3)*ratio))
            y1 = min(bottom, math.ceil(top+(end+3)*ratio))
            band = render(stack, (left,y0,right,y1), angle)
            sample = (0, top+row*ratio-y0, right-left, min(band.height, top+end*ratio-y0))
            panel.paste(band.resize((size[0], end-row), Image.Resampling.LANCZOS, box=sample), (0,row))
        return panel
    panels = [(label, preview(stack, angle)) for label, stack, angle in views]

    guide = panels[4][1].copy()
    draw = ImageDraw.Draw(guide)
    counts = {}
    def point(x, y):
        return ((x + retained['left'] - left)*size[0]/(right-left),
                (y + retained['top'] - top)*size[1]/(bottom-top))
    for field, color in [('fillerOutline', '#58cfff'), ('layerOutline', '#ffbc68')]:
        contours = (retained.get(field) or {}).get('contours', [])
        counts[field] = sum(len(c['vertices']) for c in contours)
        for contour in contours:
            vertices = contour['vertices']
            if not vertices:
                continue
            curve = [point(x, y) for x, y in sample_contour(contour)]
            draw.line(curve + curve[:1], fill=color)
            for vertex in vertices:
                x, y = point(vertex['x'], vertex['y'])
                draw.rectangle((x-1, y-1, x+1, y+1), fill=color)
    panels.insert(5, ('Retained curves (fill blue, outline gold)', guide))
    # A neutral checker exposes transparent openings in pale and dark artwork alike.
    width, height = max(242, size[0]), size[1]
    sheet = Image.new('RGB', (width*3, (height+24)*math.ceil(len(panels)/3)), '#292929')
    draw = ImageDraw.Draw(sheet)
    for i, (label, panel) in enumerate(panels):
        x, y = (i%3)*width, (i//3)*(height+24)
        draw.text((x+4, y+4), label, fill='white')
        y += 24
        for row in range(0, height, 12):
            for col in range(0, size[0], 12):
                shade = '#686868' if (row//12 + col//12)%2 else '#555555'
                draw.rectangle((x+col, y+row, x+min(col+12,size[0])-1, y+min(row+12,height)-1), fill=shade)
        sheet.paste(panel, (x, y), panel)

    report = dict(source_layer_id=parent['id'], moving_layer_id=moving_id, retained_layer_id=retained_id,
                  sibling_ids_back_to_front=[l['id'] for l in siblings], bounds=bounds, pivot=pivot,
                  swing_degrees=swing_degrees if pivot else None, retained_anchor_counts=counts,
                  source_covered_pixels=covered, lost_coverage_pixels=lost, gained_coverage_pixels=gained,
                  changed_visible_rgb_pixels=changed)
    if coverage_bounds:
        x, y, r, b = coverage_bounds
        missing = {}
        for label, stack, angle in views:
            if label in ('Source', 'Moving piece'):
                continue
            total = 0
            for row in range(y, b, 128):
                end = min(row+128, b)
                tile = render(stack, (x,row,r,end), angle)
                total += int((np.asarray(tile.getchannel('A')) < 128).sum())
            missing[label] = total
        report.update(coverage_bounds=coverage_bounds, uncovered_probe_pixels=missing)
    return sheet, report
