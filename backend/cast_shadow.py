"""Separate painted cast shadows into straight-alpha overlays and unshaded receivers."""
import numpy as np
from PIL import Image
from scipy import ndimage


def shadow_paint(settings):
    lit, shade = (np.array(settings[key], dtype=np.float32) for key in ('litRgb', 'shadeRgb'))
    if (lit.shape != (3,) or shade.shape != (3,) or not np.all(np.isfinite([lit, shade]))
            or np.any(lit < 0) or np.any(lit > 255) or np.any(shade < 0) or np.any(shade > lit)
            or np.max(lit - shade) < 3):
        raise ValueError('Sample a lit color and a darker shadow on the same material.')
    difference = lit - shade
    opacity = float(np.max(difference / np.maximum(lit, 1)))
    if opacity >= .99:
        raise ValueError('Choose a shadow sample with recoverable underlying color.')
    tint = np.rint(lit - difference / opacity).clip(0, 255).astype(np.uint8)
    return lit, difference, opacity, tint


def darkness(rgb, lit, difference):
    return np.einsum('ijk,k->ij', lit - rgb, difference) / np.dot(difference, difference)


def refine_shadow_evidence(image, guide, caster, settings, radius):
    lit, difference, _, _ = shadow_paint(settings)
    rgba = np.asarray(image)
    rgb = rgba[:, :, :3].astype(np.float32)
    strength = darkness(rgb, lit, difference)
    error = np.max(np.abs(rgb - (lit - strength[:, :, None] * difference)), axis=2)
    near = ndimage.distance_transform_edt(~guide) <= radius
    nearby_hair = ndimage.distance_transform_edt(caster < 128) <= radius
    match = (near & nearby_hair & (caster < 128) & (rgba[:, :, 3] > 127)
             & (strength > .07) & (strength < 1.45) & (error < 16))
    labels, _ = ndimage.label(match, structure=np.ones((3, 3)))
    counts = np.bincount(labels.ravel())
    keep = counts >= 5
    keep[0] = False
    return Image.fromarray(keep[labels].astype(np.uint8) * 255)


def measured_alpha(image, reference, settings):
    lit, difference, opacity, tint = shadow_paint(settings)
    rgb = np.asarray(image)[:, :, :3].astype(np.float32)
    strength = darkness(rgb, lit, difference).clip(0, 1)
    return np.rint(reference * (strength * opacity)).astype(np.uint8), opacity, tint


def remove_shadow(image, reference, settings):
    alpha, _, tint = measured_alpha(image, reference, settings)
    rgba = np.array(image)
    edited = alpha > 0
    a = alpha[edited, None] / np.float32(255)
    rgba[edited, :3] = np.rint((rgba[edited, :3] - tint * a) / (1 - a)).clip(0, 255)
    return Image.fromarray(rgba)
