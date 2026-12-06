import copy
import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'backend'))
from mask_mcp import read_source
from multi_division import divide_model
from worker import Engine
from workspace_edges import edges


class MultiDivisionTests(unittest.TestCase):
    def test_dense_staircase_reduction_keeps_the_strand_tip_and_pocket(self):
        import numpy as np
        from scipy.ndimage import label
        from outline_simplify import reduce_dense_contour
        from regions import pixel_loops, rasterize_coverage
        mask = Image.new('1',(460,300))
        draw = ImageDraw.Draw(mask)
        draw.polygon([(5,13),(38,9),(449,275),(310,213),(360,265)],fill=1)
        bits = np.asarray(mask,dtype=bool)
        walk = max((np.array(p) for p,_ in pixel_loops(bits,bits)),key=len)
        delta = np.roll(walk,-1,axis=0)-walk
        knots = walk[np.any(delta!=np.roll(delta,1,axis=0),axis=1)]
        # A doubled-back edge puts a small pocket on the same perimeter walk.
        index = np.argmin(np.linalg.norm(knots-[65,38],axis=1))
        knots = np.vstack([knots[:index+1],[(64,38),(68,38),(68,42),(64,42),(64,38)],knots[index:]])
        vs = []
        for i,p in enumerate(knots):
            incoming = p+(knots[i-1]-p)/3
            outgoing = p+(knots[(i+1)%len(knots)]-p)/3
            vs.append(dict(x=p[0],y=p[1],inX=incoming[0],inY=incoming[1],
                           outX=outgoing[0],outY=outgoing[1],edgeKind='alpha'))
        original = dict(vertices=vs)
        reduced = reduce_dense_contour(original,mask.size,1.5)
        def pixels(c):
            return np.asarray(rasterize_coverage(dict(contours=[c]),mask.size))>=128
        a,b = pixels(original),pixels(reduced)
        self.assertLess(len(reduced['vertices']),len(vs)//3)
        self.assertGreater(label(~a)[1],1)
        self.assertEqual(label(~a)[1],label(~b)[1])
        self.assertFalse(b[40,66])
        self.assertGreater((a&b).sum()/(a|b).sum(),.99)
        self.assertTrue(b[271:277,444:451].any())

    def test_strand_socket_continues_individual_painted_bands(self):
        from joint_cushions import registered_joint
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            artwork = Image.new('RGBA',(100,80))
            draw = ImageDraw.Draw(artwork)
            colors = ['#493817','#eac65a','#5a4421']
            for i,color in enumerate(colors):
                draw.rectangle((10,20+10*i,89,29+10*i),fill=color)
            artwork.save(root/'hair.png')
            branch = Image.new('L',artwork.size)
            ImageDraw.Draw(branch).rectangle((50,20,89,49),fill=255)
            branch.save(root/'branch.png')
            engine = Engine(root/'assets')
            doc = engine.open_layer_workspace(read_source(engine,str(root/'hair.png')))
            joint = registered_joint(engine,doc,dict(cut=[[50,20],[50,50]],depth=9))
            parts,_ = divide_model(engine,doc,'image',[dict(name='Branch',path=str(root/'branch.png'),jointFills=[joint])],
                                   'Stem',hair_cut=True)
            for part,x in zip(parts,(47,53)):
                self.assertTrue(any(c.get('sampleStrandColor') for c in part['fillerOutline']['contours']))
                with Image.open(engine.path(part['image'])) as cropped:
                    for y in (25,34,44):
                        self.assertEqual(cropped.getpixel((x-part['left'],y-part['top'])),artwork.getpixel((50,y)))

    def test_single_fork_uses_synthesized_curves_for_both_editable_shapes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            artwork = Image.new('RGBA',(180,220))
            draw = ImageDraw.Draw(artwork)
            draw.polygon([(10,10),(32,10),(137,205),(115,205)],fill='brown')
            draw.polygon([(85,113),(160,142),(153,150),(88,128)],fill='brown')
            artwork.save(root/'hair.png')
            branch = Image.new('L',artwork.size)
            ImageDraw.Draw(branch).rectangle((120,100,170,155),fill=255)
            branch.save(root/'branch.png')
            overlap = Image.new('L',artwork.size)
            ImageDraw.Draw(overlap).rectangle((119,115,126,150),fill=255)
            overlap = ImageChops.multiply(overlap,artwork.getchannel('A'))
            overlap.save(root/'overlap.png')
            engine = Engine(root/'assets')
            doc = engine.open_layer_workspace(read_source(engine,str(root/'hair.png')))
            parts,_ = divide_model(engine,doc,'image',[dict(name='Branch',path=str(root/'branch.png'))],
                                   'Trunk',remainder_fill=dict(path=str(root/'overlap.png')))
            for part in parts:
                def anchors(field):
                    return sum(len(c['vertices']) for c in part[field]['contours'])
                self.assertLess(anchors('fillerOutline'), anchors('vectorOwnership')/2)
                self.assertLess(anchors('layerOutline'), anchors('vectorOwnership')/2)
            self.assertEqual(len(parts[-1]['fillerOutline']['contours']),1)

    def test_registered_overlap_owned_fill_reload_and_replay(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory)
            artwork=root/'figure.png'
            Image.new('RGBA',(72,40),(129,156,111,255)).save(artwork)
            mask=root/'panel.png'
            Image.new('L',(20,20),255).save(mask)
            def registered(bounds):
                return dict(path=str(mask),bounds=bounds)
            inputs=[dict(name='Foot',**registered([5,4,30,30])),
                    dict(name='Shin',**registered([24,4,49,30]),fill=registered([18,10,26,20]))]
            engine=Engine(root/'assets')
            doc=engine.open_layer_workspace(read_source(engine,str(artwork)))
            before=copy.deepcopy(doc)
            with self.assertRaisesRegex(ValueError,'no visible pixels'):
                divide_model(engine,doc,'image',[inputs[0],dict(inputs[0],name='Covered')],'Body')
            self.assertEqual(doc,before)
            parts,count=divide_model(engine,doc,'image',inputs,'Body')
            self.assertEqual(count,1)
            self.assertTrue(all(p['vectorParentId']=='image' and p['fillerOutline']['contours'] for p in parts))
            self.assertEqual(len({p['folderId'] for p in parts}),1)
            self.assertTrue(all(set(v['id'] for v,_ in edges(p)).isdisjoint(
                v['id'] for c in p['fillerOutline']['contours'] for v in c['vertices']) for p in parts))
            self.assertEqual(len(doc['layers']),4)
            self.assertEqual([p['name'] for p in doc['layers'][1:]],['Body','Shin','Foot'])
            def check(document):
                foot,shin=(next(p for p in document['layers'] if p['name']==n) for n in ('Foot','Shin'))
                frame=(0,0,72,40)
                self.assertEqual(engine.projected_outline(foot,'fillerOutline',frame).tobytes(),
                                 engine.projected_outline(foot,'vectorOwnership',frame).tobytes())
                self.assertEqual(engine.projected_outline(foot,'vectorOwnership',frame).getpixel((25,14)),255)
                self.assertEqual(engine.projected_outline(shin,'vectorOwnership',frame).getpixel((25,14)),0)
                with Image.open(engine.path(shin['image'])) as ink:
                    self.assertEqual(ink.getpixel((21-shin['left'],15-shin['top'])),(129,156,111,255))
                self.assertTrue(any(v.get('seamId') for v,_ in edges(shin)))
            check(doc)
            project=root/'saved.cuttr'
            engine.save(doc,project)
            check(engine.load(project))
            step=doc['recipeSteps'][-1]
            replay=[dict(name=o['name'],saved=o['mask'],fill=dict(saved=o['fillMask']) if o.get('fillMask') else None)
                    for o in step['outputs'] if o['id']!=step['remainderId']]
            divide_model(engine,before,'image',replay,step['remainderName'])
            check(before)

    def test_separated_remainders_receive_only_their_local_fill(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory)
            png=root/'art.png'
            Image.new('RGBA',(72,40),'tan').save(png)
            strip=root/'strip.png'
            Image.new('L',(6,44),255).save(strip)
            engine=Engine(root/'assets')
            doc=engine.open_layer_workspace(read_source(engine,str(png)))
            parts,count=divide_model(engine,doc,'image',
                [dict(name='Strip',path=str(strip),bounds=[30,0,36,40])],'Rest',
                remainder_fill=dict(path=str(strip),bounds=[30,-4,36,40]))
            self.assertEqual((count,[p['name'] for p in parts]),(2,['Strip','Rest_left','Rest_right']))
            step=doc['recipeSteps'][-1]
            self.assertEqual(step['remainderFillMask']['top'],-4)
            self.assertEqual([o.get('role') for o in step['outputs']],[None,'remainder:0','remainder:1'])
            fills=[o['fillMask'] for o in step['outputs'][1:]]
            self.assertEqual([f['left'] for f in fills],[30,33])
            self.assertTrue(all(f['top']==-4 for f in fills))
            self.assertTrue(all(p['fillerOutline']['contours'] for p in parts))

    def test_no_remainder_for_full_coverage(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);engine=Engine(root/'assets')
            png=root/'art.png';Image.new('RGBA',(16,12),'white').save(png)
            doc=engine.open_layer_workspace(read_source(engine,str(png)))
            a,b=(dict(name=name,path=str(png),bounds=box) for name,box in
                 [('One',[0,0,8,12]),('Two',[8,0,16,12])])
            parts,count=divide_model(engine,doc,'image',[a,b],'Other')
            self.assertEqual(len(parts),2)
            self.assertEqual(count,0)
            self.assertNotIn('remainderId',doc['recipeSteps'][-1])
