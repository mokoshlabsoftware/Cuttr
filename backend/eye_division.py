"""Divide registered native eye evidence into paired, editable paint layers."""
from pathlib import Path
from base64 import b64encode, b64decode
from io import BytesIO

import numpy as np
from PIL import Image, PngImagePlugin
from scipy.ndimage import distance_transform_edt, label


# Red-channel codes are also the back-to-front drawing order.
PARTS = {32: 'sclera', 64: 'retina', 96: 'pupil', 128: 'glint',
         160: 'eyelash_down', 192: 'eyelash_up'}
HEAD_NO_EYES = 'head no eyes'

def command_reference():
    import json
    pages = json.loads((Path(__file__).resolve().parents[1] / 'docs/command-wiki.json').read_text(encoding='utf-8'))
    return '\n\n'.join(page['title']+'\n'+'\n'.join(f'{name} — {description}'
                        for name, description in page['commands']) for page in pages if page['commands'])


def replay_eye_map(engine, source, spec):
    with Image.open(BytesIO(b64decode(spec['png'], validate=True)), formats=['PNG']) as opened:
        if opened.mode != 'RGB' or not all(0 < spec[k] <= 30000 for k in ('sourceWidth', 'sourceHeight')):
            raise ValueError('Invalid registered eye map in the recipe.')
        sx, sy = source['width']/spec['sourceWidth'], source['height']/spec['sourceHeight']
        x, y = spec['left'], spec['top']
        w, h = round((x+opened.width)*sx)-round(x*sx), round((y+opened.height)*sy)-round(y*sy)
        if not (0 < w <= 30000 and 0 < h <= 30000):
            raise ValueError('The eye map does not fit this target.')
        pixels = opened.resize((w,h), Image.Resampling.NEAREST)
    meta = PngImagePlugin.PngInfo()
    meta.add_text('cuttr.eye.origin', f"{source['left']+round(x*sx)},{source['top']+round(y*sy)}")
    path = engine.path(engine.png(pixels, 'masks'))
    pixels.save(path, pnginfo=meta)
    return path


def divide_eyes(engine, doc, layer_id, map_path, *, split_remainder=True, require_eyelids=False):
    source = engine.workspace_split_target(doc, layer_id)
    if source.get('isLatent'):
        raise ValueError('Select the active face or head layer.')
    with Image.open(Path(map_path), formats=['PNG']) as opened:
        if opened.mode != 'RGB' or max(opened.size) > 30000:
            raise ValueError('Choose an RGB eye map at native resolution.')
        if owner := opened.info.get('cuttr.eye.layer'):
            if owner != layer_id:
                raise ValueError('This eye map belongs to a different layer.')
        if 'cuttr.eye.origin' in opened.info:
            left, top = map(int, opened.info['cuttr.eye.origin'].split(','))
        elif opened.size == (source['width'], source['height']):
            left, top = source['left'], source['top']
        elif opened.size == (doc['width'], doc['height']):
            left, top = 0, 0
        else:
            raise ValueError('Provide the canvas origin of the native crop in cuttr.eye.origin.')
        box = opened.getbbox()
        if not box:
            raise ValueError('The eye map is empty.')
        bounds = (left + box[0], top + box[1], left + box[2], top + box[3])
        codes, aperture, iris = map(np.asarray, opened.crop(box).split())
    present = set(np.unique(codes)) - {0}
    parts_by_code = dict(PARTS)
    if require_eyelids or present.intersection((208, 224)):
        parts_by_code.update({208: 'eyelid_down', 224: 'eyelid_up'})
    if present != set(parts_by_code):
        raise ValueError('Include all eye paint labels. New eye maps need lower and upper eyelid skin (208 and 224).')
    if any(not np.isin(channel, (0, 255)).all() for channel in (aperture, iris)):
        raise ValueError('Use binary sclera and iris fill shape channels.')
    if ((codes == 32) & (aperture == 0)).any() or (np.isin(codes, (64, 96)) & (iris == 0)).any():
        raise ValueError('Each fill shape must include its visible paint.')
    with Image.open(engine.path(source['image'])) as opened:
        x, y = bounds[0] - source['left'], bounds[1] - source['top']
        alpha = opened.getchannel('A').crop((x, y, x + codes.shape[1], y + codes.shape[0]))
    connected = np.ones((3, 3), dtype=bool)
    openings, count = label(aperture, connected)
    if count != 2:
        raise ValueError('Draw two separate, continuous eye openings in the green channel.')
    left_opening, right_opening = sorted((1, 2), key=lambda i: np.nonzero(openings == i)[1].mean())
    # Assign loose lash strokes and glints by proximity to the actual openings.
    # A vertical line between eye centers would cut through long or tilted eyes.
    nearest = distance_transform_edt(openings == 0, return_distances=False, return_indices=True)
    sides = openings[tuple(nearest)]
    disks, count = label(iris, connected)
    if count != 2:
        raise ValueError('Draw two separate, continuous iris silhouettes in the blue channel.')
    visible = np.asarray(alpha) > 0
    irises = {}
    for side in (left_opening, right_opening):
        on_eye = (sides == side) & visible
        if not set(parts_by_code).issubset(np.unique(codes[on_eye])):
            raise ValueError('Every eye part must intersect visible paint on each eye.')
        disk_ids = np.unique(disks[(codes == 64) & on_eye])
        if len(disk_ids) != 1 or disk_ids[0] in irises.values():
            raise ValueError('Register one complete iris silhouette to the visible iris of each eye.')
        irises[side] = disk_ids[0]

    def mask_file(pixels):
        return engine.path(engine.png(Image.fromarray(pixels), 'masks'))

    counts = []
    from layer_recipe import ensure_recipe, target
    steps = ensure_recipe(doc)
    start = len(steps)
    divided = engine.divide_workspace_layer(doc, layer_id, 'Eyes', HEAD_NO_EYES,
        filename=mask_file(codes > 0), bounds=bounds,
        island_area_percent=.005 if 224 in parts_by_code else 0, min_loop_area=0,
        split_remainder=split_remainder, island_counts=counts)
    branch_id = doc['recipeSteps'][-1]['branchId']
    eyes = divided[0]
    def painted_area(piece):
        with Image.open(engine.path(piece['image'])) as opened:
            return sum(opened.getchannel('A').histogram()[128:])
    divided[1:] = sorted(divided[1:],key=painted_area,reverse=True)
    for remainder in divided[1:]:
        remainder['eyeSourceId'] = eyes['id']
    # Divide places the retained face above both inferred irises. Organize the
    # face and eyes without changing that placement.
    head_folder = engine.create_workspace_folder(doc, HEAD_NO_EYES,
        [p['id'] for p in divided[1:] if not p.get('parentId')], branch_id)
    eye_sources = engine.divide_workspace_layer(doc, eyes['id'], 'Eye left source', 'Eye right source',
        filename=mask_file((codes > 0) & (sides == left_opening)), bounds=bounds,
        island_area_percent=0, min_loop_area=0, split_remainder=False)
    folders, parts = {}, {}
    outputs = [target(eyes) | dict(role='eyes'), target(head_folder,'folder') | dict(role='headFolder')]
    outputs.extend(target(p) | dict(role=f'head:{i}') for i,p in enumerate(divided[1:]))
    for folder_name, side, owner in zip(('EYE_L', 'EYE_R'), (left_opening, right_opening), eye_sources):
        entries = []
        for code, name in parts_by_code.items():
            path = mask_file((codes == code) & (sides == side))
            mask, shape = engine.read_workspace_mask(doc, owner, path, name, 'auto', bounds)
            entries.append(dict(prompt=name, ownershipMask=engine.png(mask, 'masks'), region=shape))
        engine.split_workspace_pixels(doc, owner, entries, {})
        pieces = {p['name']: p['id'] for p in doc['layers'] if p.get('vectorParentId') == owner['id']}
        if set(pieces) != set(parts_by_code.values()):
            raise ValueError('The registered map did not produce every requested eye layer.')
        folder = engine.create_workspace_folder(doc, folder_name,
            list(pieces.values()) if not owner.get('parentId') else [], owner.get('folderId') or branch_id)
        folders[folder_name] = folder['id']
        parts[folder_name] = pieces
        outputs.extend([target(owner) | dict(role=folder_name+'.source'),
                        target(folder,'folder') | dict(role=folder_name)])
        outputs.extend(dict(id=key,name=name,kind='layer',role=folder_name+'.'+name) for name,key in pieces.items())
        for name, silhouette in [('sclera', openings == side), ('retina', disks == irises[side])]:
            layer = engine.workspace_split_target(doc, pieces[name])
            layer['fillerSettings'] = {'sampleInterior': True, 'donorInset': 3, 'crossBlur': 18}
            engine.set_workspace_filler(doc, layer['id'], filename=mask_file(silhouette), bounds=bounds,
                                        curve_tolerance=.45, full_silhouette=True)
    stream = BytesIO()
    Image.fromarray(np.dstack((codes,aperture,iris))).save(stream, 'PNG')
    packed = dict(png=b64encode(stream.getvalue()).decode('ascii'), left=x, top=y,
                  sourceWidth=source['width'], sourceHeight=source['height'])
    steps[start:] = [dict(operation='eyeDivision',target=target(source),outputs=outputs,
                          mask=packed,splitRemainder=split_remainder,branchId=branch_id)]
    return dict(eyes=eyes['id'], parts=parts, folders=folders,
                remainder=[p['id'] for p in divided[1:]], remainderIslandCount=counts[1])
