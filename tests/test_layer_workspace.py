import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image
from psd_tools import PSDImage

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from regions import region_bounds, trace_region
from worker import Engine
from workspace_edges import canvas_point, edges
from separation import carve_islands, name_carve_islands
from outline_simplify import simplify_outline


class LayerWorkspaceTest(unittest.TestCase):
    def test_push_pull_keeps_anchors_and_round_trips_independent_shape_offsets(self):
        from mask_mcp import read_source
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            art = root / 'art.png'
            Image.new('RGBA', (80, 60), 'green').save(art)
            mask = Image.new('L', (80, 60))
            mask.paste(255, (14, 8, 66, 52))
            mask.paste(0, (25, 20, 55, 40))
            mask.save(root / 'mask.png')
            engine = Engine(root / 'assets')
            doc = engine.open_layer_workspace(read_source(engine, str(art)))
            ring, *_ = engine.divide_workspace_layer(doc, 'image', 'Ring', 'Background', filename=root / 'mask.png')

            def alpha():
                image = Image.new('L', mask.size)
                with Image.open(engine.path(ring['image'])) as opened:
                    image.paste(opened.getchannel('A'), (ring['left'], ring['top']))
                return image

            def edit(field, amount):
                ring[field]['pushPull'] = amount
                engine.edit_workspace_outline(doc, ring['id'])

            def anchors():
                return {v['id']: canvas_point(ring, v) for v, _ in edges(ring)}

            original, points = alpha(), anchors()
            edit('layerOutline', 4)
            self.assertEqual(alpha().getbbox(), (10, 4, 70, 56))
            self.assertEqual(alpha().getpixel((27, 30)), 255)
            edit('layerOutline', -3)
            self.assertEqual(alpha().getbbox(), (17, 11, 63, 49))
            self.assertEqual(alpha().getpixel((24, 30)), 0)

            engine.set_workspace_filler(doc, ring['id'])
            edit('fillerOutline', 6)
            self.assertEqual(alpha().getbbox(), (8, 2, 72, 58))
            edit('fillerOutline', -6)
            self.assertEqual(alpha().getbbox(), (20, 14, 60, 46))
            modified = alpha().tobytes()
            path = root / 'offsets.cuttr'
            engine.save(doc, path)
            doc = engine.open_layer_workspace(engine.load(path))
            ring = next(layer for layer in doc['layers'] if layer['name'] == 'Ring')
            self.assertEqual((ring['layerOutline']['pushPull'], ring['fillerOutline']['pushPull']), (-3, -6))
            self.assertEqual(alpha().tobytes(), modified)
            edit('layerOutline', 0)
            edit('fillerOutline', 0)
            self.assertEqual(alpha().tobytes(), original.tobytes())
            self.assertEqual(anchors(), points)

    def test_silhouette_clearance_repairs_hair_fringe_beside_a_transparent_gap(self):
        from layer_workspace import LayerWorkspace
        rgba = np.zeros((22, 100, 4), dtype=np.uint8)
        skin = (146, 151, 105, 255)
        hair = (91, 48, 30, 255)
        rgba[:, :40] = skin
        rgba[:, 37:40] = hair
        rgba[:, 16:19] = hair  # Intentional ink beyond the clearance.
        original = Image.fromarray(rgba)
        fill = np.full(rgba.shape[:2], 255, dtype=np.uint8)
        fill[:, -1] = 0
        edge = np.zeros_like(fill, dtype=bool)
        edge[:, 36] = True  # Fitted curve falls a few pixels inside the raster edge.
        edge[:2, 39] = True
        def render(cover=None, **settings):
            return np.array(LayerWorkspace.apply_workspace_fill(
                original, fill, cover, True, settings, outline_edge=edge))

        clean = render()
        np.testing.assert_array_equal(clean[:, :30], rgba[:, :30])
        self.assertTrue(np.all(clean[:, 30:-1] == skin))
        self.assertFalse(clean[:, -1].any())
        self.assertTrue(np.all(render(donorInset=0)[:, 37:40] == hair))
        self.assertTrue(np.all(render(np.zeros_like(fill))[:, 37:40] == hair))
        np.testing.assert_array_equal(original, rgba)

    def test_fill_samples_only_visible_cut_curves_in_preview_and_final(self):
        import base64
        import io

        def rectangle(left, top, right, bottom):
            return dict(vertices=[dict(x=x, y=y, inX=x, inY=y, outX=x, outY=y)
                        for x,y in ((left,top),(right,top),(right,bottom),(left,bottom))])

        with tempfile.TemporaryDirectory() as directory:
            engine = Engine(directory)
            # The vertical cut edges and the hole have distinct colors. The
            # magenta interior touches the crop border and an alpha gap.
            art = Image.new('RGBA',(136,48),'magenta')
            art.paste('green',(16,0,17,48))
            art.paste('green',(95,0,96,48))
            art.paste('red',(39,11,65,37))
            art.paste((0,0,0,0),(72,16,85,32))
            source = engine.source_layer(art,'source','Original')
            outline = dict(contours=[rectangle(16,-10,96,60),rectangle(40,12,64,36)])
            layer = dict(source,id='cut',layerOutline=outline,vectorSource=source,
                         fillerOutline=dict(contours=[rectangle(0,0,136,48)]))
            doc = dict(layers=[source,layer])
            # Cover part of the right-hand outline with blue artwork.
            art.paste('blue',(95,17,96,31))
            source['image'] = engine.png(art,'source')
            doc['layers'].append(dict(id='cover',left=0,top=0,layerOutline=dict(contours=[rectangle(90,17,96,31)])))
            layer['fillOccluderId'] = 'cover'
            for radius,blur in ((1,0),(32,200)):
                packets = []
                engine.filler_stream = ('cut',None,packets.append)
                layer['fillerSettings'] = dict(samplingRadius=radius,distanceBlur=blur,donorInset=2)
                engine.render_workspace_piece(doc,layer)
                with Image.open(engine.path(layer['image'])) as opened:
                    final = np.array(opened)
                with Image.open(io.BytesIO(base64.b64decode(packets[0]['base']))) as opened:
                    rough = np.array(opened)
                for frame in (rough,final):
                    for x,y in ((4,20),(52,24),(78,22),(93,24),(120,24)):
                        self.assertEqual(tuple(frame[y,x,2:]),(0,255))
                    self.assertEqual(tuple(frame[0,75]),(255,0,255,255))
                if radius == 1:
                    self.assertEqual(tuple(final[24,52,:3]),(255,0,0))
                    self.assertEqual(tuple(final[24,120,:3]),(0,128,0))

    def test_full_fill_replaces_stale_parent_and_extends_beyond_cropped_donors(self):
        from mask_mcp import read_source
        import copy
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            art = root/'art.png'
            Image.new('RGBA',(72,48),'green').save(art)
            engine=Engine(root/'session')
            doc=engine.open_layer_workspace(read_source(engine,str(art)))
            def divide(target,box):
                mask=Image.new('L',(72,48))
                mask.paste(255,box)
                mask.save(root/'mask.png')
                return engine.divide_workspace_layer(doc,target,'Part','Rest',filename=root/'mask.png',space='canvas')[0]
            parent=divide('image',(8,4,50,40))
            layer=divide(parent['id'],(15,9,38,31))
            engine.set_workspace_filler(doc,layer['id'])
            self.assertTrue(layer['fillerIsSilhouette'])
            self.assertIsNone(layer['fillOccluderId'])
            self.assertEqual(layer['fillerSettings'],dict(samplingRadius=21,donorInset=9,distanceBlur=20,crossBlur=0))
            layer['fillerOutline']['contours']=copy.deepcopy(layer['layerOutline']['contours'])
            # Use a registered backing cropped to the original parent footprint.
            layer['vectorSource']={key:parent[key] for key in ('image','left','top','width','height')}
            x=58-layer['left']
            for v in layer['fillerOutline']['contours'][0]['vertices']:
                if v['x']>layer['width']/2:
                    for field in ('x','inX','outX'):
                        v[field]=x
            engine.edit_workspace_outline(doc,layer['id'])
            def rendered():
                with Image.open(engine.path(layer['image'])) as opened:
                    return opened.convert('RGBA')
            expected=rendered()
            self.assertEqual(expected.getpixel((55-layer['left'],20-layer['top'])),(0,128,0,255))
            parent['image']=engine.png(Image.new('RGBA',(parent['width'],parent['height']),'red'),'audit')
            engine.edit_workspace_outline(doc,[],full_fill_ids=[layer['id']])
            self.assertEqual(rendered().tobytes(),expected.tobytes())

    def test_fill_repairs_partial_alpha_in_both_preview_and_final_tiles(self):
        from layer_workspace import LayerWorkspace
        from filler_preview import FillerPreview
        import base64
        import io
        rgba = np.zeros((15,151,4),dtype=np.uint8)
        rgba[:,:4] = (20,120,40,255)
        rgba[:,63:66] = (200,60,30,64)
        fill = np.full(rgba.shape[:2],255,dtype=np.uint8)
        fill[:,-1] = 97
        fill[0,64] = 32
        occluder = np.zeros_like(fill)
        occluder[:,65] = 128
        image = Image.fromarray(rgba)
        edge = np.zeros_like(fill, dtype=bool)
        edge[:,3] = True
        expected = LayerWorkspace.apply_workspace_fill(image,fill,occluder,settings={'distanceBlur':0},outline_edge=edge)
        self.assertEqual(expected.getpixel((64,3)),(65,105,37,255))
        self.assertEqual(expected.getpixel((64,0)),(200,60,30,64))
        self.assertEqual(expected.getpixel((65,3))[3],255)
        self.assertEqual(expected.getpixel((150,3))[3],97)
        for focus in ((0,0),(150,14)):
            packets = []
            preview = FillerPreview({'left':0,'top':0},focus,packets.append,lambda frame,offset:frame,False)
            final = LayerWorkspace.apply_workspace_fill(image,fill,occluder,settings={'distanceBlur':0},preview=preview,outline_edge=edge)
            preview.finish(final)
            with Image.open(io.BytesIO(base64.b64decode(packets[0]['base']))) as opened:
                refined = opened.convert('RGBA')
            for packet in packets[1:]:
                for tile in packet['tiles']:
                    pixels=Image.frombytes('RGBA',(tile['w'],tile['h']),base64.b64decode(tile['pixels']),'raw','BGRA')
                    refined.paste(pixels,(tile['x'],tile['y']))
            self.assertEqual(refined.tobytes(),expected.tobytes())
            self.assertEqual(final.tobytes(),expected.tobytes())

    def test_fill_blurs_with_distance_but_preserves_source_and_coverage(self):
        from layer_workspace import LayerWorkspace
        h,w = 49,83
        rgba = np.zeros((h,w,4),dtype=np.uint8)
        rgba[:, :7, 0] = np.where(np.arange(h) % 4 < 2, 20, 220)[:,None]
        rgba[:, :7, 1:] = (89,34,255)
        rgba[:, 7:, :3] = (255,0,255)  # Hidden RGB must never become a donor.
        original = Image.fromarray(rgba)
        fill = np.full((h,w),255,dtype=np.uint8)
        fill[:,-1] = 77
        edge = np.zeros_like(fill, dtype=bool)
        edge[:,6] = True
        result = np.asarray(LayerWorkspace.apply_workspace_fill(original,fill,np.zeros_like(fill),
                            settings=dict(samplingRadius=1,distanceBlur=100),outline_edge=edge))
        np.testing.assert_array_equal(result[:,:7],rgba[:,:7])
        np.testing.assert_array_equal(result[:,7,:3],rgba[:,6,:3])
        np.testing.assert_array_equal(result[:,:,3],fill)
        self.assertLess(np.ptp(result[5:-5,40,0]),np.ptp(result[5:-5,8,0]))
        self.assertTrue(np.all((result[:,7:,1]==89) & (result[:,7:,2]==34)))

    def test_filler_sampling_settings_across_a_bucket_edge(self):
        from layer_workspace import LayerWorkspace
        h,w=37,293
        rgba=np.zeros((h,w,4),dtype=np.uint8)
        rgba[:,:251]=[12,80,40,255]
        rgba[:,249:251,:3]=np.where(np.arange(h)[:,None,None]%2,220,40)
        fill=np.full((h,w),255,dtype=np.uint8)
        edge=np.zeros_like(fill,dtype=bool)
        edge[:,250]=True
        def render(**settings):
            return np.array(LayerWorkspace.apply_workspace_fill(Image.fromarray(rgba),fill,
                            np.zeros_like(fill),settings=settings,outline_edge=edge))
        sharp=render(samplingRadius=1,distanceBlur=0)
        np.testing.assert_array_equal(sharp[:,255:257],np.repeat(rgba[:,250:251],2,axis=1))
        soft=render(samplingRadius=16,distanceBlur=0)
        self.assertFalse(np.array_equal(soft[:,256],sharp[:,256]))
        np.testing.assert_array_equal(render(donorInset=4),render())
        np.testing.assert_array_equal(soft[:,:251],rgba[:,:251])

    def test_cross_blur_mixes_three_borders_at_a_tile_corner(self):
        from layer_workspace import LayerWorkspace
        from unittest.mock import patch
        rgba = np.zeros((112,133,4), dtype=np.uint8)
        rgba[64,40] = (255,0,0,255)
        rgba[64,88] = (0,255,0,255)
        rgba[40,64] = (0,0,255,255)
        donors = rgba[:,:,3] > 0
        fill = np.full(donors.shape, 255, dtype=np.uint8)
        fill[61,65] = 77
        fill[62,65] = 0
        def render(**settings):
            return np.array(LayerWorkspace.apply_workspace_fill(Image.fromarray(rgba),fill,None,
                settings=dict(samplingRadius=1,distanceBlur=0,**settings),outline_edge=donors))

        sharp = render()
        np.testing.assert_array_equal(render(crossBlur=0), sharp)
        self.assertEqual(np.count_nonzero(sharp[64,64,:3]), 1)
        soft = render(crossBlur=12)
        self.assertTrue(np.all(soft[64,64,:3] > 20))
        self.assertTrue(np.all(soft[64,63,:3] > 20))
        np.testing.assert_array_equal(soft[:,:,3], fill)
        np.testing.assert_array_equal(soft[donors], rgba[donors])
        np.testing.assert_array_equal(soft[62,65], rgba[62,65])
        np.testing.assert_array_equal(soft[80,20], sharp[80,20])
        # A single large tile must give exactly the same junction as four
        # independently filtered tiles with the junction at their shared corner.
        with patch('reconstruction.FILL_BUCKET', 256):
            np.testing.assert_array_equal(render(crossBlur=12), soft)

    def test_cross_blur_preserves_detail_propagated_from_one_border(self):
        from layer_workspace import LayerWorkspace
        rgba = np.zeros((35,81,4), dtype=np.uint8)
        rgba[:,0,:3] = np.where(np.arange(35)[:,None]%2,230,10)
        rgba[:,0,3] = 255
        fill = np.full(rgba.shape[:2],255,dtype=np.uint8)
        image = LayerWorkspace.apply_workspace_fill(Image.fromarray(rgba),fill,None,
            settings=dict(samplingRadius=1,distanceBlur=0,crossBlur=24),outline_edge=rgba[:,:,3]>0)
        np.testing.assert_array_equal(np.array(image), np.repeat(rgba[:,:1],81,axis=1))

    def test_distance_blur_continues_when_footprint_leaves_source(self):
        from layer_workspace import LayerWorkspace
        art=np.zeros((56,150,4),dtype=np.uint8)
        art[:,:5,:3]=np.where(np.arange(56)[:,None,None]%2,220,40)
        art[:,:5,3]=255
        fill=np.full(art.shape[:2],255,dtype=np.uint8)
        edge=np.zeros_like(fill,dtype=bool)
        edge[:,4]=True
        rendered=np.asarray(LayerWorkspace.apply_workspace_fill(Image.fromarray(art),fill,
            np.zeros_like(fill),settings={'samplingRadius':1,'distanceBlur':5},outline_edge=edge))
        self.assertEqual(np.ptp(rendered[10:46,5,0]),180)
        self.assertLess(np.ptp(rendered[10:46,125,0]),10)

    def test_divide_keeps_disconnected_named_elements_and_their_holes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            art = root / 'art.png'
            Image.new('RGBA',(72,40),'white').save(art)
            mask = Image.new('L',(72,40))
            for x in (4,44):
                mask.paste(255,(x,4,x+23,34))
                mask.paste(0,(x+6,10,x+17,28))
            path = root / 'mask.png'
            mask.save(path)
            engine = Engine(root / 'assets')
            from mask_mcp import read_source
            document = engine.open_layer_workspace(read_source(engine,str(art)))
            counts = []
            named, *remainders = engine.divide_workspace_layer(document,'image','Rings','Background',
                filename=path, island_area_percent=0, island_counts=counts)
            self.assertEqual(counts,[2,3])
            self.assertEqual(named['name'],'Rings')
            self.assertEqual(len(remainders),3)
            self.assertTrue(all(r['name'].startswith('Background_') and r['fillerOutline'] for r in remainders))
            remainder=remainders[0]
            shape = remainder['fillerOutline']
            self.assertEqual(shape['id'], 'filler:' + remainder['id'])
            self.assertEqual(len(shape['contours']), len(remainder['vectorOwnership']['contours']))
            def anchor_ids(geometry):
                return {v['id'] for c in geometry['contours'] for v in c['vertices']}
            self.assertTrue(anchor_ids(shape).isdisjoint(anchor_ids(remainder['vectorOwnership'])))
            with Image.open(engine.path(named['image'])) as cropped:
                alpha = Image.new('L',mask.size)
                alpha.paste(cropped.getchannel('A'),(named['left'],named['top']))
                self.assertEqual(alpha.tobytes(),mask.tobytes())

    def test_approved_parent_effect_flows_through_merge_and_two_generations(self):
        from mask_mcp import read_source
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory)
            art=root/'source.png'
            Image.new('RGBA',(72,48),'#999999').save(art)
            engine=Engine(root/'assets')
            doc=engine.open_layer_workspace(read_source(engine,str(art)))
            def divide(layer_id,box,split=False):
                mask=Image.new('L',(72,48))
                mask.paste(255,box)
                path=root/'mask.png';mask.save(path)
                return engine.divide_workspace_layer(doc,layer_id,'Part','Remainder',filename=path,
                    space='canvas',split_remainder=split)
            middle,a,b=divide('image',(26,0,45,48),True)
            merged=engine.merge_workspace_islands(doc,[a['id'],b['id']],'Merged')
            upper,lower=divide(merged['id'],(0,0,72,24))
            top,other=divide(upper['id'],(0,0,72,12))
            live={l['id']:l for l in doc['layers']}
            affected=[live[l['id']] for l in (a,merged,upper,lower,top,other)]
            untouched=[b,middle]
            before={l['id']:(l['image'],l['fingerprint']) for l in affected+untouched}
            a['effects']=[dict(kind='selectiveColor',corrections={'Neutrals':[70,0,0,0]})]
            engine.edit_workspace_effects(doc,a['id'])
            for l in affected:
                self.assertNotEqual(before[l['id']][1],l['fingerprint'],l['name'])
            for l in untouched:
                self.assertEqual(before[l['id']],(l['image'],l['fingerprint']))

    def test_synthesis_preserves_thin_strokes_holes_and_corners_across_scales(self):
        from PIL import ImageDraw
        from scipy.ndimage import binary_fill_holes, label
        from regions import rasterize_coverage
        def topology(pixels):
            return label(pixels, np.ones((3,3)))[1], label(binary_fill_holes(pixels) & ~pixels)[1]
        for size in (96,384):
            y,x = np.mgrid[:size,:size]/size
            radius = (x-.5)**2 + 1.6*(y-.5)**2
            masks = {'ring': (radius < .17) & (radius > .09),
                     'stroke': (abs(y-.15-.65*x) < 1.6/size) & (x>.05) & (x<.95),
                     'dots': ((x-.25)**2+(y-.5)**2<.01) | ((x-.75)**2+(y-.5)**2<.01)}
            star = Image.new('1',(size,size))
            angle = np.arange(10)*np.pi/5
            r = np.resize([.44,.15],10)
            ImageDraw.Draw(star).polygon(list(zip(size*(.5+r*np.sin(angle)),size*(.5-r*np.cos(angle)))),fill=1)
            masks['star'] = np.asarray(star,dtype=bool)
            for name, mask in masks.items():
                with self.subTest(name=name,size=size):
                    shape = trace_region(mask,mask,'a',is_alpha=True,compact=True,synthesize=True)
                    drawn = np.asarray(rasterize_coverage(shape,(size,size)))>=128
                    self.assertEqual(topology(mask),topology(drawn))
                    self.assertGreater((mask & drawn).sum() / (mask | drawn).sum(), .94)
                    if name=='stroke':
                        self.assertEqual(sum(len(c['vertices']) for c in shape['contours']),4)

    def test_synthesized_ellipse_ignores_raster_jitter(self):
        from regions import rasterize_coverage
        y,x = np.mgrid[:280,:640]
        ellipse = np.hypot((x-320)/285, (y-140)/101)
        mask = ellipse < 1 + .005*np.sin(x*.76)
        shape = trace_region(mask, mask, 'ellipse', is_alpha=True, compact=True, synthesize=True)
        self.assertEqual(len(shape['contours']), 1)
        vertices = shape['contours'][0]['vertices']
        self.assertLessEqual(len(vertices), 12)
        for v in vertices:
            left = np.array([v['x']-v['inX'],v['y']-v['inY']])
            right = np.array([v['outX']-v['x'],v['outY']-v['y']])
            self.assertGreater(left @ right, .999*np.linalg.norm(left)*np.linalg.norm(right))
        fit = np.asarray(rasterize_coverage(shape,(640,280))) >= 128
        self.assertGreater((fit & mask).sum() / (fit | mask).sum(), .98)

    def test_separate_edits_skip_tiles_between_islands(self):
        import copy
        from curve_tiles import changed_tiles
        def square(x):
            return dict(vertices=[dict(x=a, y=b, inX=a, inY=b, outX=a, outY=b)
                                  for a,b in [(x,20),(x+40,20),(x+40,60),(x,60)]])
        before = dict(contours=[square(50), square(950)])
        after = copy.deepcopy(before)
        for loop in after['contours']:
            loop['vertices'][0]['outY'] += 3
        self.assertEqual(changed_tiles(before, after, (1024,256)),
                         [(0,0,256,256),(768,0,256,256)])

    def test_dirty_tiles_match_full_render_for_cubic_changes_and_deleted_hole(self):
        import copy
        from curve_tiles import changed_tiles
        engine_dir = tempfile.TemporaryDirectory()
        self.addCleanup(engine_dir.cleanup)
        engine = Engine(engine_dir.name)
        source = engine.source_layer(Image.new("RGBA",(1100,800),(120,80,40,190)), "original","Original")
        def contour(coords):
            return dict(vertices=[dict(x=x,y=y,inX=x,inY=y,outX=x,outY=y) for x,y in coords])
        outer = contour([(0,0),(255,0),(280,0),(550,0),(1090,0),(1090,790),(0,790)])
        hole = contour([(482,295),(672,310),(650,425),(490,400)])
        layer = dict(source,id="piece",vectorSource=source,layerOutline=dict(edited=True,contours=[outer,hole]))
        doc = dict(layers=[source,layer])
        engine.render_workspace_piece(doc,layer)
        for edit in ("handle","anchor","delete hole"):
            previous = dict(layerId=layer["id"],image=layer["image"],frame=(0,0,1100,800),outline=copy.deepcopy(layer["layerOutline"]))
            if edit=="handle": outer["vertices"][1]["outY"]+=40
            elif edit=="anchor":
                hole["vertices"][0]["x"]+=25.375
                hole["vertices"][0]["y"]-=12.5
            else: layer["layerOutline"]["contours"].remove(hole)
            tiles=changed_tiles(previous["outline"],layer["layerOutline"],(1100,800))
            self.assertTrue(0<len(tiles)<20)
            self.assertTrue(engine.render_edited_tiles(doc,layer,previous))
            with Image.open(engine.path(layer["image"])) as rendered: tiled=rendered.tobytes()
            engine.render_workspace_piece(doc,layer)
            with Image.open(engine.path(layer["image"])) as rendered: self.assertEqual(tiled==rendered.tobytes(),True,edit)
        previous["image"]="stale.png"
        self.assertFalse(engine.render_edited_tiles(doc,layer,previous))

    def test_cast_shadow_is_separate_and_extends_only_under_the_caster(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root)
            art = Image.new('RGBA', (32, 24), (150, 158, 112, 255))
            art.paste((175, 62, 18, 255), (3, 2, 20, 10))
            art.paste((98, 103, 72, 255), (6, 10, 18, 14))
            source = engine.source_layer(art, 'source', 'Artwork')
            doc = dict(version=1, name='Figure', width=32, height=24, layers=[source], promptLists=[],
                       connections=[], outputs=[], results=[], hasProcessed=False, outputStale=False,
                       threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(doc)
            def mask(name, box):
                path = root / (name + '.png')
                image = Image.new('L', art.size)
                image.paste(255, box)
                image.save(path)
                return path
            head = engine.copy_workspace_pixels(doc, mask('head', (0, 0, 32, 24)), 'source', 'Head')
            hair = engine.copy_workspace_pixels(doc, mask('hair', (3, 2, 20, 10)), head['id'], 'Hair')
            engine.set_workspace_filler(doc, head['id'], occluder_id=hair['id'])
            settings = dict(litRgb=[150, 158, 112], shadeRgb=[98, 103, 72])
            shadow = engine.separate_workspace_shadow(doc, head['id'], 'Shadow',
                mask('shadow', (6, 10, 18, 14)), None, settings)
            saved = root / 'shadow.cuttr'
            engine.save(doc, saved)
            doc = engine.load(saved)
            source, head, shadow, hair = doc['layers']
            def pixels(layer):
                with Image.open(engine.path(layer['image'])) as opened:
                    return opened.convert('RGBA')
            self.assertEqual(pixels(head).getpixel((8, 12)), (150, 158, 112, 255))
            overlay = pixels(shadow)
            self.assertEqual(overlay.getpixel((8, 12)), overlay.getpixel((8, 6)))
            self.assertEqual(overlay.getpixel((22, 18))[3], 0)
            self.assertEqual(Image.alpha_composite(pixels(head), overlay).getpixel((8, 12)), art.getpixel((8, 12)))
            self.assertEqual(pixels(hair).getpixel((5, 4)), art.getpixel((8, 6)))
            self.assertEqual(pixels(source).tobytes(), art.tobytes())
            engine.set_workspace_filler(doc, shadow['id'], enabled=False)
            self.assertEqual(pixels(shadow).getpixel((8, 6))[3], 0)
            self.assertEqual(pixels(shadow).getpixel((8, 12)), overlay.getpixel((8, 12)))

    def test_fractional_cut_and_filler_preserve_color_and_source_alpha(self):
        from layer_workspace import LayerWorkspace
        from PIL import ImageChops
        engine = LayerWorkspace()
        def rectangle(left, top, right, bottom):
            return dict(vertices=[dict(x=x, y=y, inX=x, inY=y, outX=x, outY=y)
                                  for x, y in ((left, top), (right, top), (right, bottom), (left, bottom))])
        shape = dict(contours=[rectangle(0, 0, 5.25, 4), rectangle(1, 1, 2, 2)])
        coverage = engine.workspace_curve_mask(shape, (20, 30), (20, 30, 8, 6))
        self.assertEqual(np.asarray(coverage)[1].tolist(), [255, 0, 255, 255, 255, 64, 0, 0])
        color = (206, 93, 42)
        art = Image.new('RGBA', coverage.size, (*color, 160))
        cut = engine.mask_source_pixels(art, coverage)
        other = engine.mask_source_pixels(art, ImageChops.invert(coverage))
        self.assertEqual(cut.getpixel((5, 2)), (*color, 40))
        self.assertEqual(other.getpixel((5, 2)), (*color, 120))
        silhouette = np.asarray(coverage)
        solid = Image.new('RGBA', coverage.size)
        solid.putpixel((4, 3), (*color, 255))
        layer = dict(left=20, top=30, layerOutline=shape)
        edge = engine.workspace_outline_edge(layer, (20, 30, 8, 6))
        fill = engine.apply_workspace_fill(solid, silhouette, np.zeros_like(silhouette), True, outline_edge=edge)
        self.assertEqual(fill.getpixel((5, 2)), (*color, 64))
        self.assertEqual(fill.getpixel((1, 1)), (0, 0, 0, 0))

    def test_simplifying_a_dense_edge_preserves_corners_and_tiny_holes(self):
        area = np.zeros((44, 320), dtype=bool)
        area[2:42, 2:318] = True
        area[12:14, 12:14] = False
        region = trace_region(area, area, 'figure', is_alpha=True, max_span=8)
        original_count = sum(len(c['vertices']) for c in region['contours'])
        simplify_outline(region)
        self.assertEqual(len(region['contours']), 2)
        self.assertLess(sum(len(c['vertices']) for c in region['contours']), original_count // 2)
        from regions import rasterize
        np.testing.assert_array_equal(np.asarray(rasterize(region, (320, 44))) >= 128, area)

    def test_carve_island_cutoff_and_directional_names(self):
        pixels = np.zeros((60, 60), dtype=bool)
        pixels[1:21, 1:21] = True
        pixels[40:44, 1:6] = True  # Exactly 5% of 400 pixels.
        pixels[40:43, 40:46] = True
        islands = carve_islands(pixels, 5)
        self.assertEqual([name for name, _ in name_carve_islands(islands, 'Eye')], ['Eye_up', 'Eye_down'])
        names = [name for name, _ in name_carve_islands(carve_islands(pixels.T, 5), 'Eye')]
        self.assertEqual(names, ['Eye_left', 'Eye_right'])
        names = [name for name, _ in name_carve_islands(carve_islands(pixels, 0), 'Eye')]
        self.assertEqual(len(set(names)), 3)
        self.assertEqual(len(carve_islands(pixels, 5.1)), 1)

    def test_nested_carved_islands_render_separately_after_save(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root)
            art = Image.new('RGBA', (40, 40), (50, 80, 90, 160))
            layer = engine.source_layer(art, 'image', 'Artwork')
            doc = dict(version=1, name='Figure', width=40, height=40, layers=[layer],
                       promptLists=[], connections=[], outputs=[], results=[], hasProcessed=False,
                       outputStale=False, threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(doc)
            mask = Image.new('L', art.size)
            mask.paste(255, (5, 5, 35, 35))
            mask.paste(0, (10, 10, 30, 30))
            path = root / 'ring.png'
            mask.save(path)
            pieces = engine.carve_workspace_layer(doc, 'image', 'Piece', filename=path)
            self.assertEqual(len(pieces), 2)
            saved = root / 'pieces.cuttr'
            engine.save(doc, saved)
            fresh = Engine(root / 'fresh')
            reopened = fresh.load(saved)
            coverage = np.zeros((40, 40), dtype=int)
            for created, restored in zip(pieces, reopened['layers'][1:]):
                with Image.open(engine.path(created['image'])) as a, Image.open(fresh.path(restored['image'])) as b:
                    self.assertEqual(a.tobytes(), b.tobytes())
                    x, y = restored['left'], restored['top']
                    coverage[y:y+b.height, x:x+b.width] += np.asarray(b.getchannel('A')) > 0
            np.testing.assert_array_equal(coverage, np.asarray(mask) == 0)

    def test_repeat_split_preserves_pixels_and_saves_outlines_beyond_alpha(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root)
            rgba = np.zeros((24, 40, 4), dtype=np.uint8)
            rgba[3:21, 2:37] = (120, 45, 80, 161)
            rgba[8:16, 8:16, 3] = 0
            image = Image.fromarray(rgba)
            layer = engine.source_layer(image, 'start', 'Figure')
            document = dict(version=1, name='Figure', width=40, height=24, layers=[layer],
                            promptLists=[], connections=[], outputs=[], results=[], hasProcessed=False,
                            outputStale=False, threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(document)
            initial_outline = layer['layerOutline']
            self.assertTrue(initial_outline['contours'])
            # Build a legacy split archive with backing art but no initial-image rows.
            document['layerFolders'].clear()
            layer.pop('isInitialImage')
            layer.pop('folderId')

            def split(target, name, right):
                shape = np.zeros((target['height'], target['width']), dtype=bool)
                shape[:, :right] = True
                region = trace_region(shape, np.ones_like(shape), target['id'], name, 'manual:' + name)
                for contour in region['contours']:
                    for vertex in contour['vertices']:
                        for key in ('x', 'inX', 'outX'):
                            vertex[key] -= 4
                document['sourceRegions'] = [region]
                engine.split_workspace_layer(document, {'layerId': target['id']}, 0)
                return next(piece for piece in document['layers'] if piece['name'] == name)

            left = split(layer, 'Left', 25)
            self.assertEqual(len(document['layers']), 3)
            self.assertLess(region_bounds(left['layerOutline'])[0], 0)
            second = split(left, 'Hand', 14)
            self.assertEqual(len(document['layers']), 5)
            self.assertTrue(left['isLatent'] and layer['isLatent'])
            self.assertEqual(second['vectorParentId'], left['id'])
            printable = [l for l in document['layers'] if not l.get('isLatent')]
            self.assertEqual(len({l['backing']['image'] for l in printable}), 1)

            projected = np.zeros_like(rgba)
            owners = np.zeros(rgba.shape[:2], dtype=np.uint8)
            for piece in printable:
                with Image.open(engine.path(piece['image'])) as opened:
                    pixels = np.asarray(opened.convert('RGBA'))
                y, x = piece['top'], piece['left']
                region = np.s_[y:y+piece['height'], x:x+piece['width']]
                present = pixels[:, :, 3] > 0
                projected[region][present] = pixels[present]
                owners[region] += present
            self.assertTrue(np.array_equal(owners, rgba[:, :, 3] > 0))
            self.assertTrue(np.array_equal(projected[owners > 0], rgba[owners > 0]))

            vertex = second['layerOutline']['contours'][0]['vertices'][0]
            vertex['x'] = -20
            second['layerOutline']['edited'] = True
            engine.edit_workspace_outline(document, second['id'])
            project = root / 'saved.cuttr'
            engine.save(document, project)
            reopened = Engine(root / 'new-session')
            loaded = reopened.open_layer_workspace(reopened.load(project))
            self.assertEqual(loaded['layers'][-1]['layerOutline'], second['layerOutline'])
            for masked in (False, True):
                loaded['exportWithMask'] = masked
                output = root / 'working.psd'
                printable = [l for l in loaded['layers'] if not l.get('isLatent') and l['hasPixels']]
                self.assertEqual(reopened.export(loaded, output)['layers'], len(printable))
                psd = PSDImage.open(output)
                exported = [entry for entry in psd.descendants() if not entry.is_group()]
                self.assertCountEqual([entry.name for entry in exported], [piece['name'] for piece in printable])
                self.assertTrue(all(layer.has_mask() == masked for layer in exported))
                self.assertTrue(any(l.get('isInitialImage') for l in loaded['layers']))

            hand, below = loaded['layers'][-1], loaded['layers'][-2]
            merged = reopened.merge_workspace_layers(loaded, dict(selectedId=hand['id'], belowId=below['id']))
            self.assertEqual(len([l for l in merged['layers'] if not l.get('isInitialImage') and not l.get('isLatent')]), 2)
            self.assertEqual(merged['layers'][-1]['name'], 'Hand')
            self.assertLess(region_bounds(merged['layers'][-1]['layerOutline'])[0], 0)

    def test_fill_uses_local_color_and_preserves_the_occluding_piece(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root)
            skin, hair_color = (100, 130, 62, 255), (229, 103, 32, 255)
            image = Image.new('RGBA', (32, 24), skin)
            image.paste(hair_color, (8, 4, 24, 16))
            root_layer = engine.source_layer(image, 'base', 'Artwork')
            document = dict(version=1, name='Figure', width=32, height=24, layers=[root_layer],
                            promptLists=[], connections=[], outputs=[], results=[], hasProcessed=False,
                            outputStale=False, threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(document)
            complete = root / 'head.png'
            Image.new('L', image.size, 255).save(complete)
            head = engine.copy_workspace_pixels(document, complete, root_layer['id'], 'Head')
            mask = Image.new('L', image.size)
            mask.paste(255, (8, 4, 24, 16))
            selected = root / 'hair.png'
            mask.save(selected)
            hair = engine.copy_workspace_pixels(document, selected, head['id'], 'Hair')
            engine.set_workspace_filler(document, head['id'], occluder_id=hair['id'])

            def sample(layer, x, y):
                with Image.open(engine.path(layer['image'])) as pixels:
                    return pixels.getpixel((x - layer['left'], y - layer['top']))

            self.assertEqual(sample(root_layer, 10, 8), hair_color)
            self.assertEqual(sample(hair, 10, 8), hair_color)
            self.assertEqual(sample(head, 10, 8), skin)
            self.assertEqual(head['fillerOutline']['contours'], head['layerOutline']['contours'])

            for contour in hair['layerOutline']['contours']:
                for vertex in contour['vertices']:
                    if vertex['x'] == 0:
                        for k in ('x', 'inX', 'outX'):
                            vertex[k] += 5
            hair['layerOutline']['edited'] = True
            engine.edit_workspace_outline(document, hair['id'])
            self.assertEqual(sample(head, 10, 8), hair_color)
            self.assertEqual(sample(head, 18, 8), skin)
            self.assertEqual(sample(hair, 18, 8), hair_color)
            saved = root / 'filled.cuttr'
            engine.save(document, saved)
            with zipfile.ZipFile(saved) as archive:
                self.assertFalse(any(name.startswith('renders/') for name in archive.namelist()))
            loaded = engine.load(saved)
            self.assertEqual(sample(loaded['layers'][1], 18, 8), skin)
            self.assertEqual(sample(loaded['layers'][2], 18, 8), hair_color)

            scalp = Image.new('L', image.size)
            scalp.paste(255, (5, 2, 20, 20))
            scalp.save(selected)
            engine.set_workspace_filler(document, head['id'], filename=selected, occluder_id=hair['id'], full_silhouette=True)
            self.assertEqual(sample(head, 18, 8)[3], 255)
            self.assertEqual(sample(head, 22, 8), (0, 0, 0, 0))
            self.assertEqual(sample(hair, 22, 8), hair_color)
            self.assertEqual(sample(head, 30, 8), (0, 0, 0, 0))

    def test_opening_older_divide_links_coincident_anchors_for_mcp_edits(self):
        from mask_mcp import move_layer_vertices

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root)
            artwork = Image.new('RGBA', (32, 24), (129, 70, 32, 255))
            source = engine.source_layer(artwork, 'base', 'Artwork')
            document = dict(version=1, name='Figure', width=32, height=24, layers=[source],
                            promptLists=[], connections=[], outputs=[], results=[], hasProcessed=False,
                            outputStale=False, threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(document)
            selection = Image.new('L', artwork.size)
            selection.paste(255, (0, 0, 16, 24))
            mask = root / 'division.png'
            selection.save(mask)
            left, right = engine.divide_workspace_layer(document, source['id'], 'Left', 'Right', filename=mask)

            def at(layer, point):
                return next(v for v, _ in edges(layer) if canvas_point(layer, v) == point)

            first = at(left, (16, 0))
            self.assertEqual(first['junctionId'], at(right, (16, 0))['junctionId'])
            self.assertNotIn('junctionId', at(right, (32, 0)))

            # Simulate the project format before Divide recorded shared anchors.
            for layer in (left, right):
                layer.pop('divideTrace')
                for vertex, _ in edges(layer):
                    vertex.pop('junctionId', None)
                    vertex.pop('seamId', None)
                    vertex.pop('seamReverse', None)
            images = [layer['fingerprint'] for layer in (left, right)]
            project = root / 'legacy-division.cuttr'
            engine.save(document, project)
            edited = move_layer_vertices(str(project), str(root), left['id'],
                                         [dict(id=first['id'], x=20.25, y=0)])
            old = engine.load(project)
            reopened = engine.open_layer_workspace(engine.load(edited['path']))
            _, left, right = reopened['layers']
            first, second = at(left, (20.25, 0)), at(right, (20.25, 0))
            self.assertEqual(first['junctionId'], second['junctionId'])
            self.assertEqual(at(left, (16, 24))['junctionId'], at(right, (16, 24))['junctionId'])
            self.assertEqual(at(old['layers'][1], (16, 0))['id'], first['id'])
            self.assertNotEqual(left['fingerprint'], images[0])
            self.assertNotEqual(right['fingerprint'], images[1])

    def test_editing_one_linked_outline_regenerates_both_sides(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root)
            image = Image.new('RGBA', (32, 24), (129, 70, 32, 255))
            root_layer = engine.source_layer(image, 'base', 'Artwork')
            document = dict(version=1, name='Figure', width=32, height=24, layers=[root_layer],
                            promptLists=[], connections=[], outputs=[], results=[], hasProcessed=False,
                            outputStale=False, threshold=.25, graphZoom=1, graphX=0, graphY=0)
            engine.open_layer_workspace(document)
            parts = []
            for name, x in (('Head', 0), ('Body', 16)):
                selection = Image.new('L', image.size)
                selection.paste(255, (x, 0, x + 16, 24))
                file = root / (name + '.png')
                selection.save(file)
                parts.append(engine.copy_workspace_pixels(document, file, 'base', name))
            head, body = parts
            engine.set_workspace_filler(document, body['id'])
            filler = [(canvas_point(body, v), canvas_point(body, v, 'inX', 'inY'), canvas_point(body, v, 'outX', 'outY'))
                      for contour in body['fillerOutline']['contours'] for v in contour['vertices']]

            def edge_at_boundary(layer):
                return next((a, b) for a, b in edges(layer) if a['x'] + layer['left'] == b['x'] + layer['left'] == 16)

            a, b = edge_at_boundary(head)
            c, d = edge_at_boundary(body)
            engine.link_workspace_edge(document, dict(layerId=head['id'], vertexId=a['id'],
                                                       targetLayerId=body['id'], targetVertexId=c['id']))
            self.assertEqual(a['seamId'], c['seamId'])
            self.assertNotEqual(a['seamReverse'], c['seamReverse'])
            upper = min((a, b), key=lambda v: v['y'])
            counterpart = min((c, d), key=lambda v: v['y'])
            for key in ('x', 'inX', 'outX'):
                upper[key] += 4
            head['layerOutline']['edited'] = True
            engine.edit_workspace_outline(document, head['id'])
            self.assertEqual(canvas_point(head, upper), canvas_point(body, counterpart))
            self.assertEqual(filler, [(canvas_point(body, v), canvas_point(body, v, 'inX', 'inY'),
                                       canvas_point(body, v, 'outX', 'outY'))
                                      for contour in body['fillerOutline']['contours'] for v in contour['vertices']])

            def alpha_at(layer, x, y):
                with Image.open(engine.path(layer['image'])) as pixels:
                    return pixels.crop((x - layer['left'], y - layer['top'],
                                        x - layer['left'] + 1, y - layer['top'] + 1)).getpixel((0, 0))[3]

            # The Body filler spans its initial outline and can be disabled
            # independently for checking the transfer of opaque cut pixels.
            engine.set_workspace_filler(document, body['id'], enabled=False)
            self.assertEqual((alpha_at(head, 17, 1), alpha_at(body, 17, 1)), (255, 0))
            self.assertEqual((alpha_at(head, 17, 22), alpha_at(body, 17, 22)), (0, 255))
            project = root / 'linked.cuttr'
            engine.save(document, project)
            loaded = engine.load(project)
            self.assertEqual(sum(bool(a.get('seamId')) for layer in loaded['layers'] for a, b in edges(layer)), 2)

if __name__ == '__main__':
    unittest.main()
