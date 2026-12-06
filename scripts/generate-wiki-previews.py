"""Rebuild the embedded extraction tree from the Bed Games Goblin Girl example."""
import json
import sys
import tempfile
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'backend'))
from worker import Engine


def build():
    project = ROOT/'example/fringemain/goblin girl - trunk and fork substrands.cuttr'
    output = ROOT/'src/Cuttr.App/Assets/CommandWiki'
    output.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        engine = Engine(work)
        doc = engine.load(project)
        layers = doc['layers']

        def find(name, parent=None):
            return next(l for l in layers if l['name']==name and
                        (parent is None or l.get('vectorParentId')==parent['id']))

        def node(key, title, caption, layer, children=()):
            with Image.open(engine.path(layer['image'])) as opened:
                pixels = opened.convert('RGBA')
            box = pixels.getchannel('A').getbbox()
            if box is None:
                raise ValueError(f'Empty wiki preview: {title}')
            pixels = pixels.crop(box)
            pixels.thumbnail((480,360),Image.Resampling.LANCZOS)
            pixels.save(output/(key+'.png'),optimize=True)
            return dict(key=key,title=title,caption=caption,children=list(children))

        hair = []
        for i,name in enumerate(('FringeMain','strandA','strandB','strandC','strandD','strandE')):
            key = 'hair-'+str(i)
            trunk = node(key+'-trunk','Main trunk','Follow the continuous line from root to primary tip.',
                         find(name+' trunk'))
            forks = [l for l in layers if l['name'].startswith(name+' branch ')]
            children = [trunk]+[node(key+'-fork-'+str(j),'Side branch '+str(j),
                'This branch detaches across the base of its visible fork.',l)
                for j,l in enumerate(sorted(forks,key=lambda l:l['name']),1)]
            hair.append(node(key,name,'The major lock before subdivision.',find(name),children))
        hair.append(node('base','Fixed hair base','Stationary hair remaining behind the moving locks.',find('hair-generation-5')))
        hair_node = node('hair','Hair','Major locks and their fork subdivisions.',find('Hair'),hair)
        eyes = []
        for side in ('left','right'):
            source = find('Eye '+side+' source')
            parts = [('sclera','Sclera','The complete eye opening behind the iris.'),
                     ('retina','Retina · iris','The complete colored iris behind the lids.'),
                     ('pupil','Pupil','The dark center of this eye.'),('glint','Glint','Reflected light on this eye.'),
                     ('eyelash_down','Lower lashes','Lower strokes, including disconnected marks.'),
                     ('eyelash_up','Upper lashes','Upper lash line and individual spikes.')]
            children = [node(side+'-'+name,title,caption,find(name,source)) for name,title,caption in parts]
            eyes.append(node('eye-'+side,'EYE_'+side[0].upper(),'The image-'+side+' eye.',source,children))
        eye_node = node('eyes','Eyes','Both eyes before six-part division.',find('Eyes'),eyes)
        others = [node(name,name.capitalize(),caption,find(name)) for name,caption in
                  [('ears','Both ears stay together.'),('mouth','The painted mouth.'),('nose','The painted nose.')]]
        eyebrows = []
        for side in ('Left','Right'):
            name = side+' eyebrow'
            eyebrows.append(node('brow-'+side.lower(),name,'Extracted from the registered reconstruction effect.',find(name)))
        _, _, pixels = engine.reconstruction_source(doc,find('Left eyebrow')['reconstructionSource'])
        stage = node('reconstruction','Eyebrow reconstruction','Both brows sample this registered effect.',
                     dict(image=engine.png(pixels,'previews')),eyebrows)
        others.append(node('skin','Retained skin','The face base with its native Fill shape and skin-only reconstruction.',
                           find('head no eyes no mouth no ears')))
        retained = node('retained','head no eyes','The immediate remainder after eye division.',find('head no eyes'),others)
        face = node('face','Face','The reconstructed head before extracting facial details.',find('HeadNew'),[eye_node,retained,stage])
        tree = node('head','Full head','The head before separating its hair and facial features.',find('Head'),[hair_node,face])
        (output/'tree.json').write_text(json.dumps(tree,indent=2,ensure_ascii=False)+'\n',encoding='utf-8')


if __name__ == '__main__':
    build()
