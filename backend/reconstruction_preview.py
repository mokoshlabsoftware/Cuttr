"""Cached, registered low-resolution preview of one editable reconstruction."""
import base64
import io
from PIL import Image, ImageChops
from layer_effects import apply_effects, correct_reconstruction
from layer_paint import paint_over, read_paint
from reconstruction import patch_image


def prepare(engine, doc, options):
    layer = next(l for l in doc['layers'] if l['id']==options['layerId'])
    patch = next(p for p in layer['reconstructions'] if p['id']==options['patchId'])
    fx = next(f for f in patch['effects'] if f['id']==options['effectId'])
    base, _ = engine.render_workspace_piece(doc, layer, stages=True)
    clip = base.getchannel('A')
    index = layer['reconstructions'].index(patch)
    over = Image.new('RGBA', base.size)
    for target, attachments in ((base,layer['reconstructions'][:index]),(over,layer['reconstructions'][index+1:])):
        for image, position in engine.reconstruction_patches(dict(layer,reconstructions=attachments),clip):
            target.alpha_composite(image,position)
    paint_over(engine, layer, over)
    retouch = Image.new('RGBA',base.size) if patch.get('paint') else None
    if retouch is not None:
        retouch.alpha_composite(*read_paint(engine,patch,layer))
    scale = min(1.,384/max(base.size),384/max(patch['width'],patch['height']))
    def dims(size):
        return tuple(max(1, round(n*scale)) for n in size)
    size = patch['width'],patch['height']
    pos = patch['left']-layer['left'],patch['top']-layer['top']
    with Image.open(engine.path(patch['image'])) as opened:
        source = opened.convert('RGBA').resize(dims(size),Image.Resampling.LANCZOS)
    at = patch['effects'].index(fx)
    source = apply_effects(source,patch['effects'][:at])
    mask = engine.workspace_curve_mask(fx['shape'],(0,0),(0,0,*size)).resize(source.size,Image.Resampling.LANCZOS)
    old_clip = clip.crop((*pos,pos[0]+size[0],pos[1]+size[1])).resize(source.size,Image.Resampling.LANCZOS)
    engine.reconstruction_preview = (options['key'], base.resize(dims(base.size),Image.Resampling.LANCZOS),
        over.resize(dims(over.size),Image.Resampling.LANCZOS),source,mask,old_clip,tuple(round(n*scale) for n in pos),
        scale,patch['effects'][at+1:],retouch.resize(dims(base.size),Image.Resampling.LANCZOS) if retouch is not None else None,fx.get('legacyBaked') and not fx['shape'].get('edited'))
    return True


def render(engine, options, check):
    key,base,over,source,mask,clip,pos,scale,following,retouch,legacy = engine.reconstruction_preview
    if key != options['key']:
        raise ValueError('Reconstruction preview was replaced.')
    settings = options['settings']
    out = base.copy()
    if options['patchVisible']:
        patch = source
        if options['effectVisible']:
            patch = correct_reconstruction(source,settings,scale,check)
            if legacy and not (settings['outlinePx'] or settings['featherPx']):
                patch=patch.copy()
                patch.putalpha(ImageChops.darker(patch.getchannel('A'),clip))
            else:
                patch = patch_image(patch,mask,round(scale*settings['outlinePx']),round(scale*settings['featherPx']))
        check()
        out.alpha_composite(apply_effects(patch,following),pos)
        if retouch is not None:
            out.alpha_composite(retouch)
    out.alpha_composite(over)
    check()
    stream=io.BytesIO()
    out.save(stream,format='PNG',compress_level=1)
    return base64.b64encode(stream.getvalue()).decode('ascii')
