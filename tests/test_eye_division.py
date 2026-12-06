import hashlib
import json
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np
from PIL import Image, PngImagePlugin
from psd_tools import PSDImage

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from eye_division import PARTS
from mask_mcp import command_help, divide_eyes, face_extract
from face_extract import BASE, SKIN_PROMPT
from worker import Engine


class EyeDivisionTest(unittest.TestCase):
    def test_registered_stack_and_fillers_survive_reload(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            engine = Engine(root / 'assets')
            head = engine.source_layer(Image.new('RGBA', (84, 40), 'tan'), 'face', 'Renamed', left=9, top=5)
            doc = dict(version=1, name='Eyes', width=100, height=60, layers=[head],
                       promptLists=[], connections=[], outputs=[], results=[], hasProcessed=False,
                       outputStale=False, threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(doc)
            source = root / 'face.cuttr'
            engine.save(doc, source)
            original = hashlib.sha256(source.read_bytes()).digest()
            pixels = np.zeros((24, 68, 3), dtype=np.uint8)
            for x in (4, 42):
                pixels[6:18, x:x+20, 0] = 32
                pixels[6:18, x+5:x+15, 0] = 64
                pixels[9:15, x+8:x+12, 0] = 96
                pixels[9:11, x+8:x+10, 0] = 128
                pixels[18:20, x+2:x+8, 0] = 160
                pixels[4:6, x:x+21, 0] = 192
                pixels[6:18, x:x+20, 1] = 255
                pixels[3:21, x+5:x+15, 2] = 255
            info = PngImagePlugin.PngInfo()
            info.add_text('cuttr.eye.origin', '14,11')
            info.add_text('cuttr.eye.layer', 'face')
            guide = root / 'eyes.png'
            Image.fromarray(pixels).save(guide, pnginfo=info)
            result = divide_eyes(str(source), work, 'face', str(guide))
            saved = engine.load(result['path'])
            layers = {l['id']: l for l in saved['layers']}
            self.assertTrue(layers['face']['isLatent'])
            self.assertTrue(layers[result['eyes']]['isLatent'])
            self.assertEqual(layers[result['remainder'][0]]['name'],'head no eyes')
            self.assertEqual(set(result['parts']), {'EYE_L', 'EYE_R'})
            for side, offset in [('EYE_L', 0), ('EYE_R', 38)]:
                parts = result['parts'][side]
                self.assertEqual(list(parts), list(PARTS.values()))
                folder = next(f for f in saved['layerFolders'] if f['id'] == result['folders'][side])
                self.assertEqual(folder['name'], side)
                for name, key in parts.items():
                    part = layers[key]
                    self.assertEqual(part['folderId'], folder['id'])
                    self.assertEqual(layers[part['vectorParentId']]['vectorParentId'], result['eyes'])
                    self.assertTrue(part['fillerOutline']['contours'])
                for name, x, y in [('sclera',14,12), ('retina',14,4), ('glint',12,9)]:
                    part = layers[parts[name]]
                    with Image.open(engine.path(part['image'])) as opened:
                        self.assertGreater(opened.getpixel((14+x+offset-part['left'], 11+y-part['top']))[3], 0)
                        self.assertLess(opened.width, 38)
            self.assertEqual(result['remainderIslandCount'], 1)
            export = root / 'eyes.psd'
            engine.export(saved, export)
            groups = {g.name: g for g in PSDImage.open(export).descendants() if g.is_group()}
            for side in ('EYE_L', 'EYE_R'):
                self.assertEqual([layer.name for layer in groups[side]], list(PARTS.values()))
            self.assertEqual(hashlib.sha256(source.read_bytes()).digest(), original)
            feature_masks={}
            for name,box in [('ears',(9,15,14,25)),('mouth',(42,34,52,37)),('nose',(46,20,50,24))]:
                path=root/(name+'.png')
                Image.new('L',(box[2]-box[0],box[3]-box[1]),255).save(path)
                feature_masks[name]=dict(path=str(path),bounds=box)
            full=face_extract(str(source),work,'face',**feature_masks,eye_map_path=str(guide))
            extracted=engine.load(full['path'])
            step=extracted['recipeSteps'][-1]
            self.assertEqual(step['operation'],'faceExtract')
            self.assertEqual(step['eyeStage']['operation'],'eyeDivision')
            self.assertEqual(step['skinPrompt'],SKIN_PROMPT)
            recipe=root/'package.cuttr-recipe.json'
            recipe.write_text(json.dumps(dict(format='cuttr-layer-recipe',version=1,steps=[step])))
            again=face_extract(str(source),work,'face',recipe_path=str(recipe))
            replayed=engine.open_layer_workspace(engine.load(again['path']))
            self.assertEqual(replayed['recipeSteps'][-1]['operation'],'faceExtract')
            by_id={p['id']:p for p in replayed['layers']}
            self.assertEqual(by_id[again['parts']['base']]['name'],BASE)
            for name in ('base','mouth','nose','ears'):
                self.assertEqual(by_id[again['parts'][name]]['folderId'],again['folder'])
            self.assertEqual(again['parts']['fill'],again['parts']['base'])
            self.assertFalse(any(l['name']=='Skin fill' for l in by_id.values()))
            fill=by_id[again['parts']['base']]
            self.assertTrue(fill['fillerOutline']['contours'])
            self.assertEqual(fill['reconstructions'][0]['prompt'],SKIN_PROMPT)
            self.assertEqual(fill['reconstructions'][0]['effects'][0]['id'],again['effect'])
            with Image.open(engine.path(fill['image'])) as ink:
                # The eye and mouth holes are filled. The projecting edge of the ear is clear.
                for x,y in [(26,20),(46,35)]:
                    self.assertGreater(ink.getpixel((x-fill['left'],y-fill['top']))[3],0)
            self.assertEqual(hashlib.sha256(source.read_bytes()).digest(), original)
            pixels[pixels[:,:,0] == 128, 0] = 96
            Image.fromarray(pixels).save(guide, pnginfo=info)
            with self.assertRaisesRegex(ValueError, 'all eye paint labels'):
                divide_eyes(str(source), work, 'face', str(guide))
            self.assertEqual(len(list(root.glob('cuttr-eyes-*.cuttr'))), 1)
            for command in ('attach_fill_shape_reconstruction', 'divide_layer', 'merge_layer_islands', 'divide_eyes'):
                self.assertIn(command, command_help())
