"""Create the deterministic WPF region fixture without model inference."""
import hashlib
from pathlib import Path
import sys
import numpy as np
from PIL import Image, ImageDraw
from psd_tools import PSDImage
from psd_tools.api.layers import PixelLayer
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from worker import Engine

root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(root))
from cuttr_paths import ARTIFACTS
directory = ARTIFACTS / 'regions'
directory.mkdir(parents=True, exist_ok=True)
engine = Engine(directory / 'fixture-assets')
image = Image.new('RGBA', (240, 260))
draw = ImageDraw.Draw(image)
draw.ellipse((30, 10, 209, 189), fill='#f3ae92')
draw.rounded_rectangle((44, 116, 197, 250), 35, fill='#669fc9')
draw.ellipse((65, 66, 95, 93), fill='#31536c')
draw.ellipse((145, 66, 175, 93), fill='#31536c')
draw.arc((98, 90, 142, 129), 0, 180, fill='#90495b', width=4)
draw.ellipse((10, 205, 26, 221), fill='#f3ae92')
psd = PSDImage.new('RGBA', (580, 330))
for name, x in [('Character', 35), ('Alternate', 310)]:
    PixelLayer.frompil(image, psd, name=name, left=x, top=35)
source = directory / 'fixture.psd'; psd.save(source)
doc = engine.import_psd(source)
doc['promptLists'] = [dict(id='parts', name='Character parts', text='face\nleft eye\nright eye', x=20, y=30, expanded=True)]
doc['connections'] = [dict(id='link'+l['id'], promptListId='parts', layerId=l['id']) for l in doc['layers']]
for layer in doc['layers']: layer['cut'] = True
for layer, prompt, key in engine.desired(doc):
    mask = Image.new('L', image.size); draw = ImageDraw.Draw(mask)
    if prompt == 'face': draw.ellipse((25, 5, 215, 195), fill=255)
    else: draw.ellipse((60 if prompt == 'left eye' else 140, 60, 101 if prompt == 'left eye' else 181, 102), fill=255)
    engine.cache[key] = dict(status='Mask ready', rawMask=engine.png(mask, 'masks'), cacheKey=key, confidence=.95,
                             image=None, mask=None, left=0, top=0, width=0, height=0)
engine.load_model = lambda: (_ for _ in ()).throw(AssertionError('Unexpected model inference'))
doc = engine.process(doc)
engine.save(doc, directory / 'fixture.cuttr')
print(directory / 'fixture.cuttr')

# One prompt detecting both eyes, saved before output processing.
doc['promptLists'][0]['text'] = 'eyes'
doc.update(sourceRegions=[], partRegions=[], results=[], outputs=[], hasProcessed=False, outputStale=True)
for layer, prompt, key in engine.desired(doc):
    mask = Image.new('L', image.size); draw = ImageDraw.Draw(mask)
    for x in (60, 140): draw.ellipse((x, 60, x+41, 102), fill=255)
    engine.cache[key] = dict(status='Mask ready', rawMask=engine.png(mask, 'masks'), cacheKey=key, confidence=.95,
                             image=None, mask=None, left=0, top=0, width=0, height=0)
doc['sourceRegions'] = engine.process(doc, regions_only=True)
engine.save(doc, directory / 'source-islands.cuttr')
