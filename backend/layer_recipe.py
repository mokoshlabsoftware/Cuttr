"""Operation records for the portable layer recipe. Artwork stays in the project."""
from collections import defaultdict
from copy import deepcopy
from base64 import b64decode, b64encode
from io import BytesIO
import re
import uuid

from PIL import Image

from regions import rasterize_coverage


def pack_mask(source, image, offset):
    # Store only first-part evidence, including any registered overhang. The
    # original source frame lets replay scale all four edges consistently.
    box = image.getbbox()
    if not box:
        return None
    stream = BytesIO()
    image.crop(box).convert('1', dither=Image.Dither.NONE).save(stream, 'PNG')
    return dict(png=b64encode(stream.getvalue()).decode('ascii'), left=offset[0]+box[0],
                top=offset[1]+box[1], sourceWidth=source['width'], sourceHeight=source['height'])


def registered_mask(engine, source, spec):
    width, height = spec['sourceWidth'], spec['sourceHeight']
    if not all(type(v) is int and 0<v<=30000 for v in (width,height)):
        raise ValueError('Invalid source frame in saved recipe mask.')
    with Image.open(BytesIO(b64decode(spec['png'], validate=True)), formats=['PNG']) as image:
        if image.mode != '1' or max(image.size)>30000:
            raise ValueError('Invalid saved recipe mask.')
        x, y = spec['left'], spec['top']
        sx, sy = source['width']/width, source['height']/height
        bounds = (source['left']+round(x*sx), source['top']+round(y*sy),
                  source['left']+round((x+image.width)*sx), source['top']+round((y+image.height)*sy))
        if not (0 < bounds[2]-bounds[0] <= 30000 and 0 < bounds[3]-bounds[1] <= 30000):
            raise ValueError('The saved mask does not fit the new layer. Choose a replacement mask.')
        return engine.path(engine.png(image.convert('L'),'masks')), bounds


def attach_replacement(engine, doc, layer_id, filename):
    layer = engine.workspace_split_target(doc,layer_id)
    if not layer.get('vectorSource') or layer.get('isInitialImage'):
        raise ValueError('Choose an editable cut for the reconstruction.')
    size = layer['width'], layer['height']
    with Image.open(filename, formats=['PNG']) as opened:
        if opened.size != size:
            raise ValueError(f'Choose a registered reconstruction PNG measuring {size[0]} × {size[1]} pixels.')
        pixels = opened.convert('RGBA')
    if not pixels.getchannel('A').getbbox():
        raise ValueError('The reconstruction is empty.')
    patch = dict(id=uuid.uuid4().hex, image=engine.png(pixels,'reconstructions'), left=layer['left'],
                 top=layer['top'], width=size[0], height=size[1], pixelWidth=size[0], pixelHeight=size[1],
                 effects=[], visible=True)
    layer.setdefault('reconstructions',[]).append(patch)
    engine.validate(doc)
    return doc


def working_copy(engine, doc, layer_id):
    source = engine.workspace_split_target(doc,layer_id)
    with Image.open(engine.path(source['image'])) as opened:
        pixels = opened.convert('RGBA')
    piece = engine.build_workspace_piece(doc,source,source['name'],pixels,(0,0,*pixels.size),source['layerOutline'],1)
    piece['visible'] = True
    steps = ensure_recipe(doc)
    engine.replace_workspace_layer(doc,source,[piece])
    engine.validate(doc)
    steps.append(dict(operation='workingCopy',target=target(source),outputs=[target(piece)]))
    return doc


def find_recipe_mask(engine, doc, layer_id, prompt):
    source = engine.workspace_split_target(doc,layer_id)
    width,height = source['width'],source['height']
    options = dict(image=source['image'],layerName=source['name'],prompt=prompt,
                   resolution=doc.get('samResolution',1008),threshold=doc.get('threshold',.25))
    def find(x,y,w,h):
        found = engine.sam_crop_preview(dict(options,x=x,y=y,w=w,h=h))
        if not found.get('rawMask'):
            raise ValueError(f'SAM 3 could not locate “{prompt}” in {source["name"]}.')
        return found
    rough = find(0,0,width,height)
    with Image.open(engine.path(rough['rawMask'])) as mask:
        bounds = mask.getbbox()
    if not bounds:
        raise ValueError('SAM 3 returned an empty mask.')
    x,y,r,b = bounds
    box = (max(0,x-32), max(0,y-32), min(width,r+32), min(height,b+32))
    x,y,r,b = box
    final = find(x,y,r-x,b-y) if box!=(0,0,width,height) else rough
    with Image.open(engine.path(final['rawMask'])) as mask:
        saved = pack_mask(source,mask,(x,y))
    if not saved:
        raise ValueError('The native crop contains no selected pixels.')
    with Image.open(engine.path(source['image'])) as art, Image.open(engine.path(final['image'])) as overlay:
        preview = Image.alpha_composite(art.crop(box).convert('RGBA'),overlay.convert('RGBA'))
    return dict(mask=saved,preview=engine.png(preview,'previews'))


def replay_split(engine, doc, options):
    source = engine.workspace_split_target(doc, options['layerId'])
    entries = []
    for spec in options['masks']:
        if spec.get('saved'):
            path, bounds = registered_mask(engine, source, spec['saved'])
            mask, region = engine.read_workspace_mask(doc, source, path, spec['name'], 'auto', bounds)
        elif spec.get('regionId'):
            region = next(r for r in doc['sourceRegions'] if r['layerId'] == source['id'] and
                          r['id'] == spec['regionId'] and not r.get('deleted') and not r.get('isAlpha'))
            mask = rasterize_coverage(region,(source['width'],source['height']))
        else:
            mask, region = engine.read_workspace_mask(doc, source, spec['path'], spec['name'], 'auto', spec.get('bounds'))
        entries.append(dict(ownershipMask=engine.png(mask,'masks'), region=region, prompt=spec['name']))
    count = len(ensure_recipe(doc))
    engine.split_workspace_pixels(doc, source, entries, {})
    steps = doc['recipeSteps']
    if len(steps) != count+1 or bool(steps[-1].get('remainderId')) != options['hasRemainder'] or (
            len(steps[-1]['outputs']) != len(entries)+int(options['hasRemainder'])):
        raise ValueError('Choose masks that produce every named piece in this split.')
    if options.get('recordNativeMasks'):
        named = [p for p in steps[-1]['outputs'] if p['id'] != steps[-1].get('remainderId')]
        for output,entry in zip(named,entries):
            with Image.open(engine.path(entry['ownershipMask'])) as mask:
                output['mask'] = pack_mask(source,mask,(0,0))
    return doc


def target(row, kind='layer', name=None, owner_id=None):
    ref = dict(id=row['id'], name=name or row['name'], kind=kind)
    if owner_id:
        ref['ownerId'] = owner_id
    return ref


def division(source, pieces, remainder_name, *, branch=None, island_area_percent=5,
             min_loop_area=16, split_remainder=False):
    return dict(operation='divide', target=target(source), outputs=[target(p) for p in pieces],
                firstName=pieces[0]['name'], remainderName=remainder_name, branchId=branch,
                islandAreaPercent=island_area_percent, minLoopArea=min_loop_area, splitRemainder=split_remainder)


def piece_mask(source, piece):
    mask = rasterize_coverage(piece['vectorOwnership'], (piece['width'],piece['height']))
    return pack_mask(source, mask, (piece['left']-source['left'],piece['top']-source['top']))


def split(source, pieces, remainder_id):
    outputs = [target(p) for p in pieces]
    for ref, piece in zip(outputs,pieces):
        if ref['id'] != remainder_id:
            ref['mask'] = piece_mask(source, piece)
    return dict(operation='split', target=target(source), outputs=outputs, remainderId=remainder_id)


def merge(parts, output, islands=True):
    return dict(operation='mergeIslands' if islands else 'mergeDown', target=target(parts[0]),
                inputs=[target(p) for p in parts], outputs=[target(output)])


def record_effect(steps, owner, effect, index, patch=None):
    effect.setdefault('id',uuid.uuid4().hex)
    portable = {k:deepcopy(v) for k,v in effect.items() if k != 'shape'}
    step = dict(operation='add', target=owner, effect=portable, index=index)
    if patch and effect.get('shape'):
        mask = rasterize_coverage(effect['shape'],(patch['width'],patch['height']))
        step['mask'] = pack_mask(patch,mask,(0,0))
    steps.append(step)


def patch_target(layer,patch):
    index = layer['reconstructions'].index(patch)+1
    return target(patch,'reconstruction',f"{layer['name']} / Reconstruction {index}", layer['id'])


def record_missing_effects(doc, steps):
    keys = set()
    for step in steps:
        if step['operation'] == 'faceExtract':
            patch = next(p for p in step['outputs'] if p.get('role') == 'patch')
            keys.add((patch['id'],step['reconstructionEffectId']))
        if fx := step.get('effect'):
            key = step['target']['id'],fx['id']
            if step['operation']=='remove':
                keys.discard(key)
            else:
                keys.add(key)
    def collect(ref, stack, patch=None):
        for i, effect in enumerate(stack):
            if (ref['id'],effect.get('id')) not in keys:
                record_effect(steps,ref,effect,i,patch)
                steps[-1]['recovered'] = True
    for layer in doc['layers']:
        collect(target(layer,'group' if layer['kind']=='group' else 'layer'), layer.get('effects',[]))
        for patch in layer.get('reconstructions',[]):
            collect(patch_target(layer,patch),patch.get('effects',[]),patch)
    for folder in doc.get('layerFolders',[]):
        collect(target(folder,'folder'),folder.get('effects',[]))


def extraction(owner,patch,source,piece,mask):
    return dict(operation='extract',target=patch_target(owner,patch),outputs=[target(piece)],
                sourceEffectId=source['effectId'],useEffectMask=source.get('useEffectMask',False),mask=mask)


def ensure_recipe(doc):
    if doc.get('recipeSteps') is not None:
        record_missing_effects(doc,doc['recipeSteps'])
        return doc['recipeSteps']
    steps = doc['recipeSteps'] = []
    # Older files retain dependency IDs and ownership, but no cross-branch timeline.
    by_parent = defaultdict(list)
    for layer in doc['layers']:
        if layer.get('vectorOwnership') and not layer.get('mergeInputs'):
            by_parent[layer.get('vectorParentId')].append(layer)
    layers = {l['id']:l for l in doc['layers']}
    folders = {f['id']:f for f in doc.get('layerFolders',[])}
    for source in doc['layers']:
        if not source.get('isLatent'):
            continue
        branches = defaultdict(list)
        siblings = by_parent[source['id']]
        member_folders = {p.get('folderId') for p in siblings}
        for piece in siblings:
            branch = piece.get('folderId')
            # Separated islands can have been organized in a subfolder of the
            # original Divide branch. Their vector parent still owns the split.
            parent = (folders.get(branch) or {}).get('parentFolderId')
            while parent:
                if parent in member_folders:
                    branch = parent
                parent = (folders.get(parent) or {}).get('parentFolderId')
            branches[branch].append(piece)
        for folder, pieces in branches.items():
            if len(pieces) < 2:
                continue
            if folder and all(p.get('vectorOwnershipReference') for p in pieces):
                # Directional island names can be edited. The original base label
                # is only certain for a two-output Divide.
                bases = {re.sub(r'(_(?:up|down|left|right))+$','',p['name']) for p in pieces[1:]}
                if len(pieces) == 2 or len(bases)==1:
                    name = pieces[1]['name'] if len(pieces)==2 else bases.pop()
                    step = division(source, pieces, name, branch=folder, split_remainder=len(pieces)>2)
                    step['mask'] = piece_mask(source, pieces[0])
                    steps.append(step)
                    continue
            remainder = next((p['id'] for p in pieces if p['name'] == source['name']+' - remainder'), None)
            steps.append(split(source, pieces, remainder))
    for layer in layers.values():
        if inputs := layer.get('mergeInputs'):
            steps.append(merge([layers[key] for key in inputs],layer))
    record_missing_effects(doc,steps)
    for piece in layers.values():
        if source := piece.get('reconstructionSource'):
            owner = layers[source['layerId']]
            patch = next(p for p in owner['reconstructions'] if p['id']==source['attachmentId'])
            steps.append(extraction(owner,patch,source,piece,piece_mask(patch,piece)))
    # Stacking order is editable. Put producers before consumers even after a reorder.
    pending = steps[:]
    steps.clear()
    waiting = {p['id'] for s in pending for p in s.get('outputs',[])}
    waiting.update(s['effect']['id'] for s in pending if s['operation']=='add')
    while pending:
        ready = next((s for s in pending if s['target'].get('ownerId') not in waiting and
                      s.get('sourceEffectId') not in waiting and all(t['id'] not in waiting
                      for t in s.get('inputs',[s['target']]))), None)
        if ready is None:
            raise ValueError('Circular recipe dependencies in saved layers.')
        steps.append(ready)
        waiting.difference_update(p['id'] for p in ready.get('outputs',[]))
        if ready['operation']=='add':
            waiting.discard(ready['effect']['id'])
        pending.remove(ready)
    for step in steps:
        step['recovered'] = True
    return steps
