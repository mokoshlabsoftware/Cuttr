"""Exercise agent-visible mask options over the real stdio transport, without a GPU."""
from pathlib import Path
import copy
import json
import sys
import tempfile
import unittest
import zipfile

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client
from PIL import Image, ImageDraw


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'backend'))
from worker import Engine


class MaskTools(unittest.IsolatedAsyncioTestCase):
    async def test_effect_sourced_extraction(self):
        from reconstruction import reconstruction_effect
        from psd_tools import PSDImage
        server = StdioServerParameters(command=sys.executable, args=[str(ROOT / 'backend/mask_mcp.py')])
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            engine = Engine(root/'assets')
            art = Image.new('RGBA', (32,24), 'red')
            initial = engine.source_layer(art, 'input', 'Art', left=5, top=7)
            doc = dict(version=1, name='Figure', width=50, height=40, layers=[initial], promptLists=[],
                       connections=[], outputs=[], results=[], hasProcessed=False, outputStale=False,
                       threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(doc)
            mask = root/'mask.png'
            Image.new('L', art.size, 255).save(mask)
            head = engine.copy_workspace_pixels(doc, mask, initial['id'], 'Head')
            coverage = Image.new('L',(16,12))
            coverage.paste(255,(0,0,6,12))
            fx = reconstruction_effect(head['id'],coverage,0,0)
            patch = dict(id='patch', image=engine.png(Image.new('RGBA',(32,24),'blue'),'reconstructions'),
                         width=16, height=12, left=12, top=10, pixelWidth=32, pixelHeight=24, effects=[fx])
            # Later corrections and a different attachment cover the chosen stage.
            other = copy.deepcopy(patch)
            other.update(id='other', image=engine.png(Image.new('RGBA',(32,24),'yellow'),'reconstructions'))
            other['effects'][0]['id']='other-effect'
            patch['effects'].append(dict(id='late-color',kind='ColorOverlay',colorHex='#FFFF0000',opacity=1))
            head['reconstructions'] = [patch,other]
            engine.update_workspace_cuts(doc,{head['id']})
            saved = root/'original.cuttr'
            engine.save(doc,saved)
            Image.new('L',(7,8),255).save(mask)
            async with stdio_client(server) as streams, ClientSession(*streams) as client:
                await client.initialize()
                args = dict(source_path=str(saved),output_dir=work,layer_id=head['id'],attachment_id='patch',effect_id=fx['id'])
                listing = await client.call_tool('list_mask_layers',dict(source_path=str(saved)))
                owner = next(l for l in listing.structuredContent['result'] if l['id']==head['id'])
                self.assertEqual(owner['reconstruction_effects']['patch'], [fx['id']])
                shot = await client.call_tool('snapshot_reconstruction',args)
                self.assertFalse(shot.isError,shot.content)
                self.assertEqual(shot.structuredContent['bounds'],[12,10,28,22])
                with Image.open(shot.structuredContent['path']) as source:
                    self.assertEqual(source.getpixel((11,6)),(0,0,255,255))
                selection = dict(args,mask_path=str(mask),mask_bounds=[21,12,28,20],name='Brow')
                for bad in [dict(attachment_id='other'),dict(use_effect_mask=True)]:
                    rejected = await client.call_tool('extract_from_reconstruction',selection | bad)
                    self.assertTrue(rejected.isError)
                extracted = await client.call_tool('extract_from_reconstruction',selection)
                self.assertFalse(extracted.isError,extracted.content)
                piece = extracted.structuredContent['layer']
                self.assertIsNone(piece['pixel_parent_id'])
                self.assertEqual(piece['reconstruction_source']['effect_id'],fx['id'])
                self.assertEqual((piece['left'],piece['top']),(21,12))
            reopened = engine.load(extracted.structuredContent['path'])
            brow = next(l for l in reopened['layers'] if l['id']==piece['id'])
            owner = next(l for l in reopened['layers'] if l['id']==head['id'])
            def sample():
                with Image.open(engine.path(brow['image'])) as img:
                    return img.getpixel((3,4))
            self.assertEqual(sample(),(0,0,255,255))
            owner['name']='Renamed'
            owner['reconstructions'][0]['effects'][0]['brightness']=20
            engine.update_workspace_cuts(reopened,{owner['id']})
            self.assertEqual(sample(),(51,51,255,255))
            engine.export(reopened,root/'out.psd')
            exported = next(l for l in PSDImage.open(root/'out.psd').descendants() if l.name=='Brow')
            self.assertEqual(exported.topil().convert('RGBA').getpixel((3,4)), sample())
            mask_pixels = Image.new('L',(brow['width'],brow['height']))
            mask_pixels.paste(255,(0,0,4,brow['height']))
            mask_pixels.save(mask)
            parts = engine.divide_workspace_layer(reopened,brow['id'],'Tip','Rest',filename=mask,min_loop_area=0)
            owner['reconstructions'][0]['effects'][0]['brightness']=0
            engine.update_workspace_cuts(reopened,{owner['id']})
            self.assertTrue(next(l for l in reopened['layers'] if l['id']==brow['id'])['isLatent'])
            with Image.open(engine.path(parts[0]['image'])) as img:
                self.assertEqual(img.getpixel((1,3)),(0,0,255,255))
            owner['reconstructions'][0]['effects'].clear()
            with self.assertRaisesRegex(ValueError,'existing reconstruction effect'):
                engine.validate(reopened)

    async def test_registered_reconstruction_survives_divide_and_export(self):
        from psd_tools import PSDImage
        server = StdioServerParameters(command=sys.executable, args=[str(ROOT / 'backend/mask_mcp.py')])
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            engine = Engine(root / 'assets')
            art = Image.new('RGBA', (32, 24), '#779977')
            initial = engine.source_layer(art, 'initial', 'Art')
            doc = dict(version=1, name='Figure', width=32, height=24, layers=[initial], promptLists=[],
                       connections=[], outputs=[], results=[], hasProcessed=False, outputStale=False,
                       threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(doc)
            mask = root/'cut.png'
            Image.new('L', art.size, 255).save(mask)
            head = engine.copy_workspace_pixels(doc, mask, initial['id'], 'Head')
            cut = Image.new('L', art.size)
            cut.paste(255, (10, 4, 20, 16))
            cut.save(mask)
            hair = engine.copy_workspace_pixels(doc, mask, head['id'], 'Hair')
            engine.set_workspace_filler(doc, head['id'], occluder_id=hair['id'])
            source = root/'fixture.cuttr'
            engine.save(doc, source)
            args = dict(source_path=str(source), layer_id=head['id'], output_dir=work)
            async with stdio_client(server) as streams, ClientSession(*streams) as client:
                await client.initialize()
                prepared = await client.call_tool('prepare_fill_reconstruction', dict(args, filler_color='#FF00FF'))
                self.assertFalse(prepared.isError, prepared.content)
                guide = prepared.structuredContent
                with Image.open(guide['guide']) as image:
                    self.assertEqual(image.getpixel((14, 8)), (255,0,255,255))
                    self.assertEqual(image.getpixel((0, 0)), art.getpixel((0,0)))
                generated = root/'result.png'
                Image.new('RGBA', art.size, 'blue').save(generated)
                options = dict(args, generated_path=str(generated), outline_px=2, feather_px=2)
                failed = await client.call_tool('attach_fill_reconstruction', dict(options, guide_registration='stale'))
                self.assertTrue(failed.isError)
                result = await client.call_tool('attach_fill_reconstruction', dict(options, guide_registration=guide['registration']))
                self.assertFalse(result.isError, result.content)
                saved = result.structuredContent['path']
                vertices = await client.call_tool('list_layer_vertices',dict(source_path=saved, layer_id=head['id'],shape='reconstruction'))
                self.assertFalse(vertices.isError,vertices.content)
                v = vertices.structuredContent['result'][0]
                moved = await client.call_tool('move_layer_vertices',dict(source_path=saved,output_dir=work,layer_id=head['id'],
                    shape='reconstruction',vertices=[dict(id=v['id'],x=v['x']+1,y=v['y'])]))
                self.assertFalse(moved.isError,moved.content)
                edited = engine.load(moved.structuredContent['path'])
                new_head = next(l for l in edited['layers'] if l['id']==head['id'])
                self.assertEqual(new_head['layerOutline']['contours'],head['layerOutline']['contours'])
                attachment = new_head['reconstructions'][0]
                anchor = attachment['effects'][0]['shape']['contours'][0]['vertices'][0]
                self.assertEqual(anchor['x'] + attachment['left'],v['x']+1)
            doc = engine.load(saved)
            head = next(l for l in doc['layers'] if l['name']=='Head')
            with Image.open(engine.path(head['image'])) as painted:
                self.assertEqual(painted.getpixel((14,8)), (0,0,255,255))
                self.assertEqual(painted.getpixel((0,0)), art.getpixel((0,0)))
                self.assertEqual(painted.getpixel((8,8)), (0,0,255,255))
                self.assertTrue(0 < painted.getpixel((7,8))[0] < art.getpixel((0,0))[0])
            for separate in (False, True):
                doc['separateReconstructions'] = separate
                doc['exportWithMask'] = True
                psd = root/'layers.psd'
                engine.export(doc, psd)
                names = [l.name for l in PSDImage.open(psd).descendants()]
                self.assertIn('Head - Reconstruction 1', names)
                archive = next(l for l in PSDImage.open(psd).descendants() if l.name=='Head - Reconstruction 1')
                self.assertFalse(archive.visible)
                rendered = archive.topil().convert('RGBA')
                expected = engine.render_attachment_stack(head['reconstructions'][0],
                    head['reconstructions'][0]['effects'], None)
                self.assertEqual(rendered.tobytes(),expected.tobytes())
                self.assertLess(rendered.getchannel('A').getextrema()[0],255)
            pieces = engine.divide_workspace_layer(doc, head['id'], 'Skin', 'Rest', filename=mask)
            self.assertTrue(next(l for l in doc['layers'] if l['id']==head['id'])['isLatent'])
            patch=head['reconstructions'][0]
            with Image.open(engine.path(patch['image'])) as opened:
                green=Image.new('RGBA', opened.size, 'green')
                green.putalpha(opened.getchannel('A'))
            patch['image']=engine.png(green,'reconstructions')
            engine.update_workspace_cuts(doc, {head['id']})
            skin = next(l for l in pieces if l['name']=='Skin')
            with Image.open(engine.path(skin['image'])) as updated:
                self.assertEqual(updated.getpixel((14-skin['left'],8-skin['top'])), (0,128,0,255))

    async def test_raw_and_extended_bezier_masks(self):
        server = StdioServerParameters(command=sys.executable, args=[str(ROOT / 'backend/mask_mcp.py')])
        with tempfile.TemporaryDirectory() as directory:
            files = Path(directory)
            source = files / 'source.png'
            selection = files / 'selection.png'
            Image.new('RGBA', (72, 64), 'white').save(source)
            raw = Image.new('L', (72, 64))
            draw = ImageDraw.Draw(raw)
            draw.rectangle((16, 20, 29, 35), fill=255)
            draw.rectangle((36, 20, 49, 35), fill=255)
            raw.save(selection)
            evidence = selection.read_bytes()
            inputs = dict(source_path=str(source), selection_path=str(selection), output_dir=directory)
            async with stdio_client(server) as streams, ClientSession(*streams) as client:
                await client.initialize()
                names = {t.name for t in (await client.list_tools()).tools}
                wiki = json.loads((ROOT/'docs/command-wiki.json').read_text(encoding='utf-8'))
                self.assertCountEqual(names, [name for page in wiki for name, description in page['commands']])
                self.assertEqual(names,
                                 {'help', 'divide_model', 'divide_eyes', 'face_extract', 'hair_strand_extraction',
                                  'plan_body_extraction','full_head_and_body_extraction','full_head_extraction','full_face_extraction','full_hair_extraction','edit_fill_shape_primitive',
                                  'create_mask', 'list_mask_layers', 'divide_layer', 'merge_layer_islands',
                                   'create_layer_folder', 'list_layer_folders', 'list_layer_vertices', 'move_layer_vertices',
                                  'set_layer_fill_shape', 'set_layer_filler', 'open_project_in_editor', 'project_open_receipt', 'inspect_layer_split', 'snapshot_region', 'separate_cast_shadow', 'refine_cast_shadow_mask',
                                  'prepare_fill_shape_reconstruction', 'attach_fill_shape_reconstruction',
                                  'prepare_fill_reconstruction', 'attach_fill_reconstruction',
                                  'snapshot_reconstruction', 'extract_from_reconstruction'})
                layers = await client.call_tool('list_mask_layers', {'source_path': str(source)})
                self.assertFalse(layers.isError)
                self.assertEqual(layers.structuredContent['result'][0]['id'], 'image')
                async def mask(**options):
                    result = await client.call_tool('create_mask', inputs | options)
                    self.assertFalse(result.isError, result.content)
                    path = Path(result.structuredContent['path'])
                    with Image.open(path) as output:
                        return output.copy()
                plain = await mask()
                self.assertEqual(plain.tobytes(), raw.tobytes())
                traced = await mask(processing='bezier', extension_px=0)
                grown = await mask(processing='bezier')
                self.assertEqual(traced.getpixel((32, 27)), 0)
                self.assertEqual(grown.getpixel((32, 27)), 255)
                self.assertLess(grown.getbbox()[0], traced.getbbox()[0])
                self.assertTrue(any(0 < v < 255 for v in grown.tobytes()))
                self.assertEqual(selection.read_bytes(), evidence)
                self.assertEqual(len(list(files.glob('cuttr-mask-*.png'))), 3)
                bad = await client.call_tool('create_mask', inputs | dict(extension_px=9))
                self.assertTrue(bad.isError)
                self.assertEqual(len(list(files.glob('cuttr-mask-*.png'))), 3)

    async def test_split_png_and_resplit_a_saved_piece_with_canvas_mask(self):
        server = StdioServerParameters(command=sys.executable, args=[str(ROOT / 'backend/mask_mcp.py')])
        with tempfile.TemporaryDirectory() as directory:
            files = Path(directory)
            source = files / 'figure.png'
            selection = files / 'arm.png'
            next_selection = files / 'hand.png'
            image = Image.new('RGBA', (40, 24))
            ImageDraw.Draw(image).rectangle((3, 2, 35, 21), fill=(120, 45, 80, 161))
            image.save(source)
            mask = Image.new('RGBA', image.size)
            ImageDraw.Draw(mask).rectangle((5, 0, 19, 23), fill=(0, 0, 0, 255))
            mask.save(selection)
            mask = Image.new('L', image.size)
            ImageDraw.Draw(mask).rectangle((0, 7, 10, 16), fill=255)
            mask.save(next_selection)
            originals = {path: path.read_bytes() for path in (source, selection, next_selection)}

            async with stdio_client(server) as streams, ClientSession(*streams) as client:
                await client.initialize()

                async def split(art, target, png, name):
                    return await client.call_tool('divide_layer', dict(
                        source_path=str(art), layer_id=target, mask_path=str(png),
                        output_dir=directory, first_name=name, remainder_name='Rest',split_remainder=False))

                first = await split(source, 'image', selection, 'Arm')
                self.assertFalse(first.isError, first.content)
                result = first.structuredContent
                self.assertEqual(result['source_layer_id'], 'image')
                self.assertEqual({p['name'] for p in result['pieces']}, {'Arm', 'Rest'})
                self.assertEqual(result['remainder_island_count'], 2)
                arm = next(piece for piece in result['pieces'] if piece['name'] == 'Arm')
                self.assertEqual((arm['left'], arm['top'], arm['width'], arm['height']), (5, 2, 15, 20))
                retained = next(piece for piece in result['pieces'] if piece['name']=='Rest')
                review_args = dict(source_path=result['path'], output_dir=directory,
                                   moving_layer_id=arm['id'], retained_layer_id=retained['id'],
                                   bounds=[5, 4, 25, 16], pivot=[12,10], swing_degrees=90,
                                   coverage_bounds=[8, 8, 12, 12])
                unchanged = Path(result['path']).read_bytes()
                review = await client.call_tool('inspect_layer_split', review_args)
                self.assertFalse(review.isError, review.content[:1])
                report = review.structuredContent
                self.assertEqual(report['source_covered_pixels'], 20*12)
                self.assertEqual(report['lost_coverage_pixels'], 0)
                self.assertEqual(report['gained_coverage_pixels'], 0)
                self.assertEqual(report['changed_visible_rgb_pixels'], 0)
                self.assertEqual(report['uncovered_probe_pixels']['Moving piece hidden'], 16)
                self.assertEqual(report['uncovered_probe_pixels']['Swing +90 degrees'], 0)
                self.assertEqual(report['uncovered_probe_pixels']['Swing -90 degrees'], 0)
                self.assertTrue(report['retained_anchor_counts']['layerOutline'])
                self.assertEqual(review.content[-1].type, 'image')
                with Image.open(report['path']) as sheet:
                    sheet.verify()
                invalid = await client.call_tool('inspect_layer_split', review_args | dict(coverage_bounds=[0,0,1,1]))
                self.assertTrue(invalid.isError)
                self.assertEqual(Path(result['path']).read_bytes(), unchanged)
                second = await split(result['path'], arm['id'], next_selection, 'Hand')
                self.assertFalse(second.isError, second.content)
                path = Path(second.structuredContent['path'])
                with zipfile.ZipFile(path) as archive:
                    doc = json.loads(archive.read('project.json'))
                    self.assertEqual(len(doc['layers']), 5)
                    hand = next(layer for layer in doc['layers'] if layer['name'] == 'Hand')
                    self.assertEqual((hand['left'], hand['top'], hand['width'], hand['height']), (5, 7, 6, 10))
                    self.assertLess(min(v['x'] for c in hand['layerOutline']['contours'] for v in c['vertices']), 0)
                    self.assertNotIn('image', hand)
                engine = Engine(files / 'session')
                loaded = engine.load(path)
                rendered_hand = next(layer for layer in loaded['layers'] if layer['id'] == hand['id'])
                with Image.open(engine.path(rendered_hand['image'])) as pixels:
                    self.assertEqual(pixels.getpixel((0, 0)), (120, 45, 80, 161))
                listing = await client.call_tool('list_mask_layers', {'source_path': str(path)})
                self.assertIn(hand['id'], {piece['id'] for piece in listing.structuredContent['result']})
                rejected = await split(path, hand['id'], next_selection, 'All selected')
                self.assertTrue(rejected.isError)
                self.assertEqual(len(list(files.glob('*.cuttr'))), 2)
                target = dict(source_path=str(path), layer_id=hand['id'])
                listed = await client.call_tool('list_layer_vertices', target)
                anchor = listed.structuredContent['result'][0]
                move = dict(id=anchor['id'], x=anchor['x'] + .25, y=anchor['y'] + .5)
                invalid = await client.call_tool('move_layer_vertices', target | dict(
                    vertices=[move, dict(move, id='absent')], output_dir=directory))
                self.assertTrue(invalid.isError)
                self.assertEqual(len(list(files.glob('*.cuttr'))), 2)
                moved = await client.call_tool('move_layer_vertices', target | dict(vertices=[move], output_dir=directory))
                self.assertFalse(moved.isError, moved.content)
                latest = await client.call_tool('list_layer_vertices', target | dict(source_path=moved.structuredContent['path']))
                restored = next(v for v in latest.structuredContent['result'] if v['id'] == anchor['id'])
                self.assertEqual((restored['x'], restored['y']), (move['x'], move['y']))
                for key in ('incoming', 'outgoing'):
                    self.assertEqual(restored[key], [anchor[key][0] + .25, anchor[key][1] + .5])
                for file, before in originals.items():
                    self.assertEqual(file.read_bytes(), before)
                separate = await client.call_tool('divide_layer', dict(source_path=str(source), layer_id='image',
                    mask_path=str(selection), output_dir=directory, first_name='Arm', remainder_name='Rest'))
                self.assertFalse(separate.isError, separate.content)
                separated = separate.structuredContent
                self.assertEqual({p['name'] for p in separated['pieces']}, {'Arm','Rest_left','Rest_right'})
                merged = await client.call_tool('merge_layer_islands', dict(source_path=separated['path'], output_dir=directory,
                    name='Restored', layer_ids=[p['id'] for p in separated['pieces'] if p['name'].startswith('Rest_')]))
                self.assertFalse(merged.isError, merged.content)
                rebuilt = engine.load(merged.structuredContent['path'])
                joined = next(l for l in rebuilt['layers'] if l['name']=='Restored')
                self.assertEqual(joined['vectorParentId'], 'image')
                self.assertGreaterEqual(len(joined['layerOutline']['contours']), 2)
                self.assertTrue(all(l['isLatent'] for l in rebuilt['layers'] if l['name'].startswith('Rest_')))
                members = [l for l in rebuilt['layers'] if l['id'] in joined['mergeInputs']]
                self.assertEqual(len(members),2)
                member=members[0]
                member['name']=joined['name']='Twarz 左'
                original=joined['fingerprint']
                for c in member['layerOutline']['contours']:
                    for v in c['vertices']:
                        for k in ('x','inX','outX'):
                            v[k]+=2
                member['layerOutline']['edited']=True
                engine.edit_workspace_outline(rebuilt,member['id'])
                self.assertNotEqual(original,joined['fingerprint'])
                archive=files/'renamed.cuttr'
                engine.save(rebuilt,archive)
                reopened={l['id']:l for l in engine.load(archive)['layers']}
                self.assertEqual(reopened[member['id']]['name'],joined['name'])
                self.assertIn(member['id'],reopened[joined['id']]['mergeInputs'])

    async def test_native_snapshot_copy_and_folder_over_stdio(self):
        server = StdioServerParameters(command=sys.executable, args=[str(ROOT / 'backend/mask_mcp.py')])
        with tempfile.TemporaryDirectory() as output:
            files = Path(output)
            source = files / 'first.png'
            original = Image.new('RGBA', (40, 30), (47, 28, 91, 128))
            original.putpixel((13, 9), (200, 125, 53, 201))
            original.save(source)
            selection = files / 'selection.png'
            mask = Image.new('L', (8, 6), 255)
            mask.putpixel((4, 3), 0)
            mask.save(selection)
            async with stdio_client(server) as streams, ClientSession(*streams) as client:
                await client.initialize()

                async def call(tool, **params):
                    result = await client.call_tool(tool, dict(output_dir=output, **params))
                    self.assertFalse(result.isError, result.content)
                    return result

                snapshot = await call('snapshot_region', source_path=str(source), bounds=[5, 3, 21, 15], padding_px=0)
                self.assertIn('image', {content.type for content in snapshot.content})
                crop_path = snapshot.structuredContent['path']
                with Image.open(crop_path) as crop:
                    self.assertEqual(crop.tobytes(), original.crop((5, 3, 21, 15)).tobytes())
                division = (await call('divide_layer', source_path=str(source), layer_id='image',
                    mask_path=str(selection), mask_bounds=snapshot.structuredContent['bounds'],
                    first_name='Head', remainder_name='Body', island_area_percent=5)).structuredContent
                engine = Engine(files / 'session')
                doc = engine.open_layer_workspace(engine.load(division['path']))
                source_layer, cut, body = doc['layers']
                self.assertEqual([cut['name'], body['name']], ['Head', 'Body'])
                self.assertTrue(source_layer['isInitialImage'])
                self.assertFalse(source_layer['visible'])
                self.assertNotEqual(source_layer['folderId'], cut['folderId'])
                self.assertEqual(cut['folderId'], body['folderId'])
                with Image.open(engine.path(source_layer['image'])) as pixels:
                    self.assertEqual(pixels.tobytes(), original.tobytes())
                with Image.open(engine.path(cut['image'])) as pixels:
                    self.assertEqual(pixels.size, (16, 12))
                    self.assertEqual(pixels.getpixel((8, 6)), (0, 0, 0, 0))
                    self.assertEqual(pixels.getpixel((7, 6)), original.getpixel((12, 9)))
                with Image.open(engine.path(body['image'])) as pixels:
                    self.assertEqual(pixels.getpixel((12, 9)), (0, 0, 0, 0))
                    self.assertEqual(pixels.getpixel((13, 9)), (0, 0, 0, 0))
                    self.assertEqual(pixels.getpixel((0, 0)), original.getpixel((0, 0)))
                for tool, params in [('set_layer_filler', dict(layer_id='image')),
                                     ('create_layer_folder', dict(name='Move',layer_ids=['image']))]:
                    rejected = await client.call_tool(tool, dict(source_path=division['path'], output_dir=output, **params))
                    self.assertTrue(rejected.isError)
                folder = (await call('create_layer_folder', source_path=division['path'], name='Character',
                                     layer_ids=[cut['id']])).structuredContent
                child = (await call('create_layer_folder', source_path=folder['path'], name='Detail',
                                     parent_folder_id=folder['folder_id'])).structuredContent
                folders = await client.call_tool('list_layer_folders', {'source_path': child['path']})
                self.assertIn(dict(id=child['folder_id'], name='Detail', parent_folder_id=folder['folder_id']),
                              folders.structuredContent['result'])
