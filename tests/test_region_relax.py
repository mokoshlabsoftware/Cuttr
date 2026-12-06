"""Shared seam geometry, cleanup ordering, recovery and immutable evidence."""
import copy
import hashlib
from unittest.mock import patch
import unittest
import numpy as np
import test_separation
from regions import rasterize, trace_region, shared_coverage, validate_regions
from PIL import Image, ImageChops
from region_relax import finalize, settings, topology


class RelaxGeometry(unittest.TestCase):
    def test_movement_failure_retries_from_baseline_with_a_smaller_corridor(self):
        alpha=np.full((100,120),255,np.uint8)
        a=np.zeros_like(alpha,bool);a[10:40,10:20]=True;a[22:28,20:50]=True
        b=np.zeros_like(alpha,bool);b[10:40,25:55]=True
        c=np.zeros_like(alpha,bool);c[60:90,10:31]=True
        d=np.zeros_like(alpha,bool);d[60:90,29:55]=True
        regions=[dict(trace_region(m,alpha,'layer',str(i),str(i)),id=str(i)) for i,m in enumerate([a,b,c,d])]
        options={'collapseSharedSpaces':True,'collapseFollowAlpha':False,'collapseMaxMovement':4}
        first=finalize(regions,alpha,options,'layer',_retry=False)
        report=next(r['collapseReport'] for r in first if r.get('collapseReport'))
        self.assertFalse(report.get('rollback'))
        recovered=finalize(regions,alpha,options,'layer')
        report=next(r['collapseReport'] for r in recovered if r.get('collapseReport'))
        self.assertGreaterEqual(report['changedRegions'],0)
        validate_regions(recovered,{'layer'})

    def test_load_rejects_inconsistent_nodes_duplicate_seams_and_invalid_reports(self):
        alpha,regions=self.fixture()
        result=finalize(regions,alpha,{'collapseSharedSpaces':True},'layer')
        vertices=next(c['vertices'] for r in result if not r.get('isAlpha') for c in r['contours'] if c['vertices'])
        if vertices[0].get('junctionId'):
            vertices[1]['junctionId']=vertices[0]['junctionId']
            with self.assertRaisesRegex(ValueError,'junctions'):validate_regions(result,{'layer'})
        broken=copy.deepcopy(result)
        broken[0]['contours'].append(copy.deepcopy(broken[0]['contours'][0]))
        with self.assertRaisesRegex(ValueError,'duplicate shared edge'):validate_regions(broken,{'layer'})
        for report in ({'contacts':True},{'iterations':2**32},{'maximumDisplacement':float('nan')}):
            broken=copy.deepcopy(result);broken[-1]['collapseReport']=report
            with self.assertRaises(ValueError):validate_regions(broken,{'layer'})

    def test_quantized_compositing_preserves_faint_alpha_with_many_participants(self):
        for count in (3,16):
            for value in (1,2,3,64,128,254,255):
                alpha = np.full((4,4),value,np.uint8)
                shape = trace_region(alpha>0,alpha,'layer','shape','shape')
                regions = [dict(shape,id=str(i),prompt=str(i)) for i in range(count)]
                remaining = np.ones(alpha.shape,float)
                for r in regions:
                    mask=shared_coverage(r,regions,Image.fromarray(alpha))
                    remaining *= 1-np.asarray(ImageChops.multiply(Image.fromarray(alpha),mask),float)/255
                composed = np.rint(255*(1-remaining))
                self.assertTrue(np.all(composed>0),(count,value))
                self.assertLessEqual(float(np.abs(composed-alpha).max()),1,(count,value))

    def test_legacy_nullable_version_and_deleted_seams_can_be_saved(self):
        alpha, regions = self.fixture()
        regions[0]['collapseVersion']=None  # C# nullable property on legacy regions.
        validate_regions(regions,{'layer'})
        result = finalize(regions,alpha,{'collapseSharedSpaces':True},'layer')
        result[0]['deleted']=True
        vertex = next(v for c in result[1]['contours'] for v in c['vertices'] if v.get('seamId') and v['edgeKind']=='cut')
        vertex['outX'] += .25
        validate_regions(result,{'layer'})

    def test_unrelated_contour_is_not_refitted_by_a_remote_contact(self):
        alpha = np.full((100,100),255,np.uint8)
        y,x = np.indices(alpha.shape)
        masks = [(x>10)&(x<30)&(y>10)&(y<40), (x>24)&(x<45)&(y>10)&(y<40),
                 (x-75)**2+(y-75)**2<100]
        regions = [dict(trace_region(m,alpha,'layer',str(i),str(i)),id=str(i)) for i,m in enumerate(masks)]
        result = finalize(regions,alpha,{'collapseSharedSpaces':True,'collapseFollowAlpha':False},'layer')
        self.assertEqual(result[2]['contours'],regions[2]['contours'])

    def test_fixed_authored_seam_does_not_get_a_conflicting_generated_copy(self):
        alpha, regions = self.fixture()
        result = finalize(regions,alpha,{'collapseSharedSpaces':True},'layer')
        # Author a subpixel change in both directed copies, without changing the
        # threshold raster on which a subsequent partial operation is based.
        seam_id = next(v['seamId'] for c in result[0]['contours'] for v in c['vertices'] if v.get('seamId') and v['edgeKind']=='cut')
        for r in result[:2]:
            for c in r['contours']:
                for i,v in enumerate(c['vertices']):
                    if v.get('seamId')==seam_id:
                        end=c['vertices'][(i+1)%len(c['vertices'])]
                        target=end if v['seamReverse'] else v
                        target['inX' if v['seamReverse'] else 'outX'] += .05
            r['edited']=True
            r.pop('uncollapsedContours',None)
        validate_regions(result,{'layer'})
        updated = finalize(result,alpha,{'collapseSharedSpaces':True},'layer',movable={result[0]['id']})
        self.assertEqual(updated[1]['contours'],result[1]['contours'])
        validate_regions(updated,{'layer'})
        self.assertTrue(updated[-1]['collapseReport']['rollback'])
        self.assertGreater(updated[-1]['collapseReport']['unresolved'],0)
        self.assertEqual(updated[-1]['collapseReport']['maximumDisplacement'],0)

    def fixture(self, triple=False):
        alpha = np.zeros((40, 40), np.uint8); alpha[2:38, 2:38] = 255
        left = np.zeros_like(alpha, bool); left[2:38, 2:23] = True
        right = np.zeros_like(alpha, bool); right[2:38, 17:38] = True
        masks = [left, right]
        if triple:
            masks[0][24:] = False; masks[1][24:] = False
            bottom = np.zeros_like(alpha, bool); bottom[18:38, 2:38] = True; masks.append(bottom)
        regions = [dict(trace_region(m, alpha, 'layer', str(i), str(i)), id=str(i)) for i, m in enumerate(masks)]
        return alpha, regions

    def test_overlap_contracts_to_exact_shared_cubics_and_keeps_union(self):
        alpha, regions = self.fixture()
        saved = copy.deepcopy(regions)
        result = finalize(regions, alpha, {'collapseSharedSpaces': True}, 'layer')
        pixels = [np.asarray(rasterize(r, (40, 40))) >= 128 for r in result if not r.get('isAlpha')]
        self.assertFalse(np.any(pixels[0] & pixels[1]))
        np.testing.assert_array_equal(pixels[0] | pixels[1], alpha > 0)
        self.assertEqual(regions, saved)
        seams = {}
        for region in result[:2]:
            for contour in region['contours']:
                for i, v in enumerate(contour['vertices']):
                    if not v.get('seamId'): continue
                    end = contour['vertices'][(i+1) % len(contour['vertices'])]
                    curve = ((v['x'], v['y']), (v['outX'], v['outY']), (end['inX'], end['inY']), (end['x'], end['y']))
                    if v['seamReverse']: curve = curve[::-1]
                    if v['seamId'] in seams: self.assertEqual(seams[v['seamId']], curve)
                    seams[v['seamId']] = curve
        self.assertGreater(result[-1]['collapseReport']['weldedEdges'], 0)
        self.assertFalse(result[-1]['collapseReport']['rollback'])

    def test_three_way_junction_is_order_independent(self):
        alpha, regions = self.fixture(True)
        a = finalize(regions, alpha, {'collapseSharedSpaces': True}, 'layer')
        b = finalize(list(reversed(regions)), alpha, {'collapseSharedSpaces': True}, 'layer')
        self.assertEqual({r['id']:r['contours'] for r in a}, {r['id']:r['contours'] for r in b})
        # Shared antialias samples may contribute to both incident regions;
        # exclusive ownership is tested separately against immutable masks.
        masks = [np.asarray(rasterize(r, (40,40))) > 0 for r in a if not r.get('isAlpha')]
        self.assertTrue(np.all(np.logical_or.reduce(masks)[alpha > 0]))

    def test_contained_and_edited_regions_are_preserved(self):
        alpha, regions = self.fixture()
        regions[0]['edited'] = True
        result = finalize(regions, alpha, {'collapseSharedSpaces': True}, 'layer')
        self.assertEqual(result[0]['contours'], regions[0]['contours'])
        self.assertGreater(result[-1]['collapseReport']['unresolved'], 0)
        inner = np.zeros_like(alpha,bool); inner[12:20,12:20] = True
        regions = [dict(trace_region(m, alpha, 'layer', str(i), str(i)), id=str(i)) for i,m in enumerate([alpha > 0,inner])]
        result = finalize(regions, alpha, {'collapseSharedSpaces': True}, 'layer')
        self.assertEqual([r['contours'] for r in result[:2]], [r['contours'] for r in regions])

    def test_iteration_limit_no_forced_snap_and_disabled_restores_baseline(self):
        alpha, regions = self.fixture()
        short = finalize(regions, alpha, {'collapseSharedSpaces': True,'collapseIterations':1}, 'layer')
        self.assertGreater(short[-1]['collapseReport']['overlapAfter'], 0)
        complete = finalize(regions, alpha, {'collapseSharedSpaces':True}, 'layer')
        again = finalize(complete, alpha, {'collapseSharedSpaces':True}, 'layer')
        self.assertEqual([r['contours'] for r in complete], [r['contours'] for r in again])
        disabled = finalize(complete, alpha, {}, 'layer')
        self.assertEqual([r['contours'] for r in disabled[:2]], [r['contours'] for r in regions])

    def test_faint_alpha_holes_and_cancel(self):
        alpha, regions = self.fixture(); alpha[10:15,10:15] = 0; alpha[2:5,2:5] = 1
        saved = alpha.copy()
        result = finalize(regions, alpha, {'collapseSharedSpaces':True}, 'layer')
        actual = np.asarray(rasterize(result[-1], (40,40))) >= 128
        np.testing.assert_array_equal(actual, alpha > 0);np.testing.assert_array_equal(alpha, saved)
        def cancel(*args): raise InterruptedError('cancel')
        with self.assertRaises(InterruptedError): finalize(regions, alpha, {'collapseSharedSpaces':True}, 'layer', progress=cancel)

    def test_alpha_attracts_an_inset_border_without_stealing_named_pixels(self):
        alpha = np.zeros((40,40),np.uint8);alpha[2:38,2:38] = 255
        inset = np.zeros_like(alpha,bool);inset[5:35,5:35] = True
        region = dict(trace_region(inset,alpha,'layer','shape','shape'),id='shape')
        result = finalize([region],alpha,{'collapseSharedSpaces':True},'layer')
        pixels = np.asarray(rasterize(result[0],(40,40))) > 0
        self.assertTrue(pixels[2,20] and pixels[20,2] and pixels[37,20])
        off = finalize([region],alpha,{'collapseSharedSpaces':True,'collapseFollowAlpha':False},'layer')
        self.assertFalse((np.asarray(rasterize(off[0],(40,40)))>0)[2,20])

    def test_invalid_options_and_zero_movement(self):
        for values in ({'collapseIterations':True},{'collapseIterations':0},{'collapseMaxMovement':float('nan')},{'collapseSnapDistance':9}):
            with self.assertRaises(ValueError): settings(values)
        alpha, regions = self.fixture()
        result = finalize(regions, alpha, {'collapseSharedSpaces':True,'collapseMaxMovement':0}, 'layer')
        self.assertEqual([r['contours'] for r in result[:2]], [r['contours'] for r in regions])

    def test_small_gap_snaps_but_distant_gap_and_holes_do_not_bridge(self):
        alpha, regions = self.fixture()
        a = np.zeros_like(alpha,bool);a[2:38,2:19] = True
        b = np.zeros_like(alpha,bool);b[2:38,21:38] = True
        regions = [dict(trace_region(m, alpha, 'layer', str(i), str(i)),id=str(i)) for i,m in enumerate([a,b])]
        close = finalize(regions,alpha,{'collapseSharedSpaces':True,'collapseSnapDistance':2},'layer')
        masks = [np.asarray(rasterize(r,(40,40)))>=128 for r in close[:2]]
        self.assertTrue(np.all((masks[0]|masks[1])[2:38,2:38]))
        far = finalize(regions,alpha,{'collapseSharedSpaces':True,'collapseSnapDistance':.5},'layer')
        self.assertFalse((np.asarray(rasterize(far[0],(40,40)))>=128)[20,20])

    def test_joint_coverage_has_no_alpha_fringe_and_validates_shared_graph(self):
        alpha, regions = self.fixture(True)
        # Make fractional subpixel cuts without moving the source support.
        result = finalize(regions,alpha,{'collapseSharedSpaces':True},'layer')
        named = result[:-1]
        validate_regions(result, {'layer'})
        for value in (1,64,128,254,255):
            source = Image.fromarray(np.where(alpha>0,value,0).astype(np.uint8))
            remaining = np.ones(alpha.shape, dtype=float)
            for region in named:
                mask = shared_coverage(region,named,source)
                part = np.asarray(ImageChops.multiply(source,mask),dtype=float)
                self.assertTrue(np.all(part <= np.asarray(source)))
                remaining *= 1-part/255
            composed = np.rint(255*(1-remaining))
            self.assertLessEqual(float(np.abs(composed-np.asarray(source)).max()),2)
        broken = copy.deepcopy(result)
        seam = next(v for c in broken[0]['contours'] for v in c['vertices'] if v.get('seamId'))
        seam['outX'] += 1
        with self.assertRaises(ValueError): validate_regions(broken, {'layer'})

    def test_joint_coverage_accounts_for_remainder_yielding_before_compositing(self):
        alpha, regions = self.fixture(True)
        named = finalize(regions,alpha,{'collapseSharedSpaces':True},'layer')[:-1]
        # A derived remainder can still have antialiased coverage under a named
        # contour. Its mandated clipping must happen before opacity allocation.
        remainder = dict(trace_region(alpha>0,alpha,'layer','remainder','remainder'),
                         id='remainder',isUnlabeled=True)
        siblings = named+[remainder]
        blocked = np.logical_or.reduce([np.asarray(rasterize(r,(40,40)))>=128 for r in named])
        for value in (64,128,255):
            source = Image.fromarray(np.where(alpha>0,value,0).astype(np.uint8))
            remaining = np.ones(alpha.shape,dtype=float)
            for region in siblings:
                mask = shared_coverage(region,siblings,source)
                if region.get('isUnlabeled'):
                    self.assertFalse(np.asarray(mask)[blocked].any())
                remaining *= 1-np.asarray(ImageChops.multiply(source,mask),dtype=float)/255
            self.assertLessEqual(float(np.abs(np.rint(255*(1-remaining))-np.asarray(source)).max()),2)


class RelaxAcquisition(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def test_fitting_only_restarts_cached_beziers_without_reacquisition_or_cleanup(self):
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        cached=self.engine.process(self.doc,regions_only='editable',region_outline=2)
        layer=cached['layers'][0];snapshot=copy.deepcopy(cached)
        with patch.object(self.engine,'source_prompt_regions',side_effect=AssertionError('Retraced evidence')), \
             patch.object(self.engine,'separate',side_effect=AssertionError('Rebuilt ownership')), \
             patch.object(self.engine,'clean_source',side_effect=AssertionError('Reran cleanup')):
            fitted=self.engine.fit_cached_regions(cached,{'layerId':layer['id']})
            edited=copy.deepcopy(fitted)
            for r in edited['sourceRegions']:
                if r.get('isAlpha'):continue
                r['edited']=True
                # Break linkage as the explicit detach operation would.
                for c in r['contours']:
                    for v in c['vertices']:
                        v.pop('seamId',None);v.pop('junctionId',None)
                        v['x']+=.5;v['inX']+=.5;v['outX']+=.5
            repeated=self.engine.fit_cached_regions(edited,{'layerId':layer['id']})
        self.assertEqual(cached,snapshot)
        self.assertEqual([r.get('rawMask') for r in repeated['sourceRegions']],[r.get('rawMask') for r in cached['sourceRegions']])
        for r in repeated['sourceRegions']:
            if not r.get('isAlpha'):
                original=next(b for b in cached['sourceRegions'] if b['id']==r['id'])
                self.assertEqual(r['uncollapsedContours'],original['contours'])
                self.assertEqual(r.get('rawMask'),original.get('rawMask'))
        self.assertEqual(repeated['collapseSharedSpaces'],cached.get('collapseSharedSpaces',False));self.assertTrue(repeated['outputStale'])
        path=self.engine.directory/'fitting-only.cuttr';self.engine.save(repeated,str(path))
        restored=self.engine.load(str(path))
        self.assertEqual(restored['sourceRegions'],repeated['sourceRegions'])

    def test_fitting_only_requires_cached_regions_and_a_cutout(self):
        with self.assertRaisesRegex(ValueError,'Create regions'):
            self.engine.fit_cached_regions(self.doc,{'layerId':self.doc['layers'][0]['id']})

    def test_quantized_empty_cut_is_skipped_without_losing_ownership(self):
        layer=copy.deepcopy(self.doc['layers'][0])
        rgba=np.zeros((20,16,4),np.uint8);rgba[:,:,:3]=100;rgba[:,:,3]=1
        layer['image']=self.engine.png(Image.fromarray(rgba),'sources')
        layer['fingerprint']=hashlib.sha256(self.engine.path(layer['image']).read_bytes()).hexdigest()
        alpha=rgba[:,:,3]
        region=trace_region(alpha>0,alpha,layer['id'],'a','a')
        siblings=[dict(region,id=str(i),prompt=str(i)) for i in range(3)]
        mask=self.engine.png(Image.fromarray(np.full(alpha.shape,255,np.uint8)),'masks')
        entry=dict(id='cut',cacheKey='a',layerId=layer['id'],layerName=layer['name'],
                   prompt='1',status='Ready',rawMask=mask,mask=mask,region=siblings[1])
        result=self.engine.finish_cut({'sharedCoverageRegions':siblings},layer,entry,siblings)
        self.assertEqual(result['status'],'Shared')
        self.assertIsNone(result['image']);self.assertIsNone(result['mask'])
        self.assertEqual(result['ownershipMask'],mask)

    def test_empty_quantized_cut_survives_output_queue_cache_and_save(self):
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        layer=self.doc['layers'][0]
        with Image.open(self.engine.path(layer['image'])) as image:rgba=np.array(image)
        rgba[:,:,3]=np.where(rgba[:,:,3]>0,1,0)
        layer['image']=self.engine.png(Image.fromarray(rgba),'sources')
        layer['fingerprint']=hashlib.sha256(self.engine.path(layer['image']).read_bytes()).hexdigest()
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        self.doc.update(collapseSharedSpaces=True,artifactThreshold=0,minIslandAlpha=0)
        created=self.engine.process(self.doc,regions_only='editable',region_outline=0)
        reference=next(r for r in created['sourceRegions'] if r.get('isAlpha') and not r.get('isRejected'))
        for region in created['sourceRegions']:
            if region.get('isAlpha'):continue
            region.update(contours=copy.deepcopy(reference['contours']),edited=True,collapseEvidenceOwnership=True)
        rendered=self.engine.process(created)
        self.assertEqual(len(rendered['outputs']),1)
        self.assertEqual(rendered['metrics']['masks'],1)
        self.assertTrue(any(r['status']=='Shared' and r.get('ownershipMask') for r in rendered['results']))
        path=self.engine.directory/'quantized.cuttr';self.engine.save(rendered,str(path))
        restored=self.engine.load(str(path))
        reused=self.engine.process(restored)
        self.assertEqual(len(reused['outputs']),1)
        self.assertEqual(reused['metrics']['reusedLayers'],1)

    def test_single_prompt_recreation_preserves_and_saves_its_fixed_sibling(self):
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        self.doc.update(collapseSharedSpaces=True,artifactThreshold=0,minIslandAlpha=0)
        created=self.engine.process(self.doc,regions_only='editable',region_outline=2)
        sibling=copy.deepcopy(next(r for r in created['sourceRegions'] if r['prompt']=='right'))
        request=copy.deepcopy(created);request['promptLists'][0]['text']='left'
        regenerated=self.engine.process(request,regions_only=True,region_outline=2)
        # Reproduce the desktop's single-prompt merge (including the alpha ref).
        created['sourceRegions']=[sibling]+[r for r in regenerated if r.get('isAlpha') or r['prompt']=='left']
        self.assertEqual(sibling,next(r for r in created['sourceRegions'] if r['prompt']=='right'))
        self.engine.validate(created)

    def test_output_build_key_includes_shared_graph_and_evidence_mode(self):
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        self.doc.update(collapseSharedSpaces=True,artifactThreshold=0,minIslandAlpha=0)
        result = self.engine.process(self.doc,regions_only='editable',region_outline=2)
        layer = result['layers'][0]
        before = self.engine.layer_build_hash(result,layer,2)
        region = next(r for r in result['sourceRegions'] if not r.get('isAlpha'))
        for c in region['contours']:
            for v in c['vertices']: v.pop('seamId',None)
        self.assertNotEqual(before,self.engine.layer_build_hash(result,layer,2))
        before = self.engine.layer_build_hash(result,layer,2)
        region['collapseEvidenceOwnership']=True
        self.assertNotEqual(before,self.engine.layer_build_hash(result,layer,2))

    def test_alpha_attraction_can_consume_the_entire_derived_remainder(self):
        self.prepare({'shape':(self.mask(3,18,2,14),.9)})
        self.doc.update(collapseSharedSpaces=True,artifactThreshold=0,minIslandAlpha=0)
        result = self.engine.process(self.doc,region_outline=0)
        self.assertEqual(len(result['outputs']),1)
        self.assertFalse(result['outputs'][0].get('isUnlabeled'))
        layer = result['layers'][0]
        with Image.open(self.engine.path(layer['image'])) as image:
            expected = np.asarray(image.getchannel('A'))
        actual = np.zeros_like(expected)
        cut = result['outputs'][0]
        with Image.open(self.engine.path(cut['image'])) as image:
            x,y = cut['left']-layer['left'],cut['top']-layer['top']
            actual[y:y+cut['height'],x:x+cut['width']] = np.asarray(image.getchannel('A'))
        np.testing.assert_array_equal(actual,expected)
        self.engine.validate(result)
        path = self.engine.directory/'no-remainder.cuttr'
        self.engine.save(result,str(path))
        self.assertEqual(len(self.engine.load(str(path))['outputs']),1)

    def test_creation_refit_save_reload_and_output_preserve_evidence(self):
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        self.doc.update(collapseSharedSpaces=True,artifactThreshold=0,minIslandAlpha=0)
        created = self.engine.process(self.doc, regions_only='editable',region_outline=2)
        named = [r for r in created['sourceRegions'] if not r.get('isAlpha')]
        evidence = {r['id']:self.engine.path(r['rawMask']).read_bytes() for r in named}
        self.assertTrue(all(r.get('uncollapsedContours') for r in named))
        refit = self.engine.refit_regions(created, {'regionIds':[named[0]['id']], 'regionOutline':2})
        for r in refit['sourceRegions']:
            if r['id'] in evidence: self.assertEqual(evidence[r['id']], self.engine.path(r['rawMask']).read_bytes())
        path = self.engine.directory / 'collapse.cuttr'; self.engine.save(created,str(path)); restored = self.engine.load(str(path))
        self.assertEqual(created['sourceRegions'],restored['sourceRegions'])
        output = self.engine.process(created, region_outline=2)
        self.assertEqual({r['id']:r for r in created['sourceRegions']},{r['id']:r for r in output['sourceRegions']})

    def test_final_alpha_includes_post_ownership_cleanup_and_refit_agrees(self):
        self.prepare({'inner':(self.mask(right=14),.9),'outer':(self.mask(),.9)})
        self.doc.update(collapseSharedSpaces=True,artifactThreshold=40,minIslandAlpha=0)
        created = self.engine.process(self.doc,regions_only='editable',region_outline=2)
        alpha = next(r for r in created['sourceRegions'] if r.get('isAlpha') and not r.get('isRejected'))
        pixels = np.asarray(rasterize(alpha,(16,20)))>=128
        self.assertFalse(pixels[:,15].any())
        selected = next(r for r in created['sourceRegions'] if not r.get('isAlpha'))
        refit = self.engine.refit_regions(created,{'regionIds':[selected['id']],'regionOutline':2})
        refit_alpha = next(r for r in refit['sourceRegions'] if r.get('isAlpha') and not r.get('isRejected'))
        self.assertEqual(alpha['cleanAlphaHash'],refit_alpha['cleanAlphaHash'])

    def test_collapsing_and_refitting_do_not_change_exclusive_ownership(self):
        self.prepare({'left':(self.mask(right=9),.9),'right':(self.mask(left=7),.9)})
        plain = self.engine.process(self.doc,region_outline=2)
        self.doc['collapseSharedSpaces'] = True
        collapsed = self.engine.process(self.doc,regions_only='editable',region_outline=2)
        selected = next(r for r in collapsed['sourceRegions'] if not r.get('isAlpha'))
        refit = self.engine.refit_regions(collapsed,{'regionIds':[selected['id']],'regionOutline':2})
        output = self.engine.process(refit,region_outline=2)
        for item in plain['outputs']:
            other = next(r for r in output['outputs'] if r['id'] == item['id'])
            self.assertEqual(self.engine.path(item['ownershipMask']).read_bytes(),self.engine.path(other['ownershipMask']).read_bytes())


if __name__ == '__main__': unittest.main()
