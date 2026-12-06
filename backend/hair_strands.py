"""Count-only assessment and a resumable, front-to-back hair extraction loop."""
import hashlib
import json

import numpy as np
from scipy.ndimage import distance_transform_edt
from PIL import Image, ImageChops


def strand_name(number):
    letters = ''
    while number:
        number, digit = divmod(number - 1, 26)
        letters = chr(ord('A') + digit) + letters
    return 'strand' + letters


def frame(layer):
    x, y = layer['left'], layer['top']
    return x, y, x + layer['width'], y + layer['height']


def pixels(engine, layer):
    with Image.open(engine.path(layer['image'])) as opened:
        return opened.convert('RGBA')


def registration(layer, image, phase, guide=None):
    proof = (layer['id'], frame(layer), phase, layer.get('hairStrandState'))
    digest = hashlib.sha256(json.dumps(proof, sort_keys=True).encode())
    digest.update(image.tobytes())
    if guide:
        bounds, overlay = guide
        digest.update(json.dumps(bounds).encode())
        digest.update(overlay.tobytes())
    return digest.hexdigest()


def fill_guide(engine, doc, layer, image):
    parent = next(l for l in doc['layers'] if l['id'] == layer['vectorParentId'])
    strand_id = layer['hairStrandState']['strandId']
    strand = next(l for l in doc['layers'] if l['id'] == strand_id)
    guide = Image.new('RGBA', (parent['width'], parent['height']))
    guide.paste(image, (layer['left'] - parent['left'], layer['top'] - parent['top']))
    alpha = pixels(engine, strand).getchannel('A')
    tint = Image.new('RGBA', alpha.size, (255, 0, 255))
    tint.putalpha(alpha.point(lambda a: a // 2))
    guide.alpha_composite(tint, (strand['left'] - parent['left'], strand['top'] - parent['top']))
    return frame(parent), guide


def extract(engine, doc, layer_id, action, save_png, *, movable_count=None, fixed_base=True,
            token=None, mask_path=None, bounds=None, no_fill=False, island_area_percent=5, min_loop_area=16):
    layer = engine.workspace_split_target(doc, layer_id)
    if layer.get('isLatent') and action != 'inspect':
        raise ValueError('Choose the active generation to continue extracting hair.')
    state = layer.get('hairStrandState')
    phase = 'history' if layer.get('isLatent') else state['phase'] if state else 'assess'
    image = pixels(engine, layer)
    guide = fill_guide(engine, doc, layer, image) if phase == 'fill' else None
    if bounds is not None and mask_path is None:
        raise ValueError('Supply a registered PNG with crop bounds.')
    if action != 'start' and movable_count is not None:
        raise ValueError('Supply the assessed movable count only when starting the loop.')
    if (mask_path and action not in ('select','fill')) or (no_fill and action != 'fill'):
        raise ValueError('Supply only inputs for the current phase.')
    if action != 'inspect' and (token != registration(layer,image,phase,guide) or
            action != {'assess':'start','select':'select','fill':'fill'}.get(phase)):
        raise ValueError('Inspect the current generation and use its registration and next action.')

    def finish(current, progress):
        progress['phase'] = 'complete'
        current['hairMotion'] = 'fixed' if progress['fixedBase'] else 'movable'
        if not progress['fixedBase']:
            current['name'] = strand_name(progress['movableCount'])
            for step in reversed(doc.get('recipeSteps') or []):
                output = next((p for p in step.get('outputs', []) if p['id'] == current['id']), None)
                if output is not None:
                    output['name'] = current['name']
                    if step['operation'] == 'divide':
                        step['remainderName'] = current['name']
                    break

    if action == 'start':
        if type(movable_count) is not int or movable_count < 0 or movable_count + int(fixed_base) < 1:
            raise ValueError('Count independently movable whole locks and optionally one fixed base.')
        state = dict(phase='select', generation=0, movableCount=movable_count, fixedBase=fixed_base)
        only_group = movable_count + int(fixed_base) == 1
        if layer.get('isInitialImage'):
            from layer_recipe import working_copy
            working_copy(engine,doc,layer_id)
            copy_id = doc['recipeSteps'][-1]['outputs'][0]['id']
            layer = next(l for l in doc['layers'] if l['id'] == copy_id)
        if only_group:
            finish(layer,state)
        layer['hairStrandState'] = state
    elif action == 'select':
        if mask_path is None:
            raise ValueError('Supply a reviewed mask of the closest independently movable whole lock.')
        generation = state['generation'] + 1
        mask, _ = engine.read_workspace_mask(doc,layer,mask_path,'Strand','auto',bounds,trace=False)
        mask = ImageChops.multiply(mask,image.getchannel('A').point(lambda a: 255 if a else 0))
        counts = []
        strand, *elements = engine.divide_workspace_layer(doc, layer_id, strand_name(generation),
            f'hair-generation-{generation}', filename=engine.path(engine.png(mask,'masks')), space='layer',
            island_area_percent=island_area_percent, min_loop_area=min_loop_area, island_counts=counts,
            first_on_top=True)
        remainder = max(elements,key=lambda p: sum(pixels(engine,p).getchannel('A').histogram()[1:]))
        engine.render_workspace_piece(doc,strand)
        engine.render_workspace_piece(doc,remainder)
        strand['hairMotion'] = 'movable'
        state = dict(state, phase='fill', generation=generation, strandId=strand['id'], remainderIslands=counts[1],
                     remainderIds=[p['id'] for p in elements])
        layer = remainder
        layer['hairStrandState'] = state
    elif action == 'fill':
        if bool(mask_path) == no_fill:
            raise ValueError('Supply a reviewed gap mask or explicitly confirm no_fill.')
        if mask_path:
            parent = next(l for l in doc['layers'] if l['id'] == layer['vectorParentId'])
            strand = next(l for l in doc['layers'] if l['id'] == state['strandId'])
            mask, _ = engine.read_workspace_mask(doc,parent,mask_path,'Hair gap','auto',bounds,trace=False)
            cover = Image.new('L',mask.size)
            cover.paste(pixels(engine,strand).getchannel('A'),
                        (strand['left']-parent['left'],strand['top']-parent['top']))
            gap = ImageChops.multiply(mask,cover).point(lambda v: 255 if v >= 128 else 0)
            if not gap.getbbox():
                raise ValueError('The reviewed fill shape must intersect the removed lock.')
            ids = state.get('remainderIds') or [layer_id]
            owners = [next(p for p in doc['layers'] if p['id']==key) for key in ids]
            nearest = None
            if len(owners)>1:
                labels = np.zeros((parent['height'],parent['width']),dtype=np.int32)
                for index,piece in enumerate(owners,1):
                    registered = pixels(engine,piece).getchannel('A').crop((
                        parent['left']-piece['left'],parent['top']-piece['top'],
                        parent['left']-piece['left']+parent['width'],parent['top']-piece['top']+parent['height']))
                    labels[np.asarray(registered)>0] = index
                nearest = labels[tuple(distance_transform_edt(labels==0,return_distances=False,return_indices=True))]
            for index,piece in enumerate(owners,1):
                tile = gap if nearest is None else Image.fromarray((nearest==index)&(np.asarray(gap)>0)).convert('L')
                if tile.getbbox():
                    engine.set_workspace_filler(doc,piece['id'],engine.path(engine.png(tile,'masks')),
                                                frame(parent),full_silhouette=False,curve_tolerance=.5)
        if state['generation'] == state['movableCount'] + int(state['fixedBase']) - 1:
            finish(layer,state)
        else:
            state['phase'] = 'select'

    if action != 'inspect':
        phase = state['phase']
        image = pixels(engine,layer)
        guide = fill_guide(engine, doc, layer, image) if phase == 'fill' else None
    result = dict(phase=phase, layer_id=layer['id'], bounds=frame(layer),
                  registration=registration(layer,image,phase,guide), snapshot=save_png(image,'hair-current-'))
    result['substrand_policy'] = ('For subdivisions, retain a visible root-to-tip trunk. Cut small side strands '
        'across their bases at visible forks. Keep unforked hair and highlights intact. Extend the trunk’s '
        'editable Fill shape with an elliptical cushion spanning the fork cut, using nearby hair pixels. '
        'Inspect the trunk with the branch hidden and check coverage through the intended swing.')
    if state:
        result.update(movable_count=state['movableCount'],generation=state['generation'],fixed_base=state['fixedBase'])
        if state.get('strandId'):
            result.update(strand_id=state['strandId'], remainder_island_count=state['remainderIslands'],
                          remainder_layer_ids=state.get('remainderIds',[layer['id']]))
    if phase == 'assess':
        result['instruction'] = ('Use this isolated layer for a disposable infographic. Count independently movable '
            'major locks; combine stationary hair into one fixed base. Discard all locations. Start with only the counts.')
    elif phase == 'select':
        result['instruction'] = ('Inspect this current snapshot. Locate the closest independently movable whole lock '
            'with SAM, inspect and refine its native mask, and submit select. Keep its split tips together.')
    elif phase == 'fill':
        fill_bounds, overlay = guide
        result.update(fill_guide=save_png(overlay,'hair-gap-'),fill_bounds=fill_bounds,
            instruction='Review the magenta removed lock. Supply a white mask of underlying hair to restore '
            'in this guide frame, or no_fill if the lock hung entirely free. Inspect the filled result before selecting again.')
    elif phase == 'history':
        result['instruction'] = 'This snapshot shows a previous generation with its saved fill shape.'
    else:
        result.update(motion=layer['hairMotion'],instruction='Extraction complete.')
    return result
