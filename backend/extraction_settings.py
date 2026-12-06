"""Common defaults for new cuts. Saved layers and recipes carry their own values."""
import json
import os
from pathlib import Path

from joint_cushions import DEFAULT_ALPHA_BLUR


PIXEL_SETTINGS = {
    'outlineExpansionPx': (3.5, 0, 64),
    'alphaMagnetPx': (15, 0, 64),
    'jointBlurPx': (DEFAULT_ALPHA_BLUR, 0, 128),
    'jointScalePercent': (90, 1, 100),
    'samplingRadius': (21, 1, 128),
    'donorInset': (9, 0, 64),
    'distanceBlur': (20, 0, 300),
    'crossBlur': (0, 0, 128),
}


def common_settings():
    defaults = {k: spec[0] for k, spec in PIXEL_SETTINGS.items()}
    defaults['sampleInterior'] = False
    root = os.environ.get('LOCALAPPDATA')
    if not root:
        return defaults
    try:
        data = json.loads((Path(root) / 'Cuttr/common-settings.json').read_text(encoding='utf-8-sig'))
    except (OSError, ValueError):
        return defaults
    if not isinstance(data, dict) or data.get('version') != 1:
        return defaults
    for key, (_, low, high) in PIXEL_SETTINGS.items():
        value = data.get(key)
        types = (int,float) if key == 'outlineExpansionPx' else (int,)
        if type(value) not in types or not low <= value <= high:
            return defaults
    if type(data.get('sampleInterior')) is not bool:
        return defaults
    return {key: data[key] for key in defaults}


def cut_options(*, multi=False, alpha_magnet_px=None, outline_expansion_px=None):
    settings = common_settings()
    options = dict(alpha_magnet_px=settings['alphaMagnetPx'] if alpha_magnet_px is None else alpha_magnet_px,
                   outline_expansion_px=settings['outlineExpansionPx'] if outline_expansion_px is None else outline_expansion_px,
                   fill_settings=fill_defaults(settings))
    if multi:
        options.update(joint_blur_px=settings['jointBlurPx'],joint_scale_percent=settings['jointScalePercent'])
    return options


def recorded_options(step, *, multi=False):
    options = dict(alpha_magnet_px=step.get('alphaMagnetPx',0),outline_expansion_px=step.get('outlineExpansionPx',0),
                   fill_settings=step.get('fillDefaults'))
    if multi:
        options.update(joint_blur_px=step.get('jointBlurPx',DEFAULT_ALPHA_BLUR),joint_scale_percent=step.get('jointScalePercent',90))
    return options


def fill_defaults(settings=None):
    settings = settings or common_settings()
    return dict(sampleAllSides=True, **{key: settings[key] for key in ('sampleInterior', 'samplingRadius', 'donorInset', 'distanceBlur', 'crossBlur')})
