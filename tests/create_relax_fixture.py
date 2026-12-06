"""Small offline fixture for the desktop collapse/linked-edit regression."""
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
import numpy as np
from PIL import Image, ImageDraw
from psd_tools import PSDImage
from psd_tools.api.layers import PixelLayer
from worker import Engine
from regions import sample_contour


def create():
    root = Path(__file__).resolve().parents[1] / 'artifacts' / 'shared-space'
    root.mkdir(parents=True, exist_ok=True)
    engine = Engine(root / 'fixture-session')
    alpha = Image.new('L',(256,320));ImageDraw.Draw(alpha).rounded_rectangle((20,20,235,299),32,fill=255)
    pixels = np.zeros((320,256,4),np.uint8)
    y,x = np.indices(pixels.shape[:2]);pixels[:,:,0]=40+x//3;pixels[:,:,1]=90+y//3;pixels[:,:,2]=170;pixels[:,:,3]=alpha
    psd = PSDImage.new('RGBA',(256,320));PixelLayer.frompil(Image.fromarray(pixels),psd,name='Shared boundaries')
    psd.save(root/'fixture.psd')
    doc = engine.import_psd(root/'fixture.psd')
    layer = doc['layers'][0];layer['cut']=True
    doc.update(artifactThreshold=4,minIslandAlpha=0,collapseSharedSpaces=True,collapseMaxMovement=16)
    doc['promptLists']=[dict(id='prompts',name='Fixture',text='Left\nRight\nBase',x=0,y=0,expanded=True)]
    doc['connections']=[dict(id='connection',promptListId='prompts',layerId=layer['id'])]
    support=np.asarray(alpha)>0
    jitter=(y//7%2)*2
    masks={'Left':support & (x<132+jitter) & (y<220),'Right':support & (x>=125-jitter) & (y<220),'Base':support & (y>=213)}
    for source,prompt,key in engine.desired(doc):
        mask=engine.png(Image.fromarray(masks[prompt].astype(np.uint8)*255),'masks')
        engine.cache[key]=dict(status='Ready',confidence=.9,cacheKey=key,image=source['image'],mask=mask,
                               left=source['left'],top=source['top'],width=source['width'],height=source['height'])
    engine.load_model=lambda: (_ for _ in ()).throw(AssertionError('Fixture must not load SAM'))
    result=engine.process(doc,regions_only='editable',region_outline=3)
    engine.save(result,str(root/'fixture.cuttr'))
    for baseline in (True,False):
        canvas=Image.fromarray(pixels).convert('RGB');draw=ImageDraw.Draw(canvas)
        for region in result['sourceRegions']:
            if region.get('isAlpha'):continue
            for contour in region.get('uncollapsedContours',region['contours']) if baseline else region['contours']:
                points=[tuple(np.round(p,5)) for p in sample_contour(contour)]
                if points:draw.line(points+[points[0]],fill='#ff5868',width=1)
        canvas.resize((512,640)).save(root/('before.png' if baseline else 'after.png'))
    print(root/'fixture.cuttr')


if __name__=='__main__':create()
