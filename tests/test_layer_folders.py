import copy
from pathlib import Path
import unittest

from PIL import Image
from psd_tools import PSDImage
import test_project_rules


class LayerFolders(unittest.TestCase):
    setUp = test_project_rules.ProjectRules.setUp
    tearDown = test_project_rules.ProjectRules.tearDown

    def prepared_cut(self):
        self.doc['promptLists'][0]['text'] = 'hand'
        self.doc['layers'][1]['cut'] = False
        source, prompt, key = self.engine.desired(self.doc)[0]
        entry = dict(id=key, cacheKey=key, layerId=source['id'], layerName=source['name'], prompt=prompt,
                     status='Ready', confidence=.9, image=source['image'],
                     mask=self.engine.png(Image.new('L', (source['width'], source['height']), 255), 'masks'),
                     left=source['left'], top=source['top'], width=source['width'], height=source['height'], visible=True, folderId='hands')
        self.doc['layerFolders'] = [dict(id='hands', name='Hands', scope='Output', sourceLayerId=source['id'], visible=False)]
        self.doc.update(results=[entry], outputs=[copy.deepcopy(entry)], hasProcessed=True)
        return source

    def test_output_folder_and_child_visibility_export_independently(self):
        source = self.prepared_cut()
        source['outputVisible'] = False
        target = self.root / 'folders.psd'
        self.engine.export(self.doc, target)
        psd = PSDImage.open(target)
        self.assertFalse(psd[0].visible)
        self.assertEqual(psd[0][0].name, 'Hands')
        self.assertFalse(psd[0][0].visible)
        self.assertTrue(psd[0][0][0].visible)
        self.assertEqual(psd[0][0][0].name, 'hand')

    def test_reprocess_and_portable_reload_preserve_folder_membership(self):
        self.prepared_cut()
        updated = self.engine.process(self.doc)
        self.assertEqual(updated['metrics']['generated'], 0)
        self.assertEqual(updated['outputs'][0]['folderId'], 'hands')
        target = self.root / 'folders.cuttr'
        self.engine.save(updated, target)
        other = test_project_rules.Engine(self.root / 'another')
        self.assertEqual(other.load(target), updated)

    def test_invalid_folder_ownership_is_rejected(self):
        self.prepared_cut()
        self.doc['layerFolders'][0]['sourceLayerId'] = self.doc['layers'][1]['id']
        with self.assertRaisesRegex(ValueError, 'source character'): self.engine.validate(self.doc)

    def test_source_folder_composites_without_changing_child_visibility(self):
        self.doc = self.engine.import_psd(Path(__file__).parent / 'fixtures' / 'grouped.psd')
        group = self.doc['layers'][1]
        group['folderId'] = 'custom'
        self.doc['layerFolders'] = [dict(id='custom', name='Hidden group', scope='Source', sourceLayerId=None, visible=False)]
        result = self.engine.preview(self.doc)
        with Image.open(self.engine.path(result['image'])) as image:
            self.assertEqual(image.getpixel((15, 15)), (187, 136, 153, 255))
        self.assertTrue(self.doc['layers'][2]['visible'])


if __name__ == '__main__': unittest.main(verbosity=2)
