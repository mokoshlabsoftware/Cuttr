import copy
import sys
import unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))
from outline_artifacts import clean_divide_outline, remove_edited_overlaps, curve_area, _controls


def polygon(points, group=0):
    return dict(fillGroup=group, vertices=[dict(id=str(i), x=x,y=y,inX=x,inY=y,outX=x,outY=y,edgeKind='cut')
                                         for i,(x,y) in enumerate(points)])


class OutlineArtifactTest(unittest.TestCase):
    def test_authored_overlap_preserves_holes_and_unrelated_anchors(self):
        outer = polygon([(0,0),(1,0),(20,0),(20,20),(0,20)])
        hole = polygon([(5,5),(5,9),(9,9),(9,5)])
        crossing = polygon([(17,8),(23,8),(23,13),(17,13)])
        shape = dict(contours=copy.deepcopy([crossing,hole,outer]),edited=True)
        remove_edited_overlaps(shape)
        self.assertEqual(shape['contours'],[hole,outer])

    def test_detached_flecks_compete_on_area_but_nested_gaps_do_not(self):
        def box(x,y,w,h):
            return polygon([(x,y),(x+w,y),(x+w,y+h),(x,y+h)])
        outer, hole, inset = box(0,0,100,100), box(10,10,9,9), box(12,12,5,5)
        fleck, significant = box(2,102,9,9),box(115,0,25,20)
        loops = [hole,fleck,significant,inset,outer]
        shape = dict(contours=copy.deepcopy(loops))
        clean_divide_outline(shape,16,5)
        self.assertEqual(shape['contours'],[hole,significant,inset,outer])
        shape = dict(contours=copy.deepcopy(loops))
        clean_divide_outline(shape,16,0)
        self.assertEqual(shape['contours'],loops)

    def test_crossing_area_holes_and_touching(self):
        outer = polygon([(0,0),(20,0),(20,20),(0,20)])
        hole = polygon([(5,5),(5,9),(9,9),(9,5)])
        crossing = polygon([(17,8),(23,8),(23,13),(17,13)])
        dust = polygon([(30,0),(33,0),(33,3),(30,3)])
        touch = polygon([(20,20),(25,20),(25,25),(20,25)])
        other = polygon([(16,7),(24,7),(24,14),(16,14)],1)
        shape = dict(contours=[crossing,hole,dust,touch,outer,other])
        clean_divide_outline(shape,16)
        self.assertEqual(shape['contours'],[hole,touch,outer,other])

    def test_collapses_wrapped_grid_run_but_retains_handle(self):
        c = polygon([(0,0),(1,0),(12,0),(12,12),(0,12),(0,1)])
        c['vertices'][1]['outX']=4
        clean_divide_outline(dict(contours=[c]))
        self.assertEqual(len(c['vertices']),4)
        v = next(v for v in c['vertices'] if v['id']=='5')
        self.assertAlmostEqual(v['outX']-v['x'],3)

    def test_speck_area_uses_curves_and_tiny_named_piece_survives(self):
        c=polygon([(0,0),(10,0)])
        a,b=c['vertices']
        a.update(outY=4,inY=-4)
        b.update(inY=4,outY=-4)
        self.assertAlmostEqual(curve_area(_controls(c['vertices'])),48)
        tiny=polygon([(0,0),(1,0),(1,1),(0,1)])
        shape=dict(contours=[tiny])
        original=copy.deepcopy(shape)
        clean_divide_outline(shape,16)
        self.assertEqual(shape,original)
