"""Transient display frames for one procedural filler render."""
import base64
import io
import time

import numpy as np
from PIL import Image

from reconstruction import fill_buckets, fill_color_buckets


def coarse_fill(pixels, support, radius, blur, cross_blur=0):
    """Solve at quarter width and height, pooling only valid donor evidence."""
    h,w = support.shape
    size = ((w+3)//4,(h+3)//4)
    weights = support * (pixels[:,:,3] / np.float32(255))
    def pool(values):
        return np.asarray(Image.fromarray(values).resize(size,Image.Resampling.BOX))
    counts = pool(weights)
    valid = counts > 0
    small = np.zeros((*counts.shape,4),dtype=np.uint8)
    small[:,:,3] = np.where(valid,np.maximum(1,np.rint(counts*255)),0)
    for channel in range(3):
        sums = pool(weights*pixels[:,:,channel])
        small[:,:,channel] = np.rint(np.divide(sums,counts,out=np.zeros_like(sums),where=valid))
    gaps = ~valid
    if gaps.any():
        for _,y,x,colors in fill_color_buckets(small,valid,gaps,max(1,radius/4),blur,fill_buckets(gaps),
                                                (cross_blur+2)//4):
            small[y,x,:3] = colors
    return np.asarray(Image.fromarray(small[:,:,:3]).resize((w,h),Image.Resampling.BILINEAR))


class FillerPreview:
    def __init__(self, layer, focus, send, compose, nonlocal_effects):
        self.layer = layer
        self.focus = (focus[0]-layer['left'],focus[1]-layer['top']) if focus else None
        self.send = send
        self.compose = compose
        self.nonlocal_effects = nonlocal_effects
        self.batch = []
        self.started = False

    def begin(self, image):
        frame = self.compose(image,(0,0))
        png = io.BytesIO()
        frame.save(png,format='PNG',compress_level=1)
        self.send(dict(left=self.layer['left'],top=self.layer['top'],base=base64.b64encode(png.getvalue()).decode('ascii')))
        self.started = True
        self.last = time.monotonic()

    def enqueue(self, box, image):
        x,y,_,_ = box
        self.batch.append(dict(x=x,y=y,w=image.width,h=image.height,
                               pixels=base64.b64encode(image.tobytes('raw','BGRA')).decode('ascii')))
        if len(self.batch)>=8 or time.monotonic()-self.last>=.025:
            self.flush()

    def tile(self, box, image):
        if not self.nonlocal_effects:
            self.enqueue(box,self.compose(image,box[:2]))

    def flush(self):
        if self.batch:
            self.send(dict(tiles=self.batch))
            self.batch=[]
            self.last=time.monotonic()

    def finish(self, final):
        if self.started and self.nonlocal_effects:
            # Blur and deformation can affect pixels outside the filler. Filter
            # the full image once and publish its correctly sampled output tiles.
            for box in fill_buckets(np.ones((final.height,final.width),dtype=bool),self.focus):
                self.enqueue(box,final.crop(box))
        self.flush()
