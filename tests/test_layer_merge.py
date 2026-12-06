"""Destructive Output merge-down behavior and persistence."""
import copy
import unittest

import numpy as np
from PIL import Image
from psd_tools import PSDImage

import test_separation
import test_project_rules


class LayerMerge(unittest.TestCase):
    setUp = test_separation.Separation.setUp
    tearDown = test_separation.Separation.tearDown
    prepare = test_separation.Separation.prepare
    mask = test_separation.Separation.mask

    def build(self):
        self.prepare({'arm': (self.mask(0), .9), 'hand': (self.mask(16), .8)})
        doc = self.engine.process(self.doc)
        siblings = [entry for entry in doc['outputs'] if entry['layerId'] == 'layer-0']
        self.assertEqual(len(siblings), 2)
        return doc, siblings[-1], siblings[-2]

    def read_pixels(self, entry, field='mask', engine=None):
        with Image.open((engine or self.engine).path(entry[field])) as image:
            return np.asarray(image).copy()

    def test_merge_down_unions_masks_and_exports_one_layer(self):
        doc, selected, below = self.build()
        expected_mask = np.maximum(self.read_pixels(selected), self.read_pixels(below))
        expected_ownership = np.maximum(self.read_pixels(selected, 'ownershipMask'), self.read_pixels(below, 'ownershipMask'))
        raw_assets = {entry['rawMask']: self.engine.path(entry['rawMask']).read_bytes()
                      for entry in (selected, below)}

        merged = self.engine.merge_outputs(doc, dict(selectedId=selected['id'], belowId=below['id']))
        output = next(entry for entry in merged['outputs'] if entry['id'] == selected['id'])
        self.assertEqual(len(merged['outputs']), len(doc['outputs']) - 1)
        self.assertEqual(merged['metrics']['masks'], len(merged['outputs']))
        self.assertEqual(output['mergedIds'], [selected['id'], below['id']])
        self.assertEqual(output['prompt'], selected['prompt'])
        np.testing.assert_array_equal(self.read_pixels(output), expected_mask)
        np.testing.assert_array_equal(self.read_pixels(output, 'ownershipMask'), expected_ownership)
        for path, content in raw_assets.items():
            self.assertEqual(self.engine.path(path).read_bytes(), content)
        self.engine.validate(merged)

        project = self.root / 'merged.cuttr'
        self.engine.save(merged, project)
        self.assertEqual(test_project_rules.Engine(self.root / 'reopened').load(project), merged)
        target = self.root / 'merged.psd'
        merged['maskOutline'] = 1
        self.engine.export_outlined(merged, target)
        group = PSDImage.open(target)[0]
        self.assertEqual([layer.name for layer in group], [output.get('displayName') or output['prompt']])

    def test_recalculation_reapplies_saved_merge(self):
        doc, selected, below = self.build()
        merged = self.engine.merge_outputs(doc, dict(selectedId=selected['id'], belowId=below['id']))
        expected_mask = self.read_pixels(next(entry for entry in merged['outputs'] if entry['id'] == selected['id']))
        project = self.root / 'recalculate-merged.cuttr'
        self.engine.save(merged, project)
        reopened_engine = test_project_rules.Engine(self.root / 'recalculate-session')
        merged = reopened_engine.load(project)
        reopened_engine.load_model = lambda *_: self.fail('Saved merge lost its original mask evidence')
        merged['curveTolerance'] = merged.get('curveTolerance', 1) + .25
        merged['outputStale'] = True
        rebuilt = reopened_engine.process(merged)
        outputs = [entry for entry in rebuilt['outputs'] if entry['layerId'] == selected['layerId']]
        self.assertEqual(len(outputs), 1)
        self.assertEqual(outputs[0]['id'], selected['id'])
        self.assertEqual(outputs[0]['mergedIds'], [selected['id'], below['id']])
        self.assertEqual(rebuilt['metrics']['masks'], len(rebuilt['outputs']))
        np.testing.assert_array_equal(self.read_pixels(outputs[0], engine=reopened_engine), expected_mask)
        reopened_engine.validate(rebuilt)

    def test_recalculation_retains_identity_when_selected_component_becomes_shared(self):
        doc, selected, below = self.build()
        merged = self.engine.merge_outputs(doc, dict(selectedId=selected['id'], belowId=below['id']))
        selected_region = next(region for region in merged['sourceRegions'] if region['cacheKey'] == selected['cacheKey'])
        below_region = next(region for region in merged['sourceRegions'] if region['cacheKey'] == below['cacheKey'])
        selected_region.update(rawMask=below_region['rawMask'], contours=copy.deepcopy(below_region['contours']), edited=True)
        self.engine.cache.clear()
        merged['curveTolerance'] = merged.get('curveTolerance', 1) + .25
        merged['outputStale'] = True
        rebuilt = self.engine.process(merged)
        output = next(entry for entry in rebuilt['outputs'] if entry['id'] == selected['id'])
        self.assertEqual(output['mergedIds'], [selected['id'], below['id']])
        self.engine.validate(rebuilt)

    def test_only_adjacent_siblings_can_merge(self):
        doc, selected, below = self.build()
        invalid = copy.deepcopy(doc)
        invalid['outputs'][0]['folderId'] = invalid['results'][0]['folderId'] = 'missing'
        with self.assertRaisesRegex(ValueError, 'invalid folder'):
            self.engine.merge_outputs(invalid, dict(selectedId=selected['id'], belowId=below['id']))
        with self.assertRaisesRegex(ValueError, 'no layer below'):
            self.engine.merge_outputs(doc, dict(selectedId=below['id'], belowId=selected['id']))


if __name__ == '__main__': unittest.main(verbosity=2)
