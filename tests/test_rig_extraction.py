import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image
from psd_tools import PSDImage

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from mask_mcp import read_source
from rig_extraction import articulated_division, assess_body, hair_stage, validate_body_joints
from worker import Engine


class RigExtractionTest(unittest.TestCase):
    def test_held_item_requires_separate_item_and_grip_cuts(self):
        body = dict(parts=[dict(name='Front hand with phone')],remainder='Torso',joints=[],
                    articulate_digits=False,held_items=[dict(name='Phone',holders=['Front hand'])])
        with self.assertRaisesRegex(ValueError,'own cut'):
            assess_body(body)
        body['parts'] = [dict(name='Front hand'),dict(name='Phone')]
        with self.assertRaisesRegex(ValueError,'Fill shape for Phone'):
            assess_body(body)
        body['parts'][1]['fill_shape'] = dict(path='phone-silhouette.png')
        assess_body(body)

    def test_hidden_scalp_supplies_brows_and_rendered_psd_alpha(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            source = root/'head.png'
            Image.new('RGBA',(48,40),'tan').save(source)
            scalp = root/'scalp.png'
            Image.new('RGBA',(48,40),'green').save(scalp)
            def mask(name, bounds):
                path = root/(name+'.png')
                x,y,r,b = bounds
                Image.new('L',(r-x,b-y),255).save(path)
                return dict(path=str(path),bounds=bounds)
            plan = dict(hair_mask=mask('hair',(0,0,48,14)),
                        scalp=dict(image=dict(path=str(scalp),bounds=(0,0,48,40)),
                                   left=mask('left',(6,5,16,8)),right=mask('right',(30,5,40,8))),
                        hair=dict(locks=[],final_fixed=True,final_forks=[]))
            engine = Engine(root/'assets')
            doc = engine.open_layer_workspace(read_source(engine,str(source)))
            head, brows, _ = hair_stage(engine,doc,'image',plan)
            owner = engine.workspace_split_target(doc,head)
            self.assertFalse(owner['reconstructions'][0]['visible'])
            with Image.open(engine.path(owner['image'])) as opened:
                self.assertEqual(opened.getpixel((8-owner['left'],6-owner['top']))[:3], (210,180,140))
            for key in brows['layers'].values():
                part = engine.workspace_split_target(doc,key)
                with Image.open(engine.path(part['image'])) as opened:
                    self.assertEqual(opened.getpixel((2,1)),(0,128,0,255))
            out = root/'head.psd'
            engine.export(doc,out)
            archive, = [l for l in PSDImage.open(out).descendants() if ' - Reconstruction ' in l.name]
            self.assertFalse(archive.visible)
            pixels = archive.topil().convert('RGBA')
            self.assertEqual(pixels.getpixel((8,6)),(0,128,0,255))
            self.assertEqual(pixels.getpixel((8,30))[3],0)

    def test_inventory_finds_missing_wrist_and_ankle(self):
        for middle, end in [('Front forearm', 'Front hand with phone'), ('Front calf', 'Front foot')]:
            plan = dict(parts=[dict(name=middle), dict(name=end)], remainder='Torso',
                        joints=[], articulate_digits=False)
            with self.assertRaisesRegex(ValueError, 'Measure the joint'):
                validate_body_joints(plan)
            plan['joints'].append(dict(owners=[middle, end]))
            validate_body_joints(plan)

    def test_pads_reach_both_owners_at_each_cut(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            source = root / 'limb.png'
            Image.new('RGBA', (120, 32), 'tan').save(source)
            mask = root / 'part.png'
            Image.new('L', (40, 32), 255).save(mask)
            engine = Engine(root / 'assets')
            doc = engine.open_layer_workspace(read_source(engine, str(source)))
            plan = dict(parts=[dict(name='Hand', path=str(mask), bounds=(0, 0, 40, 32)),
                               dict(name='Forearm', path=str(mask), bounds=(40, 0, 80, 32))],
                        remainder='Arm', joints=[
                            dict(owners=['Hand', 'Forearm'], cut=[(40, 0), (40, 31)], depth=9),
                            dict(owners=['Forearm', 'Arm'], cut=[(80, 0), (80, 31)], depth=9)])
            result = articulated_division(engine, doc, 'image', plan)
            engine.save(doc, root / 'articulated.cuttr')
            for name, points in [('Hand', [45]), ('Forearm', [35, 85]), ('Arm', [75])]:
                part = engine.workspace_split_target(doc, result[name])
                groups = {c.get('fillGroup',0) for c in part['fillerOutline']['contours']}
                self.assertEqual(len(groups), 1+len(points))
                with Image.open(engine.path(part['image'])) as opened:
                    for x in points:
                        self.assertGreater(opened.getpixel((x-part['left'], 16-part['top']))[3], 200)
