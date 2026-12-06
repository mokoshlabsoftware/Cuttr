import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image

sys.path.insert(0,str(Path(__file__).resolve().parents[1] / 'backend'))
from hair_strands import strand_name
from mask_mcp import hair_strand_extraction
from worker import Engine


class HairStrands(unittest.TestCase):
    def test_fill_precedes_next_pick_and_survives_reload(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            source = root / 'hair.png'
            art = Image.new('RGBA',(72,54),'maroon')
            art.paste('orange',(18,0,33,54))
            art.save(source)
            mask = root / 'lock.png'
            selection = Image.new('L',art.size)
            selection.paste(255,(18,0,33,54))
            selection.save(mask)
            def call(last,action,**kw):
                return hair_strand_extraction(last['path'],work,last['layer_id'],action,
                                              last.get('registration'),**kw)
            state = call(dict(path=str(source),layer_id='image'),'inspect')
            state = call(state,'start',movable_count=2)
            cut = call(state,'select',mask_path=str(mask))
            self.assertEqual(cut['remainder_island_count'],2)
            self.assertEqual(len(cut['remainder_layer_ids']),2)
            with self.assertRaisesRegex(ValueError,'current generation'):
                call(cut,'select',mask_path=str(mask))
            with self.assertRaisesRegex(ValueError,'current generation'):
                call(dict(cut,registration=state['registration']),'fill',no_fill=True)
            fill = call(cut,'fill',mask_path=str(mask))
            self.assertEqual(fill['phase'],'select')
            with Image.open(fill['snapshot']) as im:
                self.assertEqual(im.getpixel((25,26)),(128,0,0,255))
            selection = Image.new('L',art.size)
            selection.paste(255,(0,0,35,54))
            selection.save(mask)
            cut = call(fill,'select',mask_path=str(mask))
            final = call(cut,'fill',no_fill=True)
            self.assertEqual((final['phase'],final['motion']),('complete','fixed'))
            engine = Engine(root/'reopened')
            doc = engine.load(final['path'])
            layers = {l['name']:l for l in doc['layers']}
            for i,name in enumerate(('strandA','strandB')):
                self.assertEqual(layers[name]['hairMotion'],'movable')
                if i:
                    self.assertEqual(layers[name]['vectorParentId'],layers['hair-generation-1_right']['id'])
            self.assertEqual(layers['hair-generation-2']['hairMotion'],'fixed')
            self.assertTrue(layers['hair-generation-1_right']['fillerOutline']['contours'])
            old = hair_strand_extraction(final['path'],work,layers['hair-generation-1_right']['id'])
            self.assertEqual(old['phase'],'history')
            with Image.open(old['snapshot']) as im:
                self.assertEqual(im.getpixel((25,26)),(128,0,0,255))
            self.assertFalse(any(layer.get('reconstructions') for layer in doc['layers']))
            for name in ('strandB','hair-generation-2'):
                contour_groups=layers[name]['fillerOutline']['contours']
                self.assertTrue(any(c.get('fillGroup',0)>0 and c.get('alphaBoxBlur',0)>0 for c in contour_groups))
            self.assertIn('no-visible-fork',final['substrand_policy'])
            self.assertEqual(strand_name(27),'strandAA')

    def test_one_group(self):
        with tempfile.TemporaryDirectory() as work:
            path = Path(work)/'only.png'
            Image.new('RGBA',(32,32),'brown').save(path)
            for movable,fixed in ((0,True),(1,False)):
                start = hair_strand_extraction(str(path),work,'image')
                result = hair_strand_extraction(str(path),work,'image','start',start['registration'],
                                                movable_count=movable,fixed_base=fixed)
                self.assertEqual(result['phase'],'complete')
                self.assertEqual(result['motion'],'fixed' if fixed else 'movable')
