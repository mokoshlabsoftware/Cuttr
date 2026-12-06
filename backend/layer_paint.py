"""Sparse, document-registered retouch surfaces for layers and reconstruction attachments."""
from PIL import Image, ImageChops


def paint_assets(layer):
    for owner in (layer, *layer.get('reconstructions', [])):
        if paint := owner.get('paint'):
            if (not isinstance(paint, dict) or any(type(paint.get(k)) is not int for k in
                    ('left', 'top', 'width', 'height')) or any(abs(paint[k]) > 300000 for k in ('left','top'))
                    or not all(0 < paint[k] <= 30000 for k in ('width', 'height'))):
                raise ValueError('Invalid paint dimensions.')
            yield paint


def read_paint(engine, owner, layer):
    data = owner['paint']
    with Image.open(engine.path(data['image'])) as opened:
        image = opened.convert('RGBA')
    return image, (data['left'] - layer['left'], data['top'] - layer['top'])


def paint_over(engine, layer, image):
    if layer.get('paint'):
        pixels, offset = read_paint(engine, layer, layer)
        image.alpha_composite(pixels, offset)
    return image


def edit_paint(engine, doc, options):
    engine.validate(doc)
    layer = next(l for l in doc['layers'] if l['id'] == options['layerId'])
    if layer.get('isInitialImage') or layer['kind'] == 'group':
        raise ValueError('Choose an editable artwork layer.')
    target = layer
    if patch_id := options.get('attachmentId'):
        target = next(p for p in layer['reconstructions'] if p['id'] == patch_id)
    op = options['action']
    old = target.get('paint')
    regions = []
    if old:
        regions.append((old['left'],old['top'],old['left']+old['width'],old['top']+old['height']))
    if op in ('brush','erase'):
        with Image.open(engine.path(options['stamp'])) as opened:
            stamp = opened.convert('RGBA')
        x,y = options['x'],options['y']
        regions.append((x,y,x+stamp.width,y+stamp.height))
    elif op == 'move' and old:
        x0,y0,x1,y1 = regions[0]
        dx,dy = options['dx'],options['dy']
        regions.append((x0+dx,y0+dy,x1+dx,y1+dy))
    if not regions:
        return doc
    if layer.get('vectorSource'):
        limit = (0,0,doc['width'],doc['height'])
    else:
        limit = (layer['left'],layer['top'],layer['left']+layer['width'],layer['top']+layer['height'])
    left,top = max(limit[0],min(r[0] for r in regions)),max(limit[1],min(r[1] for r in regions))
    width = min(limit[2],max(r[2] for r in regions))-left
    height = min(limit[3],max(r[3] for r in regions))-top
    if width<=0 or height<=0:
        return doc
    pixels = Image.new('RGBA',(width,height))
    if old:
        fragment,offset = read_paint(engine,target,dict(left=left,top=top))
        pixels.paste(fragment,offset)
    selection = target.get('paintSelection')
    box = (0, 0, width, height)
    if selection:
        x, y = selection['x'] - left, selection['y'] - top
        box = max(0,x), max(0,y), min(width,x+selection['width']), min(height,y+selection['height'])
    if box[2] <= box[0] or box[3] <= box[1]:
        return doc
    if op in ('brush', 'erase'):
        x, y = options['x'] - left, options['y'] - top
        x0,y0 = max(x,box[0]),max(y,box[1])
        x1,y1 = min(x+stamp.width,box[2]),min(y+stamp.height,box[3])
        if x1 <= x0 or y1 <= y0:
            return doc
        stamp = stamp.crop((x0-x,y0-y,x1-x,y1-y))
        if op == 'brush':
            pixels.alpha_composite(stamp, (x0,y0))
        else:
            fragment = pixels.crop((x0,y0,x1,y1))
            fragment.putalpha(ImageChops.multiply(fragment.getchannel('A'),ImageChops.invert(stamp.getchannel('A'))))
            pixels.paste(fragment,(x0,y0))
    elif op in ('move','delete') and selection:
        fragment = pixels.crop(box)
        pixels.paste((0,0,0,0), box)
        if op == 'move':
            dx,dy = options['dx'],options['dy']
            pixels.alpha_composite(fragment,(box[0]+dx,box[1]+dy))
            selection.update(x=selection['x']+dx,y=selection['y']+dy)
        else:
            target.pop('paintSelection',None)
    else:
        raise ValueError('Select painted pixels first.')
    bounds = pixels.getchannel('A').getbbox()
    if bounds:
        cropped = pixels.crop(bounds)
        target['paint'] = dict(image=engine.png(cropped,'paint'),left=left+bounds[0],top=top+bounds[1],
                               width=cropped.width,height=cropped.height)
    else:
        target.pop('paint', None)
    return engine.edit_workspace_effects(doc, layer['id'])
