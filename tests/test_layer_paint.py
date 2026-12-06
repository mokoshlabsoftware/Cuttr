import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image
from psd_tools import PSDImage
from psd_tools.api.layers import Group, PixelLayer

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from layer_paint import edit_paint
from mask_mcp import read_source
from psd_export import ExportPSD
from worker import Engine


class LayerPaintTest(unittest.TestCase):
    def test_banded_export_matches_full_frame_composite(self):
        psd = ExportPSD.new('RGBA',(41,35))
        group = Group.new(psd,name='Face')
        PixelLayer.frompil(Image.new('RGBA',(30,24),(120,80,40,255)),group,left=2,top=4)
        PixelLayer.frompil(Image.new('RGBA',(19,20),(200,140,20,127)),group,left=13,top=9)
        hidden = PixelLayer.frompil(Image.new('RGBA',(41,35),'green'),psd)
        hidden.visible = False
        expected = psd.composite(color=(.1,.2,.3),alpha=1.0)
        psd.preview_pixel_budget = 41*5
        actual = psd.composite(color=(.1,.2,.3),alpha=1.0)
        self.assertEqual(actual.convert('RGBA').tobytes(),expected.convert('RGBA').tobytes())

    def test_registered_retouch_survives_rerender_visibility_export_and_reload(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root/'assets')
            art = root/'art.png'
            Image.new('RGBA',(72,48),'white').save(art)
            doc = engine.open_layer_workspace(read_source(engine,str(art)))
            mask = Image.new('L',(72,48))
            mask.paste(255,(24,12,48,36))
            mask.save(root/'mask.png')
            owner,_ = engine.divide_workspace_layer(doc,'image','Head','Body',filename=root/'mask.png',space='canvas')
            patch = dict(id='patch',visible=True,effects=[],image=engine.png(Image.new('RGBA',(4,4),'green'),'patches'),
                         width=4,height=4,left=27,top=18)
            owner['reconstructions'] = [patch]
            red = engine.png(Image.new('RGBA',(3,3),'red'),'stamps')
            def edit(action, target='patch', **options):
                return edit_paint(engine,doc,dict(layerId=owner['id'],attachmentId=target,action=action,**options))
            def pixel(x,y):
                with Image.open(engine.path(owner['image'])) as opened:
                    return opened.getpixel((x-owner['left'],y-owner['top']))
            edit('brush',stamp=red,x=4,y=6)
            self.assertEqual(pixel(5,7),(255,0,0,255))
            self.assertIsNone(owner.get('paint'))
            patch['visible'] = False
            engine.edit_workspace_effects(doc,owner['id'])
            self.assertEqual(pixel(5,7)[3],0)
            patch['visible'] = True
            patch['paintSelection'] = dict(x=4,y=6,width=2,height=3)
            edit('move',dx=8,dy=2)
            self.assertEqual(pixel(12,8),(255,0,0,255))
            self.assertEqual(pixel(4,6)[3],0)
            self.assertEqual(pixel(6,6),(255,0,0,255))
            edit('delete')
            self.assertEqual(pixel(12,8)[3],0)
            edit('erase',stamp=engine.png(Image.new('RGBA',(1,1),(0,0,0,128)),'stamps'),x=6,y=6)
            self.assertEqual(pixel(6,6)[3],127)
            edit('brush',target=None,stamp=red,x=27,y=18)
            self.assertEqual(pixel(27,18),(255,0,0,255))
            with Image.open(engine.path(owner['image'])) as opened:
                expected=opened.convert('RGBA')
            engine.save(doc,root/'paint.cuttr')
            reopened=Engine(root/'second')
            restored=reopened.open_layer_workspace(reopened.load(root/'paint.cuttr'))
            layer=next(l for l in restored['layers'] if l['id']==owner['id'])
            with Image.open(reopened.path(layer['image'])) as img:
                self.assertEqual(img.tobytes(),expected.tobytes())
            for separate in (False,True):
                out=root/f'paint-{separate}.psd'
                reopened.export(dict(restored,separateReconstructions=separate),out)
                psd=PSDImage.open(out)
                self.assertEqual(psd.composite().getpixel((27,18))[:3],(255,0,0))
                self.assertFalse(next(l for l in psd.descendants() if l.name=='Head - Reconstruction 1').visible)

            child_mask=Image.new('L',(72,48))
            child_mask.paste(255,(24,12,36,36))
            child_mask.save(root/'child.png')
            child,_=engine.divide_workspace_layer(doc,owner['id'],'Left','Right',filename=root/'child.png',space='canvas')
            blue=engine.png(Image.new('RGBA',(3,3),'blue'),'stamps')
            edit('brush',stamp=blue,x=32,y=20)
            child=next(l for l in doc['layers'] if l['id']==child['id'])
            with Image.open(engine.path(child['image'])) as opened:
                self.assertEqual(opened.getpixel((33-child['left'],21-child['top'])),(0,0,255,255))
            self.assertTrue(next(l for l in doc['layers'] if l['id']==owner['id'])['isLatent'])
            for masked in (False, True):
                out = root/f'latent-{masked}.psd'
                engine.export(dict(doc,exportWithMask=masked),out)
                archive, = [l for l in PSDImage.open(out).descendants() if l.name=='Head - Reconstruction 1']
                self.assertFalse(archive.visible)
                exported = archive.topil().convert('RGBA')
                self.assertEqual(exported.getpixel((27-archive.left,18-archive.top)), (0,128,0,255))
                self.assertEqual(exported.getpixel((6-archive.left,6-archive.top)), (255,0,0,127))
