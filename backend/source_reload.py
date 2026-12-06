"""Replace registered artwork and refresh the pixel dependencies of one initial image."""
from PIL import Image, ImageChops


def frame(layer):
    return tuple(layer[k] for k in ('left', 'top', 'width', 'height'))


def asset(layer):
    return layer['image'], frame(layer)


def reload_source(engine, doc, layer_id, filename, resize=False):
    layers = {layer['id']: layer for layer in doc['layers']}
    root = layers.get(layer_id)
    if not doc.get('layerWorkspace') or not root or not root.get('isInitialImage') or root['kind'] == 'group':
        raise ValueError('Select a pixel source in Initial images.')
    size = root['width'], root['height']
    with Image.open(filename, formats=['PNG']) as opened:
        if max(opened.size) > 30000:
            raise ValueError('Images must be at most 30,000 pixels on each side.')
        if opened.size != size and not resize:
            raise ValueError(f'The registered source is {size[0]} × {size[1]} pixels.')
        pixels = opened.convert('RGBA')
    if pixels.size != size:
        pixels = pixels.resize(size, Image.Resampling.LANCZOS)
    root.pop('baseArtOriginal', None)
    return replace_source_pixels(engine, doc, root, pixels)


def replace_source_pixels(engine, doc, root, pixels):
    layer_id = root['id']
    layers = {layer['id']: layer for layer in doc['layers']}
    original = asset(root)
    with Image.open(engine.path(root['image'])) as prior:
        same_alpha = ImageChops.difference(prior.getchannel('A'),pixels.getchannel('A')).getbbox() is None
    replacement = engine.source_layer(pixels,layer_id,root['name'])
    for key in ('image','thumbnail','fingerprint','hasPixels'):
        root[key] = replacement[key]
    if same_alpha and root.get('layerOutline'):
        root['layerOutline']['cacheKey'] = root['fingerprint']
    else:
        root['layerOutline'] = engine.layer_outline(root,doc,image=pixels)

    affected = {layer_id}
    donors = {layer_id: {original: root['image']}}
    # Older cuts sometimes carry only registered backing pixels. Keep their inherited
    # clip semantics, and use the exact asset and frame rather than a display name.
    for layer in layers.values():
        if layer.get('isInitialImage') or layer.get('vectorParentId') or layer.get('reconstructionSource'):
            continue
        backing = layer.get('vectorSource') or layer.get('backing')
        if backing and asset(backing) == original:
            if not layer.get('vectorSource'):
                layer['vectorSource'] = dict(backing)
            affected.add(layer['id'])
            donors[layer['id']] = {original: root['image']}
            for key in ('vectorSource','backing'):
                if layer.get(key) and asset(layer[key]) == original:
                    layer[key]['image'] = root['image']

    engine.render_workspace_dependencies(doc,affected,report_restore=True)

    # Split projects archive donor frames for masked PSD export and future cuts.
    # Rebind these along the same pixel-parent chain, including snapshots of
    # intermediate parents whose rendered asset paths change on project open.
    def refresh(layer):
        key = layer['id']
        if key in donors:
            return donors[key]
        parent = layers.get(layer.get('vectorParentId'))
        inherited = dict(refresh(parent)) if parent else {}
        if inherited and key in affected and not layer.get('reconstructionSource'):
            for field in ('vectorSource','backing'):
                source = layer.get(field)
                if not source:
                    continue
                old = asset(source)
                if old not in inherited and parent:
                    if frame(parent) == frame(source):
                        inherited[old] = parent['image']
                    else:
                        x,y = source['left']-parent['left'], source['top']-parent['top']
                        with Image.open(engine.path(parent['image'])) as im:
                            donor = im.crop((x,y,x+source['width'],y+source['height']))
                        inherited[old] = engine.png(donor,'source')
                if old in inherited:
                    source['image'] = inherited[old]
        donors[key] = inherited
        return inherited

    for key in affected:
        refresh(layers[key])
    engine.validate(doc)
    return doc
