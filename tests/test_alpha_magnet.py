import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))
from alpha_magnet import AlphaMagnet
from mask_mcp import read_source
from worker import Engine


def rectangle(l,t,r,b):
    pts=[(l,t),(r,t),(r,b),(l,b)]
    return dict(vertices=[dict(id=str(i),x=x,y=y,inX=x,inY=y,outX=x,outY=y,edgeKind='alpha')
                          for i,(x,y) in enumerate(pts)])


class AlphaMagnetTests(unittest.TestCase):
    def test_matched_span_reuses_the_original_cubic_handles(self):
        source=rectangle(20,30,180,120)
        a,b=source['vertices'][:2]
        a.update(outX=58,outY=4)
        b.update(inX=132,inY=12)
        import copy
        selected=copy.deepcopy(source)
        for v in selected['vertices']:
            for key in ('y','inY','outY'):
                v[key]+=5
        result,count=AlphaMagnet(dict(contours=[source]),15).align(
            dict(contours=[selected]),(0,0),np.ones((150,210),bool))
        self.assertGreater(count,0)
        v,w=result['contours'][0]['vertices'][:2]
        np.testing.assert_allclose([v['x'],v['y'],v['outX'],v['outY'],w['inX'],w['inY'],w['x'],w['y']],
                                   [20,30,58,4,132,12,180,30])

    def test_long_span_between_anchors_and_internal_seam(self):
        src=dict(contours=[rectangle(20,20,180,120)])
        visible=np.zeros((140,200),bool);visible[20:120,20:180]=True
        magnet=AlphaMagnet(src,15)
        mask=Image.new('L',(200,140))
        ImageDraw.Draw(mask).rectangle((51,25,139,74),fill=255)
        out=np.asarray(magnet.expand(mask,visible,1))>0
        self.assertTrue(out[20:26,65:128].all())
        self.assertFalse(out[75:,80].any())
        self.assertFalse(out[:20].any())
        geometry,_=magnet.align(dict(contours=[rectangle(51,25,140,75)]),(0,0),visible)
        a,b=geometry['contours'][0]['vertices'][:2]
        self.assertAlmostEqual(a['y'],20)
        self.assertAlmostEqual(b['y'],20)

    def test_respects_radius_and_a_transparent_gap(self):
        source=dict(contours=[rectangle(20,12,175,104)])
        visible=np.ones((140,200),bool)
        mask=dict(contours=[rectangle(50,27,135,80)])
        self.assertEqual(AlphaMagnet(source,14).align(mask,(0,0),visible)[1],0)
        visible[17:23]=False
        self.assertEqual(AlphaMagnet(source,15).align(mask,(0,0),visible)[1],0)

    def test_divide_owns_the_original_alpha_and_saves_radius(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp);art=Image.new('RGBA',(180,140))
            ImageDraw.Draw(art).rectangle((20,20,159,119),fill=(160,90,35,255))
            ImageDraw.Draw(art).line((20,19,159,19),fill=(160,90,35,32))
            art.save(root/'art.png')
            m=Image.new('L',art.size);ImageDraw.Draw(m).rectangle((32,25,129,75),fill=255);m.save(root/'m.png')
            e=Engine(root/'work');d=e.open_layer_workspace(read_source(e,str(root/'art.png')))
            part,_=e.divide_workspace_layer(d,'image','Head','Body',filename=root/'m.png',alpha_magnet_px=15)
            with Image.open(e.path(part['image'])) as cropped:
                self.assertEqual(cropped.getpixel((75-part['left'],19-part['top'])),(160,90,35,32))
            self.assertEqual(d['recipeSteps'][-1]['alphaMagnetPx'],15)
            self.assertEqual(part['divideTrace']['alphaMagnetPx'],15)

    def test_multi_part_snap_keeps_a_siblings_named_pixels(self):
        from multi_division import divide_model
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp);art=Image.new('RGBA',(180,140))
            ImageDraw.Draw(art).rectangle((20,20,159,119),fill='brown')
            art.save(root/'art.png')
            parts=[]
            for name,box in [('A',(40,25,130,80)),('B',(70,20,85,23))]:
                m=Image.new('L',art.size);ImageDraw.Draw(m).rectangle(box,fill=255)
                path=root/(name+'.png');m.save(path);parts.append(dict(name=name,path=str(path)))
            e=Engine(root/'work');d=e.open_layer_workspace(read_source(e,str(root/'art.png')))
            layers,_=divide_model(e,d,'image',parts,'Rest',alpha_magnet_px=15)
            for l,x in [(layers[0],60),(layers[1],78)]:
                with Image.open(e.path(l['image'])) as cropped:
                    self.assertEqual(cropped.getpixel((x-l['left'],21-l['top']))[3],255)
            self.assertEqual(d['recipeSteps'][-1]['alphaMagnetPx'],15)
