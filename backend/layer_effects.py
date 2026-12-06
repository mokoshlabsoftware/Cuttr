"""Non-destructive pixel effects, evaluated in list order before the cut mask."""
import math
import ctypes
import json
import sys
from functools import lru_cache
from pathlib import Path
import numpy as np
from PIL import Image
from scipy.ndimage import map_coordinates


RANGES = ('Reds', 'Yellows', 'Greens', 'Cyans', 'Blues', 'Magentas', 'Whites', 'Neutrals', 'Blacks')
NATIVE = {'GradientOverlay','ColorOverlay','Outline','Shadow','InnerLight','OuterLight',
          'BoxBlur','Skew','Perspective','Pinch','LensBlur'}


@lru_cache(maxsize=1)
def native_renderer():
    name = 'cuttr_achimeld_fx.dll' if sys.platform == 'win32' else 'libcuttr_achimeld_fx.so'
    library = ctypes.CDLL(str(Path(__file__).with_name('achimeld_fx') / name))
    fn = library.cuttr_apply_fx
    fn.argtypes = [ctypes.c_void_p, ctypes.c_size_t, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_char_p, ctypes.c_size_t]
    fn.restype = ctypes.c_int
    return fn


def native_stack(image, stack):
    buffer = bytearray(image.tobytes())
    array = (ctypes.c_uint8 * len(buffer)).from_buffer(buffer)
    recipe = json.dumps({'effects': stack}, allow_nan=False).encode()
    if native_renderer()(array, len(buffer), *image.size, recipe, len(recipe)):
        raise ValueError('Unable to render the selected effect. Check its color, gradient stops and blend mode.')
    return Image.frombytes('RGBA', image.size, bytes(buffer))


def validate_effects(effects, *, attachment=False):
    def number(x, low, high):
        return type(x) in (float, int) and math.isfinite(x) and low <= x <= high
    if not isinstance(effects, list) or len(effects) > 64:
        raise ValueError('Invalid pixel effect stack.')
    for effect in effects:
        if not isinstance(effect, dict) or type(effect.get('visible', True)) is not bool:
            raise ValueError('Invalid pixel effect.')
        kind = effect.get('kind')
        if kind in NATIVE:
            valid = number(effect.get('opacity', 1), 0, 1)
        elif kind == 'reconstruction' and attachment:
            validate_effects([dict(effect, kind=k) for k in ('selectiveColor','smartBlur','lattice')])
            dimensions = (2, 3, 4, 5, 7, 9, 13)
            field = effect.get('latticeField', [])
            valid_grid = all(type(effect.get(k, 3)) is int and effect.get(k, 3) in dimensions
                             for k in ('latticeRows', 'latticeColumns'))
            valid_field = isinstance(field, list) and len(field) in (0, 25*25*2) and all(number(v, -1, 1) for v in field)
            valid = valid_grid and valid_field and all(number(effect.get(k, 0), -100, 100) for k in ('brightness','contrast')) and all(type(effect.get(k)) is int and 0 <= effect[k] <= 64 for k in ('outlinePx','featherPx'))
        elif kind == 'selectiveColor':
            corrections = effect.get('corrections', {})
            valid = isinstance(corrections, dict) and all(k in RANGES and isinstance(v, list) and
                len(v) == 4 and all(number(c, -100, 100) for c in v) for k, v in corrections.items())
        elif kind == 'smartBlur':
            valid = type(effect.get('radius')) is int and 0 <= effect['radius'] <= 16 and number(effect.get('threshold'), 0, 255)
        elif kind == 'lattice':
            pts = effect.get('offsets')
            valid = isinstance(pts, list) and len(pts) == 18 and all(number(v, -.24, .24) for v in pts)
        else:
            valid = False
        if not valid:
            raise ValueError('Invalid pixel effect settings.')


def selective_color(image, corrections, check=lambda: None):
    # Achimeld renderer.rs, SelectiveColor: original HSL determines the weight
    # for each range. All CMYK adjustments use the original channel values.
    result = image.copy()
    for top in range(0, image.height, 128):
        check()
        box = (0, top, image.width, min(top + 128, image.height))
        pixels = np.array(image.crop(box))
        rgb = pixels[..., :3].astype('float32') / 255
        r, g, b = rgb.transpose(2, 0, 1)
        lo, hi = rgb.min(axis=2), rgb.max(axis=2)
        span, light = hi-lo, (hi+lo)/2
        sat = span / np.maximum(1e-8, 1-np.abs(2*light-1))
        denom = np.maximum(span, 1e-8)
        hue = np.where(hi == r, (g-b)/denom, np.where(hi == g, (b-r)/denom+2, (r-g)/denom+4)) * 60 % 360
        changed = rgb.copy()
        for key, values in corrections.items():
            if key == 'Whites':
                weight = (2*lo-1).clip(0, 1)
            elif key == 'Blacks':
                weight = (1-2*hi).clip(0, 1)
            elif key == 'Neutrals':
                weight = (1-sat)*(1-np.abs(2*light-1))
            else:
                delta = np.abs(hue-60*RANGES.index(key))
                weight = (1-np.minimum(delta, 360-delta)/60).clip(0, 1)*sat
            cmyk = np.asarray(values, dtype='float32') / 100
            changed -= weight[..., None]*(rgb*cmyk[:3]+cmyk[3])
        pixels[..., :3] = np.floor(changed.clip(0, 1)*255+.5)
        result.paste(Image.fromarray(pixels), box[:2])
    return result


def smart_blur(image, radius, threshold, check=lambda: None):
    # Edge-aware bilateral blur. A sparse disc for larger radii keeps the
    # per-pixel cost bounded. Alpha weights exclude transparent RGB.
    if not radius or not threshold:
        return image
    step = max(1, (radius+3)//4)
    offsets = [(x,y) for y in range(-radius,radius+1,step) for x in range(-radius,radius+1,step)
               if 0 < x*x+y*y <= radius*radius]
    result = image.copy()
    for top in range(0, image.height, 96):
        check()
        height = min(96, image.height-top)
        data = np.asarray(image.crop((-radius, top-radius, image.width+radius, top+height+radius)), dtype='float32')
        center = data[radius:radius+height, radius:radius+image.width]
        rgb = center[..., :3]
        sums = rgb.copy()
        weights = np.ones(center.shape[:2], dtype='float32')
        for dx, dy in offsets:
            check()
            neighbor = data[radius+dy:radius+dy+height, radius+dx:radius+dx+image.width]
            diff = np.max(np.abs(rgb-neighbor[..., :3]), axis=2)
            weight = np.exp(-2*(dx*dx+dy*dy)/radius**2 - .5*(diff/threshold)**2)*neighbor[..., 3]/255
            sums += weight[..., None]*neighbor[..., :3]
            weights += weight
        out = center.astype('uint8')
        out[..., :3] = np.rint(sums/weights[..., None])
        result.paste(Image.fromarray(out), (0,top))
    return result


def sample_lattice_field(field, u, v):
    """Bilinear displacement and its derivatives in the registered unit frame."""
    last = field.shape[0] - 1
    x, y = u.clip(0, 1)*last, v.clip(0, 1)*last
    i, j = np.minimum(x.astype(int), last-1), np.minimum(y.astype(int), last-1)
    tx, ty = (x-i)[..., None], (y-j)[..., None]
    a, b = field[j,i], field[j,i+1]
    c, d = field[j+1,i], field[j+1,i+1]
    top, bottom = a+(b-a)*tx, c+(d-c)*tx
    value = top+(bottom-top)*ty
    dx = ((b-a)*(1-ty)+(d-c)*ty)*(last*((u>=0)&(u<=1)))[...,None]
    dy = (bottom-top)*(last*((v>=0)&(v<=1)))[...,None]
    return value, dx, dy


def lattice(image, offsets, check=lambda: None, field=()):
    has_base, has_field = any(offsets), any(field)
    if not (has_base or has_field) or min(image.size) < 2:
        return image
    # Invert the smooth tensor-product quadratic FFD at each output pixel.
    # Interpolate premultiplied RGBA so transparent texels introduce no fringe.
    control = np.asarray(offsets, dtype='float32').reshape(3,3,2)
    if has_field:
        field = np.asarray(field, dtype='float32').reshape(25,25,2)
    src = np.asarray(image.convert('RGBa'))
    result = Image.new('RGBA', image.size)
    for top in range(0, image.height, 96):
        yy, xx = np.mgrid[top:min(top+96,image.height), :image.width].astype('float32')
        x, y = xx/(image.width-1), yy/(image.height-1)
        u, v = x.copy(), y.copy()
        for _ in range(12):
            check()
            if has_field:
                disp, a, b = sample_lattice_field(field, u, v)
            if has_base:
                bu = ((1-u)**2, 2*u*(1-u), u*u)
                bv = ((1-v)**2, 2*v*(1-v), v*v)
                du = (-2*(1-u), 2-4*u, 2*u)
                dv = (-2*(1-v), 2-4*v, 2*v)
                def surface(h, k):
                    return sum((h[i]*k[j])[...,None]*control[j,i] for i in range(3) for j in range(3))
                if has_field:
                    disp += surface(bu,bv); a += surface(du,bv); b += surface(bu,dv)
                else:
                    disp, a, b = surface(bu,bv), surface(du,bv), surface(bu,dv)
            ax, ay = 1+a[...,0], a[...,1]
            bx, by = b[...,0], 1+b[...,1]
            det = ax*by-ay*bx
            safe = np.where(np.abs(det)>.001, det, 1)
            ex, ey = u+disp[...,0]-x, v+disp[...,1]-y
            if max(np.max(np.abs(ex)), np.max(np.abs(ey))) < 1e-6:
                break
            u -= ((by*ex-bx*ey)/safe).clip(-.25,.25)
            v -= ((ax*ey-ay*ex)/safe).clip(-.25,.25)
        pos = [v*(image.height-1), u*(image.width-1)]
        channels = [map_coordinates(src[...,i], pos, order=1, mode='grid-constant') for i in range(4)]
        strip = Image.frombytes('RGBa', (image.width, len(yy)), np.stack(channels,axis=2).tobytes()).convert('RGBA')
        result.paste(strip,(0,top))
    return result


def correct_reconstruction(image, settings, scale=1, check=lambda: None):
    image = lattice(image, settings['offsets'], check, settings.get('latticeField', ()))
    if any(any(values) for values in settings['corrections'].values()):
        image = selective_color(image, settings['corrections'], check)
    brightness,contrast = settings.get('brightness',0),settings.get('contrast',0)
    if brightness or contrast:
        check()
        gain = (100+contrast)/max(1,100-contrast)
        lut = [max(0,min(255,round((x-127.5)*gain+127.5+brightness*2.55))) for x in range(256)]
        image = image.point(lut*3+list(range(256)))
    return smart_blur(image,round(settings['radius']*scale),settings['threshold'],check)


def apply_effects(image, effects, reconstruct=None):
    batch = []
    for effect in effects:
        if not effect.get('visible', True):
            continue
        if effect['kind'] in NATIVE:
            batch.append(effect)
            continue
        if batch:
            image = native_stack(image, batch)
            batch = []
        if effect['kind'] == 'reconstruction':
            if reconstruct is None:
                raise ValueError('A reconstruction effect needs a generated image.')
            image = reconstruct(image, effect)
            continue
        if effect['kind'] == 'selectiveColor' and any(any(v) for v in effect['corrections'].values()):
            image = selective_color(image, effect['corrections'])
        elif effect['kind'] == 'smartBlur':
            image = smart_blur(image, effect['radius'], effect['threshold'])
        elif effect['kind'] == 'lattice':
            image = lattice(image, effect['offsets'])
    return native_stack(image, batch) if batch else image
