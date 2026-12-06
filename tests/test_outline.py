"""Second-pass original-pixel sampling, overlap, settings, and PSD fidelity."""
import copy
import json
import os
import unittest
from unittest.mock import patch
import zipfile

import numpy as np
from PIL import Image, ImageChops
from psd_tools import PSDImage

import test_separation
from outline import adjusted_mask
from psd_export import prepare_masked_layer
from worker import Engine


class Outline(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask
    masks = test_separation.Separation.masks

    def separated(self):
        self.prepare({'left arm': (self.mask(), .99), 'left forearm': (self.mask(9), .8),
                      'left hand': (self.mask(16), .7)})
        return self.engine.process(self.doc)

    def read_pixels(self, entry, engine=None):
        with Image.open((engine or self.engine).path(entry['image'])) as image:
            return np.array(image)

    def test_zero_antialiases_curves_without_changing_source_rgb_or_adding_alpha(self):
        self.doc.update(maskOutline=0, maskFeather=0)
        doc = self.separated()
        outlined = self.engine.outlined_document(doc)
        for normal, expanded in zip(doc['outputs'], outlined['outputs']):
            source = next(l for l in doc['layers'] if l['id'] == normal['layerId'])
            pixels = self.read_pixels(expanded)
            x, y = expanded['left']-source['left'], expanded['top']-source['top']
            with Image.open(self.engine.path(source['image'])) as image:
                original = np.asarray(image)[y:y+expanded['height'], x:x+expanded['width']]
            np.testing.assert_array_equal(pixels[:, :, :3], original[:, :, :3])
            self.assertTrue(np.all(pixels[:, :, 3] <= original[:, :, 3]))
            with Image.open(self.engine.path(normal['mask'])) as image:
                owned = np.asarray(image)[y:y+expanded['height'], x:x+expanded['width']] > 0
            self.assertTrue(np.all(pixels[:, :, 3][owned] > 0))

    def test_second_pass_overlaps_and_samples_original_neighbor_pixels(self):
        doc = self.separated()
        doc.update(maskOutline=2.5, maskFeather=.75)
        unchanged = copy.deepcopy(doc)
        outlined = self.engine.outlined_document(doc)
        self.assertEqual(doc, unchanged)
        normal_masks, masks = self.masks(doc), self.masks(outlined)
        ownership = {}
        for entry in doc['outputs']:
            with Image.open(self.engine.path(entry['ownershipMask'])) as mask:
                ownership[entry['prompt']] = np.asarray(mask) > 0
        self.assertFalse(np.any(ownership['left arm'] & ownership['left forearm']))
        self.assertTrue(np.any(normal_masks['left arm'] & normal_masks['left forearm']))
        self.assertTrue(np.any(masks['left arm'] & masks['left forearm']))
        source = np.array(self.read_pixels(doc['layers'][0]))
        for entry in outlined['outputs']:
            pixels = self.read_pixels(entry)
            layer = doc['layers'][0]
            x, y = entry['left']-layer['left'], entry['top']-layer['top']
            original = source[y:y+entry['height'], x:x+entry['width']]
            np.testing.assert_array_equal(pixels[:,:,:3], original[:,:,:3])
            self.assertTrue(np.all(pixels[:,:,3] <= original[:,:,3]))
            if entry['prompt'] == 'left arm':
                # Its Source curve covers the entire alpha silhouette. Named
                # children no longer punch ownership holes into this visible cut.
                np.testing.assert_array_equal(pixels[:,:,3], original[:,:,3])
            else:
                self.assertTrue(np.any((pixels[:,:,3] > 0) & (pixels[:,:,3] < original[:,:,3])))
        self.engine.validate(outlined)

    def test_fractional_radii_and_feather_affect_coverage(self):
        mask = Image.new('L', (15, 15));mask.paste(255, (5,5,10,10))
        original = np.array(mask)
        half = np.array(adjusted_mask(mask, .5, 0))
        whole = np.array(adjusted_mask(mask, 1, 0))
        self.assertEqual(half[7,4], 128)
        self.assertEqual(whole[7,4], 255)
        np.testing.assert_array_equal(half[original>0], original[original>0])
        soft = np.array(adjusted_mask(mask, 0, .75))
        self.assertTrue(0 < soft[7,4] < 255)
        self.assertEqual(soft[7,5], 255)
        np.testing.assert_array_equal(soft[original>0], original[original>0])
        self.assertFalse(np.array_equal(soft, np.array(adjusted_mask(mask,0,1.5))))

    def test_empty_and_edge_masks_stay_bounded(self):
        self.assertIsNone(adjusted_mask(Image.new('L',(12,10)),2,1).getbbox())
        full = Image.new('L',(12,10),255)
        np.testing.assert_array_equal(np.array(adjusted_mask(full,3.5,1.5)), np.array(full))

    def test_per_part_override_and_repeat_export_do_not_accumulate(self):
        doc = self.separated()
        zero = copy.deepcopy(doc); zero.update(maskOutline=0, maskFeather=0)
        antialiased = {c['id']: c for c in self.engine.outlined_document(zero)['outputs']}
        doc.update(maskOutline=3,maskFeather=.5,maskAdjustments=[dict(layerId='layer-0',prompt='LEFT ARM',maskOutline=0,maskFeather=0)])
        first, second = self.engine.outlined_document(doc), self.engine.outlined_document(doc)
        for base, a, b in zip(doc['outputs'],first['outputs'],second['outputs']):
            np.testing.assert_array_equal(self.read_pixels(a), self.read_pixels(b))
            if base['prompt']=='left arm':
                np.testing.assert_array_equal(self.read_pixels(antialiased[base['id']]), self.read_pixels(a))
            else:
                self.assertGreater(a['height'],base['height'])

    def test_settings_roundtrip_and_do_not_invalidate_sam_cache(self):
        doc=self.separated()
        jobs=self.engine.desired(doc)
        doc.update(maskOutline=1.25,maskFeather=.5,exportWithMask=False,maskRing=100,
                   maskAdjustments=[dict(layerId='layer-0',prompt='left arm',maskOutline=2.5,maskFeather=.25)])
        self.assertEqual(jobs,self.engine.desired(doc))
        project=self.root/'adjusted.cuttr';self.engine.save(doc,project)
        other=Engine(self.root/'reload');loaded=other.load(project)
        self.assertEqual(loaded,doc)
        self.assertFalse(loaded['exportWithMask']);self.assertEqual(loaded['maskRing'],100)
        with patch.object(other,'load_model',side_effect=AssertionError('Unnecessary SAM inference')):
            processed=other.process(loaded)
        self.assertEqual(processed['metrics']['generated'],0)
        for a,b in zip(self.engine.outlined_document(doc)['outputs'],other.outlined_document(processed)['outputs']):
            np.testing.assert_array_equal(self.read_pixels(a),self.read_pixels(b,other))

    def test_legacy_projects_receive_masked_export_defaults(self):
        doc=self.separated();project=self.root/'legacy.cuttr';self.engine.save(doc,project)
        with zipfile.ZipFile(project) as archive:
            files={name:archive.read(name) for name in archive.namelist()}
        manifest=json.loads(files['project.json']);manifest.pop('exportWithMask');manifest['maskRing']=16
        files['project.json']=json.dumps(manifest,separators=(',',':')).encode()
        with zipfile.ZipFile(project,'w') as archive:
            for name,data in files.items():archive.writestr(name,data)
        loaded=Engine(self.root/'legacy-reload').load(project)
        self.assertTrue(loaded['exportWithMask']);self.assertEqual(loaded['maskRing'],100)

    def test_invalid_settings_rejected(self):
        for value in (-1,257,float('nan'),float('inf'),'2',True,None):
            for key in ('maskOutline','maskFeather'):
                with self.subTest(key=key,value=value):
                    doc=copy.deepcopy(self.doc);doc[key]=value
                    with self.assertRaises(ValueError):self.engine.validate(doc)
        self.doc['maskAdjustments']=[dict(layerId='missing',prompt='arm',maskOutline=1,maskFeather=0)]
        with self.assertRaises(ValueError):self.engine.validate(self.doc)

        for value in (-1,0,99,4097,100.5,'100',True,None):
            with self.subTest(maskRing=value):
                doc=copy.deepcopy(self.doc);doc['maskAdjustments']=[];doc['maskRing']=value
                with self.assertRaises(ValueError):self.engine.validate(doc)
        doc=copy.deepcopy(self.doc);doc['maskAdjustments']=[];doc['exportWithMask']=1
        with self.assertRaises(ValueError):self.engine.validate(doc)

    def test_single_psd_matches_outlined_pixels_order_visibility_offsets(self):
        doc=self.separated();doc.update(maskOutline=2.5,maskFeather=.75,exportWithMask=False)
        doc['outputs'].reverse();doc['outputs'][0]['visible']=False
        expected=self.engine.outlined_document(doc)
        path=self.root/'parts.psd'
        original=copy.deepcopy(doc)
        with patch.object(self.engine,'export',wraps=self.engine.export) as write:
            result=self.engine.export_outlined(doc,path)
        self.assertEqual(write.call_count,1)
        self.assertEqual(result,dict(path=str(path.resolve()),layers=len(expected['outputs'])))
        self.assertEqual(doc,original)
        self.assertEqual(list(self.root.glob('parts*.psd')),[path])
        for filename, entries in ((path,expected['outputs']),):
            psd=PSDImage.open(filename)
            layers=[l for l in psd.descendants() if not l.is_group()]
            self.assertEqual([l.name for l in layers],[e['prompt'] for e in entries])
            for layer,entry in zip(layers,entries):
                self.assertEqual((layer.left,layer.top),(entry['left'],entry['top']))
                self.assertEqual(layer.visible,entry['visible'])
                np.testing.assert_array_equal(np.array(layer.topil().convert('RGBA')),self.read_pixels(entry))

    def test_editable_masks_retain_padded_original_rgba_and_match_baked_alpha(self):
        doc=self.separated();doc.update(maskOutline=2.5,maskFeather=.75,exportWithMask=True,maskRing=100)
        expected=self.engine.outlined_document(doc)
        path=self.root/'masked.psd';self.engine.export_outlined(doc,path)
        layers=[layer for layer in PSDImage.open(path).descendants() if not layer.is_group()]
        self.assertEqual(len(layers),len(expected['outputs']))
        source_layer=doc['layers'][0]
        with Image.open(self.engine.path(source_layer['image'])) as source_image:
            source=source_image.convert('RGBA')
        for layer,entry in zip(layers,expected['outputs']):
            with Image.open(self.engine.path(entry['mask'])) as coverage_image:
                coverage=coverage_image.convert('L')
            bounds=coverage.getbbox();self.assertIsNotNone(bounds)
            crop=(max(0,bounds[0]-100),max(0,bounds[1]-100),
                  min(source.width,bounds[2]+100),min(source.height,bounds[3]+100))
            self.assertTrue(layer.has_mask())
            self.assertEqual((layer.left,layer.top),(source_layer['left']+crop[0],source_layer['top']+crop[1]))
            np.testing.assert_array_equal(np.array(layer.topil().convert('RGBA')),np.array(source.crop(crop)))
            np.testing.assert_array_equal(np.array(layer.mask.topil().convert('L')),np.array(coverage.crop(crop)))
            self.assertEqual(layer.mask.bbox,(layer.left,layer.top,layer.right,layer.bottom))
            self.assertEqual(layer.mask.background_color,0)
            self.assertFalse(layer.mask.flags.mask_disabled)
            self.assertFalse(layer.mask.flags.invert_mask)
            self.assertIsNone(layer.mask.parameters)
            visible=np.array(layer.composite())[:,:,3]
            expected_alpha=np.array(ImageChops.multiply(source.getchannel('A').crop(crop),coverage.crop(crop)))
            np.testing.assert_array_equal(visible,expected_alpha)
            baked=np.zeros((source.height,source.width),dtype=np.uint8)
            x,y=entry['left']-source_layer['left'],entry['top']-source_layer['top']
            with Image.open(self.engine.path(entry['image'])) as baked_image:
                baked[y:y+baked_image.height,x:x+baked_image.width]=np.asarray(baked_image.getchannel('A'))
            np.testing.assert_array_equal(visible,baked[crop[1]:crop[3],crop[0]:crop[2]])
        source.close()

    def test_mask_ring_changes_only_retained_crop_and_direct_export_is_masked(self):
        doc=self.separated();doc.update(maskOutline=0,maskFeather=0,exportWithMask=True,maskRing=100)
        tight=self.root/'tight.psd';wide=self.root/'wide.psd'
        self.engine.export(doc,tight)
        doc['maskRing']=4096;self.engine.export_outlined(doc,wide)
        tight_layers=[l for l in PSDImage.open(tight).descendants() if not l.is_group()]
        wide_layers=[l for l in PSDImage.open(wide).descendants() if not l.is_group()]
        self.assertTrue(all(l.has_mask() for l in tight_layers+wide_layers))
        source=doc['layers'][0]
        def visible_alpha(layer):
            canvas=np.zeros((source['height'],source['width']),dtype=np.uint8)
            pixels=np.array(layer.composite())[:,:,3]
            x,y=layer.left-source['left'],layer.top-source['top']
            canvas[y:y+layer.height,x:x+layer.width]=pixels
            return canvas
        for a,b in zip(tight_layers,wide_layers):
            self.assertGreaterEqual(b.width,a.width);self.assertGreaterEqual(b.height,a.height)
            np.testing.assert_array_equal(visible_alpha(a),visible_alpha(b))

    def test_mask_ring_uses_rectangular_source_clamped_padding(self):
        source=Image.new('RGBA',(500,400),(12,34,56,180))
        coverage=Image.new('L',source.size);coverage.paste(128,(240,190,260,210))
        rejected=Image.new('L',source.size)
        layer=dict(left=-30,top=45,name='offset source')
        entry=dict(prompt='detail')
        minimum=prepare_masked_layer(source,coverage,rejected,layer,entry,100)
        wider=prepare_masked_layer(source,coverage,rejected,layer,entry,200)
        self.assertEqual((minimum.left,minimum.top,minimum.pixels.size),(110,135,(220,220)))
        self.assertEqual((wider.left,wider.top,wider.pixels.size),(10,45,(420,400)))
        np.testing.assert_array_equal(np.array(minimum.mask),np.array(coverage.crop((140,90,360,310))))
        source.close();coverage.close();rejected.close();minimum.pixels.close();minimum.mask.close();wider.pixels.close();wider.mask.close()

    def test_outline_failure_preserves_destination_without_writing_a_psd(self):
        doc=self.separated();path=self.root/'parts.psd'
        path.write_bytes(b'existing destination')
        with patch.object(self.engine,'outlined_document',side_effect=ValueError('Bad mask')):
            with self.assertRaisesRegex(ValueError,'Bad mask'):
                self.engine.export_outlined(doc,path)
        self.assertEqual(path.read_bytes(),b'existing destination')
        self.assertFalse((self.root/'parts-outlined.psd').exists())

    def test_export_uses_the_callers_temporary_token(self):
        doc=self.separated();path=self.root/'owned.psd';token='a'*32
        with patch('worker.os.replace',wraps=os.replace) as replace:
            self.engine.export_outlined(doc,path,temp_token=token)
        written=replace.call_args.args[0]
        self.assertEqual(written,path.resolve().with_name(path.name+'.'+token+'.tmp'))
        self.assertFalse(written.exists())


if __name__=='__main__':unittest.main(verbosity=2)
