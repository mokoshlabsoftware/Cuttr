import copy
import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image
from psd_tools import PSDImage

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from common_area import configure, extrude, paired_edges
from mask_mcp import read_source
from worker import Engine
from workspace_edges import canvas_point, edges


class CommonAreaTests(unittest.TestCase):
    def test_only_approved_stitch_shares_source_pixels_after_reload(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            engine = Engine(root / 'assets')
            art = Image.new('RGBA', (80,60), (22,48,67,255))
            art.paste((186,152,91,255), (40,0,80,60))
            art.save(root / 'art.png')
            doc = engine.open_layer_workspace(read_source(engine,str(root / 'art.png')))
            mask = Image.new('L',art.size)
            mask.paste(255,(0,0,40,40))
            mask.save(root / 'cut.png')
            part, peer = engine.divide_workspace_layer(doc,'image','Foot','Rest',filename=root / 'cut.png')
            ownership = copy.deepcopy(part['vectorOwnership'])
            a,b,_ = next((a,b,p) for a,b,p in paired_edges(doc,part)
                         if canvas_point(part,a)[0] == canvas_point(part,b)[0] == 40)
            seam = a['seamId']
            ids = [a['id'],b['id']]

            def at(layer,x,y):
                with Image.open(engine.path(layer['image'])) as opened:
                    return opened.convert('RGBA').crop((x-layer['left'],y-layer['top'],
                        x-layer['left']+1,y-layer['top']+1)).getpixel((0,0))

            self.assertEqual(at(part,42,18)[3],0)
            with self.assertRaises(ValueError):
                configure(engine,doc,part['id'],ids,['another-limb'],8,4)
            with self.assertRaises(ValueError):
                configure(engine,doc,part['id'],ids,[seam],8,9)
            free = next(v for v,_ in edges(part) if canvas_point(part,v)==(0,0))
            with self.assertRaises(ValueError):
                configure(engine,doc,part['id'],[free['id']],[seam],8,4)
            configure(engine,doc,part['id'],ids,[seam],8,4)
            self.assertEqual(part['vectorOwnership'],ownership)
            self.assertEqual(at(part,42,18),at(peer,42,18))
            self.assertTrue(0 < at(part,46,18)[3] < 255)
            self.assertEqual(at(part,49,18)[3],0)
            self.assertEqual(at(part,38,42)[3],0)
            self.assertEqual(at(part,42,42)[3],0)
            extrude(engine,doc,part['id'],seam,30)
            self.assertEqual(part['commonEdgeWidths'],{seam:30})
            self.assertEqual(at(part,39,18)[3],255)
            for x in (40,47,55,62,69,70):
                expected=round(255*max(0,1-(x+.5-40)/30))
                self.assertAlmostEqual(at(part,x,18)[3],expected,delta=1)
            self.assertEqual(at(part,45,43)[3],0)
            self.assertEqual(at(peer,55,18)[3],255)
            self.assertEqual(part['vectorOwnership'],ownership)
            engine.save(doc,root/'extruded.cuttr')
            restored=engine.load(root/'extruded.cuttr')
            restored_part=next(l for l in restored['layers'] if l['id']==part['id'])
            self.assertEqual(restored_part['commonEdgeWidths'],{seam:30})
            self.assertEqual(at(restored_part,55,18),at(part,55,18))
            extrude(engine,doc,part['id'],seam,0)
            self.assertFalse(part.get('commonEdgeWidths'))
            self.assertEqual(at(part,42,18),at(peer,42,18))
            target = root / 'joint.cuttr'
            engine.save(doc,target)
            doc = engine.load(target)
            part = next(l for l in doc['layers'] if l['name']=='Foot')
            self.assertEqual(at(part,42,18),(186,152,91,255))
            for masked in (False,True):
                doc['exportWithMask'] = masked
                exported = root / 'joint.psd'
                engine.export(doc,exported)
                foot = next(l for l in PSDImage.open(exported).descendants() if l.name=='Foot' and not l.is_group())
                self.assertEqual(foot.topil().getpixel((46-foot.left,18-foot.top)),at(part,46,18))
            engine.link_workspace_edge(doc,dict(layerId=part['id'],vertexId=a['id'],unlink=True))
            self.assertFalse(part.get('commonAreas'))
            self.assertEqual(at(part,42,18)[3],0)
