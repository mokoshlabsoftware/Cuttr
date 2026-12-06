import copy
import sys
import tempfile
import unittest
from pathlib import Path
from collections import defaultdict
import numpy as np

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))

from divide_seams import reconcile_divide_seams, retain_divide_seams
from workspace_edges import canvas_point, cubic, edges, move_anchor, restore_stitched_guides, unlink_outline_edge
from divide_topology import DivideFitter, bridge_seam_fringes, remove_corner_specks, repair_seam_pinholes, trace_owner


def polygon(points, left):
    return {'vertices':[dict(id=str(i), x=x-left,y=y,inX=x-left,inY=y,outX=x-left,outY=y)
                        for i,(x,y) in enumerate(points)]}


def piece(name, left, outline, mask):
    return dict(id=name,left=left,top=0,layerOutline=dict(contours=[polygon(outline,left)]),
                vectorOwnership=dict(contours=[polygon(mask,left)]))


class DivideSeamTests(unittest.TestCase):
    @staticmethod
    def front_foot_labels():
        # Original Divide tracing evidence at document origin (2330,550).
        rows = (
            '........bbbbbbbbbbbbbbb',
            '........bbb.bbbbbbbbbbb',
            '.........bb.bbbbFFFFFFF',
            '..........bbFFFFFFFFFFF',
            '........bbFFFFFFFFFFFFF',
            '......bbFFFFFFFFFFFFFFF',
            '.....bFFFFFFFFFFFFFFFFF',
            '.....FFFFFFFFFFFFFFFFFF',
            '....FFFFFFFFFFFFFFFFFFF',
            '..FFFFFFFFFFFFFFFFFFFFF',
        )
        return np.array([['.Fb'.index(c) for c in row] for row in rows])

    def test_front_foot_fringe_is_one_reversible_cubic(self):
        original = self.front_foot_labels()
        expected = original.copy()
        expected[[3,4,5],[9,7,5]] = 2
        for flip in (False,True):
            for rotation in range(4):
                def orient(grid):
                    return np.rot90(grid.T if flip else grid,rotation)
                grid = orient(original).copy()
                bridge_seam_fringes(grid)
                np.testing.assert_array_equal(grid,orient(expected))

        grid = original.copy()
        bridge_seam_fringes(grid)
        fitter = DivideFitter(1)
        bookends = {(2335,557),(2342,553)}
        matched = []
        for owner in (1,2):
            rings = trace_owner(grid,(0,0,grid.shape[1],grid.shape[0]),owner,(2330,550))
            layer = dict(left=0,top=0,layerOutline=dict(contours=fitter.contours(rings,(0,0),1)))
            spans = [(a,b) for a,b in edges(layer) if a.get('seamId') and
                     {canvas_point(layer,a),canvas_point(layer,b)} == bookends]
            self.assertEqual(len(spans),1)
            a,b = spans[0]
            matched.append((a['seamId'],a['seamReverse'],cubic(layer,a,b)))
        fitter.validate_pairs()
        self.assertEqual(matched[0][0],matched[1][0])
        self.assertNotEqual(matched[0][1],matched[1][1])
        np.testing.assert_allclose(matched[0][2],matched[1][2],atol=1e-10)

    def test_front_foot_divide_reload_and_refit_preserve_the_shared_edge_and_pixels(self):
        from PIL import Image
        from mask_mcp import read_source
        from worker import Engine

        labels = self.front_foot_labels()
        bookends = {(5,7),(12,3)}
        def shared(layer):
            a,b = next((a,b) for a,b in edges(layer) if a.get('seamId') and
                       {canvas_point(layer,a),canvas_point(layer,b)} == bookends)
            return a['seamId'],cubic(layer,a,b)

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            alpha = Image.fromarray((labels != 0).astype(np.uint8)*255)
            art = Image.new('RGBA',alpha.size,'white')
            art.putalpha(alpha)
            art.save(root/'art.png')
            Image.fromarray((labels == 1).astype(np.uint8)*255).save(root/'mask.png')
            engine = Engine(root/'assets')
            doc = engine.open_layer_workspace(read_source(engine,str(root/'art.png')))
            foot,body = engine.divide_workspace_layer(doc,'image','Foot','Body',filename=root/'mask.png',
                space='canvas',island_area_percent=0,min_loop_area=1)
            expected = shared(foot)
            self.assertEqual(shared(body),expected)
            engine.save(doc,root/'foot.cuttr')
            doc = engine.load(root/'foot.cuttr')
            for owner,source in enumerate((foot,body),1):
                layer = next(l for l in doc['layers'] if l['id']==source['id'])
                engine.recalculate_divide_curves(doc,dict(layerId=layer['id'],sensitivity=70,minLoopArea=1))
                self.assertEqual(shared(layer),expected)
                with Image.open(engine.path(layer['image'])) as opened:
                    rendered = Image.new('L',alpha.size)
                    rendered.paste(opened.getchannel('A'),(layer['left'],layer['top']))
                np.testing.assert_array_equal(np.asarray(rendered)>0,labels==owner)

    def test_isolated_contact_and_third_owner_are_preserved(self):
        for rows in [('0022','0022','0211','1111'), ('03322','32211','21111')]:
            labels = np.array([[int(v) for v in row] for row in rows])
            original = labels.copy()
            bridge_seam_fringes(labels)
            np.testing.assert_array_equal(labels,original)

    def test_corner_speck_at_a_seam_is_not_an_independent_island(self):
        labels = np.full((14,16), 2)
        labels[1:7,1:7] = 1
        labels[7,7] = labels[9,11] = 1
        remove_corner_specks(labels,16)
        self.assertEqual((labels[7,7],labels[9,11]),(2,1))
        self.assertTrue((labels[1:7,1:7]==1).all())

    def test_trace_through_a_diagonal_pinhole_at_a_cut(self):
        y,x = np.indices((24,24))
        first = x < y
        labels = np.where(first,1,2)
        labels[5:7,5:7] = 0
        labels[7,7] = 0
        labels[12:16,12:16] = 0
        labels[0,0] = 0
        labels[3,15] = 0
        repair_seam_pinholes(labels,first,16)
        self.assertTrue(np.array_equal(labels[5:7,5:7],np.where(first[5:7,5:7],1,2)))
        self.assertEqual(labels[7,7],2)
        self.assertFalse(labels[12:16,12:16].any())
        self.assertEqual((labels[0,0],labels[3,15]),(0,0))

    def test_legacy_contacts_recover_each_edited_tangent_across_crop_origins(self):
        left=piece('left',2,[(2,0),(8,0),(8,12),(2,12)],[])
        right=piece('right',8,[(8,12),(8,0),(20,0),(20,12)],[])
        layers=[dict(id='parent',isLatent=True),left,right]
        a,b=list(edges(left))[1]
        c,d=list(edges(right))[0]
        a['junctionId']=d['junctionId']='contact-top'
        b['junctionId']=c['junctionId']='contact-bottom'
        for layer in (left,right):
            layer['vectorParentId']='parent'
            layer['vectorOwnershipReference']=copy.deepcopy(layer['layerOutline'])
        # Both endpoints were translated. Each owner independently reshaped
        # a different end of the same cubic after the original Divide.
        for layer,v in ((left,a),(right,d)):
            move_anchor(layer,v,(11.5,2))
        a['outX']+=3
        c['outY']-=2
        wanted=(canvas_point(left,a,'outX','outY'),canvas_point(right,c,'outX','outY'))
        self.assertEqual(restore_stitched_guides(layers),{'left','right'})
        self.assertEqual(cubic(left,a,b),cubic(right,c,d))
        self.assertEqual(cubic(left,a,b)[1:3],wanted)
        self.assertEqual(a['seamId'],c['seamId'])
        self.assertFalse(restore_stitched_guides(layers))
        unlink_outline_edge(dict(layers=layers),left,a['id'])
        self.assertFalse(restore_stitched_guides(layers))
        self.assertNotIn('seamId',a)

    def test_touching_at_both_ends_does_not_stitch_distinct_original_arcs(self):
        left=piece('left',2,[(2,0),(8,0),(8,12),(2,12)],[])
        right=piece('right',8,[(8,12),(8,0),(20,0),(20,12)],[])
        a,b=list(edges(left))[1]
        c,d=list(edges(right))[0]
        a['junctionId']=d['junctionId']='contact-top'
        b['junctionId']=c['junctionId']='contact-bottom'
        c['outX']+=3
        for layer in (left,right):
            layer['vectorParentId']='parent'
            layer['vectorOwnershipReference']=copy.deepcopy(layer['layerOutline'])
        self.assertFalse(restore_stitched_guides([dict(id='parent',isLatent=True),left,right]))
        self.assertNotIn('seamId',a)

    def fitted_owners(self, labels):
        fitter=DivideFitter(1.)
        rows=defaultdict(list)
        shapes=[]
        for owner in sorted(set(labels.flat)-{0}):
            y,x=np.nonzero(labels==owner)
            box=(int(x.min()),int(y.min()),int(x.max()+1),int(y.max()+1))
            origin=(100+box[0],-60+box[1])
            rings=trace_owner(labels,box,owner,(100,-60))
            layer=dict(left=origin[0],top=origin[1],layerOutline=dict(contours=fitter.contours(rings,origin,1.)))
            for a,b in edges(layer):
                if a.get('seamId'):
                    rows[a['seamId']].append((cubic(layer,a,b),a['seamReverse']))
            shapes.append((layer,rings))
        fitter.validate_pairs()
        for incidences in rows.values():
            self.assertEqual(len(incidences),2)
            self.assertNotEqual(incidences[0][1],incidences[1][1])
            np.testing.assert_allclose(incidences[0][0],incidences[1][0],rtol=0,atol=1e-10)
        return shapes,rows

    def test_curved_cut_reuses_cubics_across_crops_and_keeps_a_real_gap(self):
        y,x=np.indices((100,130))
        labels=np.where(x<60+16*np.sin(y/13),1,2)
        labels[(x-60)**2+(y-45)**2<12**2]=0
        shapes,rows=self.fitted_owners(labels)
        self.assertGreater(len(rows),2)
        for layer,rings in shapes:
            outline=layer['layerOutline']
            fitted=dict(contours=DivideFitter(1.).contours(rings,(layer['left'],layer['top']),.3))
            retain_divide_seams(outline,copy.deepcopy(outline),fitted)
            self.assertEqual({a['seamId'] for a,b in edges(layer) if a.get('seamId')},
                             {a['seamId'] for a,b in edges(dict(layer,layerOutline=fitted)) if a.get('seamId')})

    def test_closed_shared_hole_and_diagonal_junctions(self):
        y,x=np.indices((64,64))
        labels=np.where((x-30)**2+(y-30)**2<16**2,1,2)
        shapes,rows=self.fitted_owners(labels)
        self.assertGreater(len(rows),2)
        self.assertEqual(sorted(len(l['layerOutline']['contours']) for l,_ in shapes),[1,2])
        # A third label and transparency reach the same pixel corner.
        labels=np.array([[1,1,1,1,1],[1,1,2,1,0],[1,2,0,2,2],[0,2,2,3,3],[2,2,3,3,3]])
        self.assertTrue(self.fitted_owners(labels)[1])
    def pieces(self, gap=0):
        return [
            piece('a',0,[(0,0),(10,0),(10,10),(10,20),(10,50),(0,50)],
                  [(0,0),(10,0),(10,50),(0,50)]),
            piece('b',10,[(10,0),(35,0),(35,50),(10,50),(13,23),(13,13)],
                  [(10+gap,0),(35,0),(35,50),(10+gap,50)])
        ]

    def test_reverse_span_with_fitting_drift_and_distinct_crop_origins(self):
        a,b=self.pieces()
        self.assertEqual(reconcile_divide_seams([a,b],1),{'a','b'})
        spans={x['seamId']:cubic(a,x,y) for x,y in edges(a) if x.get('seamId')}
        self.assertEqual(len(spans),3)
        self.assertEqual(spans,{x['seamId']:cubic(b,x,y) for x,y in edges(b) if x.get('seamId')})
        self.assertEqual(canvas_point(b,b['layerOutline']['contours'][0]['vertices'][-1]),(10,10))
        fitted=copy.deepcopy(a['layerOutline'])
        fitted['contours'][0]['vertices'][2:4]=[]
        retain_divide_seams(a['layerOutline'],a['vectorOwnershipReference'],fitted)
        self.assertEqual(spans,{x['seamId']:cubic(a,x,y) for x,y in edges(dict(a,layerOutline=fitted)) if x.get('seamId')})

    def test_true_gap_in_pixel_ownership_stays_open(self):
        layers=self.pieces(gap=1)
        before=copy.deepcopy(layers)
        self.assertFalse(reconcile_divide_seams(layers,1))
        self.assertEqual(layers,before)

    def test_refit_cannot_silently_reset_one_side_of_a_moved_seam(self):
        layers=self.pieces()
        reconcile_divide_seams(layers,1)
        a=layers[0]
        fitted=copy.deepcopy(a['layerOutline'])
        a['layerOutline']['contours'][0]['vertices'][2]['x']+=4
        refit_reference=retain_divide_seams(a['layerOutline'],a['vectorOwnershipReference'],fitted)
        def shared_x(shape):
            return next(v['x'] for c in shape['contours'] for v in c['vertices'] if v['id']=='2')
        self.assertEqual(shared_x(fitted),14)
        self.assertEqual(shared_x(refit_reference),10)
