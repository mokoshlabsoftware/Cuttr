import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image,ImageDraw

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))
from mask_mcp import detailed_mouth_extraction, read_source
from mouth_extraction import PARTS,divide_mouth
from worker import Engine


class MouthExtractionTest(unittest.TestCase):
    def test_registered_map_round_trip(self):
        with tempfile.TemporaryDirectory() as work:
            root=Path(work)
            source=root/'art.png'
            Image.new('RGBA',(60,38),'#d29784').save(source)
            mask=Image.new('L',(36,28))
            draw=ImageDraw.Draw(mask)
            for i,code in enumerate(PARTS):
                x,y=2+(i%4)*8,2+(i//4)*12
                draw.rectangle((x,y,x+6,y+9),fill=code)
            mask.save(root/'map.png')
            result=detailed_mouth_extraction(str(source),work,'image',
                dict(path=str(root/'map.png'),bounds=(12,5,48,33)))
            engine=Engine(str(root/'verify'))
            doc=engine.open_layer_workspace(read_source(engine,result['path']))
            self.assertTrue(set(PARTS.values())<=result['parts'].keys())
            for name in PARTS.values():
                layer=engine.workspace_split_target(doc,result['parts'][name])
                self.assertEqual(layer['name'],name)
                self.assertTrue(layer['layerOutline']['contours'] and layer['fillerOutline']['contours'])
            self.assertEqual(doc['recipeSteps'][-1]['operation'],'divideModel')

    def test_invalid_labels_leave_the_mouth_intact(self):
        with tempfile.TemporaryDirectory() as work:
            root=Path(work)
            engine=Engine(str(root/'session'))
            Image.new('RGBA',(20,16),'white').save(root/'art.png')
            doc=engine.open_layer_workspace(read_source(engine,str(root/'art.png')))
            Image.new('L',(20,16),42).save(root/'map.png')
            with self.assertRaisesRegex(ValueError,'unknown labels'):
                divide_mouth(engine,doc,'image',dict(path=str(root/'map.png')))
            self.assertEqual(len(doc['layers']),1)
