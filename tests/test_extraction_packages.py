import hashlib
import asyncio
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np
from PIL import Image
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT/'backend'))
from layer_recipe import working_copy
from mask_mcp import (edit_fill_shape_primitive, full_hair_extraction, full_head_extraction,
                      list_layer_vertices, move_layer_vertices, read_source)
from reconstruction import reconstruction_effect
from worker import Engine


class ExtractionPackages(unittest.TestCase):
    def test_automatic_remainder_separation(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            art = root/'hair.png'
            Image.new('RGBA',(36,20),'maroon').save(art)
            mask = root/'lock.png'
            Image.new('L',(6,20),255).save(mask)
            lock = dict(mask=dict(path=str(mask),bounds=(12,0,18,20)),remainder_fill=None,forks=[])
            hair = dict(locks=[lock],final_fixed=True,final_forks=[])
            automatic = full_hair_extraction(str(art),directory,'image',hair)['hair']['remainders'][0]
            self.assertEqual((automatic['count'],len(automatic['elements'])),(2,2))
            lock['continue_element'] = 2
            result = full_hair_extraction(str(art),directory,'image',hair)
            retained = result['hair']['remainders'][0]
            self.assertEqual(retained['layer_id'],retained['elements'][1])
            doc = Engine(root/'assets').load(result['path'])
            self.assertCountEqual([l['name'] for l in doc['layers'] if l['id'] in retained['elements']],
                                  ['Hair base_left','Hair base_right'])

    def test_face_reconstruction_belongs_to_each_disconnected_surface(self):
        from face_extract import extract_face
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory)
            art=root/'head.png'
            image=Image.new('RGBA',(72,48))
            image.paste('tan',(1,2,31,46))
            image.paste('brown',(41,2,71,46))
            image.save(art)
            engine=Engine(root/'assets')
            doc=engine.open_layer_workspace(read_source(engine,str(art)))
            mask=root/'feature.png'
            Image.new('L',(4,4),255).save(mask)
            specs=[dict(name=n,path=str(mask),bounds=b) for n,b in [
                ('ears',(1,8,5,12)),('mouth',(15,20,19,24)),('nose',(52,19,56,23))]]
            result=extract_face(engine,doc,'image',specs)
            by_id={l['id']:l for l in doc['layers']}
            for key in ('base','base:1'):
                part=by_id[result['parts'][key]]
                self.assertEqual(len(part['reconstructions']),1)
                self.assertTrue(part['fillerOutline']['contours'])
                self.assertEqual(part['vectorParentId'],'image')
                self.assertLess(part['width'],40)

    def test_full_head_and_native_shapes_survive_reload(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root/'assets')
            art = root/'art.png'
            original = Image.new('RGBA',(84,54),'tan')
            original.paste('blue',(12,5,27,9))
            original.paste('green',(52,5,67,9))
            original.save(art)
            doc = read_source(engine,str(art))
            doc['layers'].append(engine.source_layer(Image.new('RGBA',(42,28),'maroon'),'hair','FringeMain'))
            engine.open_layer_workspace(doc)
            working_copy(engine,doc,'image')
            owner = next(l for l in doc['layers'] if l.get('vectorParentId')=='image')
            coverage = Image.new('L',(84,54))
            coverage.paste(255,(0,0,84,5))
            effect = reconstruction_effect(owner['id'],coverage,0,0)
            reconstruction = Image.new('RGBA',(84,54),'tan')
            reconstruction.paste('blue',(12,5,27,9))
            reconstruction.paste('green',(52,5,67,9))
            owner['reconstructions'] = [dict(id='brows', image=engine.png(reconstruction,'reconstructions'),
                left=0,top=0,width=84,height=54,pixelWidth=84,pixelHeight=54,effects=[effect])]
            saved = root/'original.cuttr'
            engine.save(doc,saved)
            digest = hashlib.sha256(saved.read_bytes()).digest()

            def mask(name, box):
                path = root/(name+'.png')
                l,t,r,b = box
                Image.new('L',(r-l,b-t),255).save(path)
                return dict(path=str(path),bounds=box)

            eyes = np.zeros((54,84,3),dtype=np.uint8)
            for x in (10,48):
                eyes[16:28,x:x+20,0] = 32
                eyes[16:28,x+5:x+15,0] = 64
                eyes[19:25,x+8:x+12,0] = 96
                eyes[19:21,x+8:x+10,0] = 128
                eyes[28:30,x+2:x+8,0] = 160
                eyes[14:16,x:x+21,0] = 192
                eyes[16:28,x:x+20,1] = 255
                eyes[13:31,x+5:x+15,2] = 255
            eye_map = root/'eyes.png'
            Image.fromarray(eyes).save(eye_map)
            face = dict(eye_map_path=str(eye_map),ears=mask('ears',(0,15,5,25)),mouth=mask('mouth',(34,40,44,43)),
                        nose=mask('nose',(38,22,42,26)), brows=dict(owner_id=owner['id'],attachment_id='brows',
                        effect_id=effect['id'],left=mask('left',(12,5,27,9)),right=mask('right',(52,5,67,9))))
            major = Image.new('L',(42,28))
            major.paste(255,(0,0,12,28))
            major.paste(255,(12,10,22,16))
            major.save(root/'major.png')
            fork = dict(mask=mask('fork',(12,10,22,16)),attachment_fill=mask('joint',(12,10,15,16)))
            hair = dict(locks=[dict(mask=dict(path=str(root/'major.png')),remainder_fill=None,forks=[fork])],
                        final_fixed=True,final_forks=[])
            async def submit():
                server=StdioServerParameters(command=sys.executable,args=[str(ROOT/'backend/mask_mcp.py')])
                async with stdio_client(server) as streams, ClientSession(*streams) as client:
                    await client.initialize()
                    reply=await client.call_tool('full_head_extraction',dict(source_path=str(saved),output_dir=directory,
                        hair_layer_id='hair',head_layer_id=owner['id'],hair=hair,face=face))
                    self.assertFalse(reply.isError,reply.content)
                    return reply.structuredContent
            result = asyncio.run(submit())
            reopened = engine.load(result['path'])
            layers = {l['id']:l for l in reopened['layers']}
            self.assertTrue(layers[owner['id']]['isLatent'])
            self.assertEqual(len(result['face']['eyes']['parts']['EYE_L']),6)
            self.assertEqual(len(result['face']['eyes']['parts']['EYE_R']),6)
            skin = layers[result['face']['parts']['base']]
            with Image.open(engine.path(skin['image'])) as ink:
                self.assertEqual(ink.convert('RGB').getpixel((17-skin['left'],7-skin['top'])),(210,180,140))
            for side,color in [('left',(0,0,255)),('right',(0,128,0))]:
                brow = layers[result['face']['eyebrows'][side]]
                self.assertEqual(brow['reconstructionSource']['effectId'],effect['id'])
                with Image.open(engine.path(brow['image'])) as ink:
                    self.assertEqual(ink.convert('RGB').getpixel((5,2)),color)
            strand = result['hair']['strands'][0]
            trunk = layers[strand['trunk']]
            branch = layers[strand['branches'][0]]
            self.assertTrue(layers[branch['vectorParentId']]['isLatent'])
            with Image.open(engine.path(trunk['image'])) as pixels:
                alpha = pixels.getchannel('A')
                self.assertGreater(alpha.getpixel((13-trunk['left'],13-trunk['top'])),128)
                self.assertTrue(all(alpha.getpixel((5-trunk['left'],y-trunk['top'])) for y in range(1,27)))
            engine.export(reopened,root/'head.psd')
            self.assertEqual(hashlib.sha256(saved.read_bytes()).digest(),digest)

            path = result['path']
            before = list_layer_vertices(path,trunk['id'],'fill_shape')
            for kind, count in [('circle',4),('rectangle',4),('rounded_square',8)]:
                inserted = edit_fill_shape_primitive(path,directory,trunk['id'],kind,(8,6,26,24))
                vertices = list_layer_vertices(inserted['path'],trunk['id'],'fill_shape')
                self.assertEqual(len(vertices),len(before)+count)
                self.assertIn(inserted['anchor_id'],[v['id'] for v in vertices])
                changed_path = inserted['path']
                if kind=='circle':
                    vertex = next(v for v in vertices if v['id']==inserted['anchor_id'])
                    changed = dict(id=vertex['id'],x=vertex['x']+1,y=vertex['y']-1)
                    changed_path = move_layer_vertices(changed_path,directory,trunk['id'],[changed],'fill_shape')['path']
                    edited = next(v for v in list_layer_vertices(changed_path,trunk['id'],'fill_shape') if v['id']==vertex['id'])
                    self.assertEqual((edited['x'],edited['y']),(changed['x'],changed['y']))
                deleted = edit_fill_shape_primitive(changed_path,directory,trunk['id'],'delete',
                                                    anchor_id=inserted['anchor_id'])
                path = deleted['path']
                self.assertEqual(list_layer_vertices(path,trunk['id'],'fill_shape'),before)
            products = set(root.glob('cuttr-extraction-*.cuttr'))
            face['brows']['effect_id'] = 'missing'
            with self.assertRaisesRegex(ValueError,'existing reconstruction effect'):
                full_head_extraction(str(saved),directory,'hair',owner['id'],hair,face)
            self.assertEqual(set(root.glob('cuttr-extraction-*.cuttr')),products)
