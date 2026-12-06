"""Separate reviewed native mouth paint using a registered, lossless label map."""
from pathlib import Path

import numpy as np
from PIL import Image

from multi_division import divide_model


PARTS = {32: 'Upper lip', 64: 'Lower lip', 96: 'Upper teeth', 128: 'Lower teeth',
         160: 'Tongue', 192: 'Upper gums', 208: 'Lower gums', 224: 'Mouth interior'}


def divide_mouth(engine, doc, owner, spec):
    source = engine.workspace_split_target(doc, owner)
    if source.get('isLatent'):
        raise ValueError('Select the editable mouth layer.')
    with Image.open(Path(spec['path']), formats=['PNG']) as opened:
        if opened.mode != 'L':
            raise ValueError('Choose an 8-bit grayscale mouth map with the documented part labels.')
        labels = opened.copy()
    bounds = spec.get('bounds')
    if bounds is None:
        if labels.size == (source['width'], source['height']):
            x, y = source['left'], source['top']
        elif labels.size == (doc['width'], doc['height']):
            x, y = 0, 0
        else:
            raise ValueError('Supply document bounds for a cropped mouth map.')
        bounds = (x, y, x + labels.width, y + labels.height)
    x, y, right, bottom = bounds
    if (right-x, bottom-y) != labels.size:
        raise ValueError('Mouth map bounds must match its native PNG dimensions.')
    if any(count and code != 0 and code not in PARTS for code,count in enumerate(labels.histogram())):
        raise ValueError('The mouth map contains unknown labels. Use flat grayscale values without antialiasing.')
    # Clip before tracing: a canvas-sized map may include other artwork.
    local = labels.crop((source['left']-x, source['top']-y,
                         source['left']-x+source['width'], source['top']-y+source['height']))
    with Image.open(engine.path(source['image'])) as opened:
        visible = np.asarray(opened.getchannel('A')) > 0
    values = np.asarray(local)
    masks = []
    for value, name in PARTS.items():
        coverage = (values == value) & visible
        if not coverage.any():
            continue
        mask = Image.fromarray(coverage).convert('L')
        l,t,r,b = mask.getbbox()
        masks.append(dict(name=name,path=engine.path(engine.png(mask.crop((l,t,r,b)),'masks')),
                          bounds=(source['left']+l,source['top']+t,source['left']+r,source['top']+b)))
    if len(masks) < 2:
        raise ValueError('Mark at least two visible mouth parts on the selected layer.')
    pieces,_ = divide_model(engine,doc,owner,masks,'Surrounding mouth skin',min_loop_area=0)
    return dict(parts={p['name']:p['id'] for p in pieces},folder=doc['recipeSteps'][-1]['branchId'])
