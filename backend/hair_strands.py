"""Count-only assessment and a resumable, front-to-back hair extraction loop."""
import hashlib
import json

import numpy as np
from scipy.ndimage import distance_transform_edt
from extraction_settings import cut_options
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
        from multi_division import divide_model
        cut=dict(name=strand_name(generation),path=engine.path(engine.png(mask,'masks')),bounds=frame(layer))
        pieces,islands=divide_model(engine,doc,layer_id,[cut],f'hair-generation-{generation}',
            island_area_percent=island_area_percent,min_loop_area=min_loop_area,hair_cut=True,**cut_options(multi=True))
        strand,*elements=pieces
        remainder=max(elements,key=lambda p: sum(pixels(engine,p).getchannel('A').histogram()[1:]))
        state = dict(state, phase='fill', generation=generation, strandId=strand['id'], remainderIslands=islands,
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
                    from joint_cushions import append_fill_group
                    from extraction_settings import common_settings
                    defaults=common_settings()
                    append_fill_group(engine,doc,piece,tile,frame(parent),defaults['jointBlurPx'],strand=True,scale_percent=defaults['jointScalePercent'])
                    engine.update_workspace_cuts(doc,{piece['id']})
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
    result['substrand_policy'] = (
        'After the major cuts, isolate every movable lock and the retained base at native resolution. '
        'Trace each visible tip back to its fork. Include the fringe, face-framing and behind-ear locks. '
        'Keep one continuous root-to-primary-tip trunk. Cut each visibly diverging side branch across its base. '
        'Give the stem and the detached strand separate editable Fill shape cushions centered on that same cut, '
        'with local hair colors and alpha-only edge blur. Isolate both owners, then check rest and swing. '
        'Record the output IDs and names for each fork, or an explicit no-visible-fork finding for that lock.')
    if state:
        result.update(movable_count=state['movableCount'],generation=state['generation'],fixed_base=state['fixedBase'])
        if state.get('strandId'):
            result.update(strand_id=state['strandId'], remainder_island_count=state['remainderIslands'],
                          remainder_layer_ids=state.get('remainderIds',[layer['id']]))
    if phase == 'assess':
        result['instruction'] = ('Use this isolated layer for a disposable infographic. Count independently movable '
            'major locks; combine stationary hair into one fixed base. Discard all locations. Start with only the counts.')
    elif phase == 'select':
        result['instruction'] = ('Inspect the original native crop to identify the frontmost movable lock. '
            'Generate its mask with image generation, register it against the artwork, and submit select. '
            'Keep its split tips together. Use SAM 3 only for a temporary broad hair location preview.')
    elif phase == 'fill':
        fill_bounds, overlay = guide
        result.update(fill_guide=save_png(overlay,'hair-gap-'),fill_bounds=fill_bounds,
            instruction='Review the magenta removed lock. Supply a white mask of underlying hair to restore '
            'in this guide frame, or no_fill if the lock hung entirely free. Inspect the filled result before selecting again.')
    elif phase == 'history':
        result['instruction'] = 'This snapshot shows a previous generation with its saved fill shape.'
    else:
        result.update(motion=layer['hairMotion'],
            instruction='The major-lock loop is complete. Review every isolated lock and fixed base now. '
                        'For each forked layer run full_hair_extraction with locks=[], the appropriate final_fixed '
                        'and registered final_forks masks. Finish after verifying the named branch and stem layers.')
    return result
