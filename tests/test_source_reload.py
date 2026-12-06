import copy
import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image
from psd_tools import PSDImage

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))
from extraction_packages import hair_cut
from mask_mcp import read_source
from source_reload import reload_source
from worker import Engine


class SourceReload(unittest.TestCase):
    def test_base_art_smudge_and_restore_use_registered_pixels_after_reopen(self):
        from base_art import edit_base_art
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root/'assets')
            png = root/'art.png'
            art = Image.new('RGBA',(40,24),(12,23,34,41))
            art.paste('blue',(4,4,36,20))
            art.paste('red',(4,4,16,20))
            art.save(png)
            doc = engine.open_layer_workspace(read_source(engine,str(png)))
            source = doc['layers'][0]
            source.update(left=3,top=2)
            doc.update(width=48,height=30)
            edit_base_art(engine,doc,dict(layerId=source['id'],action='smudge',
                points=[[16,14],[30,14]],diameter=12,opacity=1))
            with Image.open(engine.path(source['image'])) as smudged:
                self.assertGreater(smudged.getpixel((21,12))[0],0)
                self.assertEqual(smudged.getpixel((0,0)),art.getpixel((0,0)))
            engine.save(doc,root/'edited.cuttr')
            doc=engine.load(root/'edited.cuttr')
            source=doc['layers'][0]
            stamp=engine.png(Image.new('RGBA',art.size,'white'),'stamps')
            edit_base_art(engine,doc,dict(layerId=source['id'],action='restore',stamp=stamp,x=3,y=2))
            with Image.open(engine.path(source['image'])) as restored:
                self.assertEqual(restored.tobytes(),art.tobytes())

    def test_root_silhouette_tracks_replacement_alpha(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root/'assets')
            png = root/'art.png'
            Image.new('RGBA',(40,40),'red').save(png)
            doc = engine.open_layer_workspace(read_source(engine,str(png)))
            source = doc['layers'][0]
            old_outline = copy.deepcopy(source['layerOutline']['contours'])
            Image.new('RGBA',(40,40)).save(png)
            reload_source(engine,doc,source['id'],png)
            self.assertFalse(source['hasPixels'])
            self.assertFalse(source['layerOutline']['contours'])
            new_art = Image.new('RGBA',(40,40))
            new_art.paste('blue',(10,10,30,30))
            new_art.save(png)
            reload_source(engine,doc,source['id'],png)
            self.assertTrue(source['hasPixels'])
            self.assertTrue(source['layerOutline']['contours'])
            self.assertNotEqual(source['layerOutline']['contours'],old_outline)
            self.assertEqual(source['layerOutline']['cacheKey'],source['fingerprint'])

    def test_descendants_backings_and_export(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root/'assets')
            old = root/'old.png'
            Image.new('RGBA',(60,32),'red').save(old)
            doc = engine.open_layer_workspace(read_source(engine,str(old)))
            source = doc['layers'][0]
            old_asset = source['image']
            other = engine.import_image(old,'Unrelated source')
            other.update(isInitialImage=True, folderId=source['folderId'])
            doc['layers'].append(other)

            def mask(name, box):
                path = root/(name+'.png')
                l,t,r,b = box
                Image.new('L',(r-l,b-t),255).save(path)
                return dict(path=str(path),bounds=box)

            major, _, _ = hair_cut(engine,doc,source['id'],'Major','Base',mask('major',(0,0,30,32)),None)
            branch, (trunk,), _ = hair_cut(engine,doc,major,'Fork','Trunk',mask('fork',(20,10,30,20)),
                                           mask('joint',(20,10,26,20)))
            def rows(doc):
                return {l['id']:l for l in doc['layers']}
            layers = rows(doc)
            # A legacy direct child may have a registered donor without a parent ID.
            legacy = next(l for l in layers.values() if l['name']=='Base')
            legacy.pop('vectorParentId')
            # The masked PSD writer also reads a registered intermediate backing.
            parent = layers[major]
            layers[branch]['backing'] = {k:parent[k] for k in ('left','top','width','height','image')}
            before = copy.deepcopy(doc)
            project = root/'original.cuttr'
            engine.save(doc,project)
            doc = engine.load(project)
            new = root/'revision.png'
            Image.new('RGBA',(120,64),'blue').save(new)
            with self.assertRaisesRegex(ValueError,'registered source'):
                reload_source(engine,doc,source['id'],new)
            reload_source(engine,doc,source['id'],new,resize=True)
            revised = root/'revised.cuttr'
            engine.save(doc,revised)
            doc = engine.load(revised)
            after = rows(doc)
            self.assertEqual(doc['recipeSteps'],before['recipeSteps'])
            self.assertEqual(after[other['id']]['image'],other['image'])
            self.assertTrue(after[source['id']]['isLatent'])
            self.assertEqual(after[trunk]['fillerOutline']['contours'],layers[trunk]['fillerOutline']['contours'])
            self.assertEqual(after[major]['layerOutline']['contours'],layers[major]['layerOutline']['contours'])
            for key in (major,branch,trunk,legacy['id']):
                with Image.open(engine.path(after[key]['image'])) as ink:
                    self.assertGreater(ink.getchannel('B').getextrema()[1],0)
                    self.assertEqual(ink.getchannel('R').getextrema()[1],0)
            with Image.open(engine.path(after[trunk]['image'])) as ink:
                self.assertEqual(ink.getpixel((22-after[trunk]['left'],15-after[trunk]['top'])),(0,0,255,255))
            with Image.open(engine.path(after[branch]['backing']['image'])) as ink:
                self.assertEqual(ink.getpixel((22,15)),(0,0,255,255))
            with Image.open(engine.path(old_asset)) as ink:
                self.assertEqual(ink.getpixel((22,15)),(255,0,0,255))
            psd = root/'result.psd'
            engine.export(doc,psd)
            fork = next(l for l in PSDImage.open(psd).descendants() if l.name=='Fork')
            self.assertEqual(fork.topil().convert('RGB').getchannel('R').getextrema()[1],0)
