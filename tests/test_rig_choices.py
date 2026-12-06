import copy
import tempfile
import unittest
from pathlib import Path
import sys
import numpy as np
from PIL import Image,ImageDraw
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))
from mask_mcp import full_head_and_body_extraction,read_source
from worker import Engine
from face_extract import cut_brows_from_surface
from joint_cushions import append_fill_group
from multi_division import divide_model


class RigChoiceTests(unittest.TestCase):
    def test_blur_scales_each_group_about_its_own_center(self):
        from PIL import ImageChops,ImageFilter
        def rectangle(left,top,right,bottom,group,blur):
            return dict(fillGroup=group,alphaBoxBlur=blur,vertices=[
                dict(x=x,y=y,inX=x,inY=y,outX=x,outY=y)
                for x,y in [(left,top),(right,top),(right,bottom),(left,bottom)]])
        with tempfile.TemporaryDirectory() as work:
            e=Engine(work)
            geometry=dict(contours=[rectangle(20,20,120,100,0,10),rectangle(160,20,200,60,1,0)])
            original=copy.deepcopy(geometry)
            frame=(0,0,240,130)
            mask=e.workspace_fill_mask(geometry,(0,0),frame)
            core=Image.new('L',frame[2:])
            core.paste(255,(25,24,115,96))
            expected=ImageChops.lighter(core,core.filter(ImageFilter.BoxBlur(10)).point(lambda v:min(255,2*v)))
            expected.paste(255,(160,20,200,60))
            np.testing.assert_array_equal(np.asarray(mask),np.asarray(expected))
            self.assertEqual(geometry,original)

    def test_choice_precedes_open_and_no_leaves_head_whole(self):
        self.assertEqual(full_head_and_body_extraction('not opened','','image')['field'],'detailed_head')
        with tempfile.TemporaryDirectory() as work:
            root=Path(work)
            art=root/'figure.png';Image.new('RGBA',(40,60),'tan').save(art)
            def mask(name,box):
                p=root/(name+'.png');x,y,r,b=box;Image.new('L',(r-x,b-y),255).save(p)
                return dict(path=str(p),bounds=box)
            body=dict(parts=[dict(name='Shorts',**mask('shorts',(0,42,40,60)))],
                      remainder='Torso',joints=[],held_items=[],articulate_digits=False,digits=[])
            out=full_head_and_body_extraction(str(art),work,'image',head_mask=mask('head',(0,0,40,20)),
                                              body=body,detailed_head=False)
            engine=Engine(root/'verify');doc=engine.open_layer_workspace(read_source(engine,out['path']))
            head=engine.workspace_split_target(doc,out['head_id'])
            self.assertEqual(head['name'],'Head')
            self.assertFalse(head.get('isLatent') or head.get('reconstructions') or head.get('browCutout'))
            self.assertFalse(any(s['target']['id']==head['id'] for s in doc['recipeSteps']))
            self.assertEqual(set(out['body']),{'Shorts','Torso'})

    def test_separate_alpha_group_and_actual_brow_cut(self):
        with tempfile.TemporaryDirectory() as work:
            root=Path(work);eng=Engine(root/'session')
            im=Image.new('RGBA',(84,64),'tan');draw=ImageDraw.Draw(im);draw.rectangle((12,9,23,14),fill='black')
            im.save(root/'head.png')
            doc=eng.open_layer_workspace(read_source(eng,str(root/'head.png')))
            Image.new('L',(42,64),255).save(root/'left.png')
            pieces,_=divide_model(eng,doc,'image',[dict(name='Face',path=str(root/'left.png'),bounds=(0,0,42,64))],'Other')
            face=pieces[0]
            box=(12,9,24,15);mask=Image.new('L',(12,6),255)
            self.assertTrue(cut_brows_from_surface(eng,doc,face,mask,box))
            pad=Image.new('L',(18,18),255)
            g=append_fill_group(eng,doc,face,pad,(34,24,52,42),0)
            eng.update_workspace_cuts(doc,{face['id']})
            def mask_pixels():
                return np.asarray(eng.workspace_fill_mask(face['fillerOutline'],(face['left'],face['top']),(0,0,84,64)))
            hard=mask_pixels().copy()
            with Image.open(eng.path(face['image'])) as opened: original=opened.convert('RGBA').getpixel((20-face['left'],34-face['top']))
            eng.set_fill_group_blur(doc,face['id'],g,3)
            soft=mask_pixels()
            self.assertEqual(soft[32,46],255)
            self.assertLess(soft[24,51],hard[24,51])
            self.assertGreater(int(soft[32,53]),int(hard[32,53]))
            self.assertTrue(np.array_equal(soft[:18],hard[:18]))
            crop = eng.workspace_fill_mask(face['fillerOutline'],(face['left'],face['top']),(41,22,16,24))
            np.testing.assert_array_equal(np.asarray(crop),soft[22:46,41:57])
            eng.set_fill_group_blur(doc,face['id'],g,0)
            np.testing.assert_array_equal(mask_pixels(),hard)
            eng.set_fill_group_blur(doc,face['id'],g,3)
            with Image.open(eng.path(face['image'])) as opened:self.assertEqual(original,opened.getpixel((20-face['left'],34-face['top'])))
            detail=copy.deepcopy(face);detail.pop('fillerOutline',None)
            pixel=Image.new('RGBA',(84,64),'white')
            self.assertEqual(eng.cut_coverage(detail,(0,0,84,64),pixel,True).getpixel((17,12)),0)
            eng.save(doc,root/'out.cuttr')
            fresh=Engine(root/'loaded');loaded=fresh.load(root/'out.cuttr')
            final=fresh.workspace_split_target(loaded,face['id'])
            self.assertTrue(final['browCutout']['contours'])
            self.assertEqual({c.get('alphaBoxBlur',0) for c in final['fillerOutline']['contours'] if c.get('fillGroup',0)==g},{3})
