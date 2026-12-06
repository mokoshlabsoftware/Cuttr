"""Reconstruct color across a missing surface from its painted perimeter."""
import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, find_objects, label
from scipy.signal import fftconvolve


def opposed_samples(source, donors, gap, axis):
    """Carry aligned paint bands between opposed borders of the opening."""
    if axis==1:
        source,donors,gap=source.swapaxes(0,1),donors.T,gap.T
    y,x=np.nonzero(gap)
    rows=np.arange(gap.shape[0],dtype=np.int32)[:,None]
    above=np.maximum.accumulate(np.where(donors,rows,-1),axis=0)[y,x]
    below=np.minimum.accumulate(np.where(donors,rows,gap.shape[0])[::-1],axis=0)[::-1][y,x]
    valid=(above>=0)&(below<gap.shape[0])
    y,x,above,below=y[valid],x[valid],above[valid],below[valid]
    span=below-above
    t=((y-above)/span)[:,None]
    colors=source[above,x,:3]*(1-t)+source[below,x,:3]*t
    return (x,y) if axis else (y,x),colors,1/span.astype(float)**2


def surrounding_tiles(pixels, gaps, support, reach=16):
    """Interpolate each connected gap independently, using all nearby donor arcs."""
    groups, _ = label(gaps, np.ones((3,3),bool))
    for index, box in enumerate(find_objects(groups),1):
        area = tuple(slice(max(0,s.start-reach),min(n,s.stop+reach)) for s,n in zip(box,gaps.shape))
        gap = groups[area] == index
        distance = distance_transform_edt(~gap)
        donors = support[area] & ~gaps[area] & (distance <= reach)
        if not donors.any():
            continue
        source = pixels[area]
        # A bounded grid keeps convolution affordable on full-resolution artwork.
        height,width=gap.shape
        factor=max(1,max(height,width)/384)
        size=(max(1,round(width/factor)),max(1,round(height/factor)))
        yy,xx=np.ogrid[1-size[1]:size[1],1-size[0]:size[0]]
        kernel=(1+xx.astype(float)**2+yy.astype(float)**2)**-1.5
        def filter_plane(plane):
            small=Image.fromarray(plane.astype(np.float32)).resize(size,Image.Resampling.BOX)
            filtered=fftconvolve(np.asarray(small),kernel,mode='same')
            return np.asarray(Image.fromarray(filtered.astype(np.float32)).resize((width,height),Image.Resampling.BILINEAR))
        weights=donors * (source[:,:,3]/np.float32(255))
        total=np.maximum(filter_plane(weights),1e-12)
        colors=np.stack([filter_plane(weights*source[:,:,c])/total for c in range(3)],axis=-1)
        bands=np.zeros_like(colors)
        strength=np.zeros_like(total)
        for axis in (0,1):
            coords,rgb,influence=opposed_samples(source,donors,gap,axis)
            bands[coords]+=rgb*influence[:,None]
            strength[coords]+=influence
        opposed=strength>0
        colors[opposed]=.2*colors[opposed]+.8*bands[opposed]/strength[opposed,None]
        yield area[1].start,area[0].start,Image.fromarray(gap).convert('L'),np.rint(colors).clip(0,255).astype(np.uint8)
