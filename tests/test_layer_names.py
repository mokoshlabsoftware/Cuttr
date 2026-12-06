import copy
import json
import unittest
import zipfile

from psd_tools import PSDImage
from psd_tools.api.layers import PixelLayer
import test_layer_folders
from layer_names import ascii_layer_name


class LayerNames(unittest.TestCase):
    setUp = test_layer_folders.LayerFolders.setUp
    tearDown = test_layer_folders.LayerFolders.tearDown
    prepared_cut = test_layer_folders.LayerFolders.prepared_cut

    def test_accents_symbols_and_empty_names(self):
        for value, expected in [('cáfé', 'cafe'), ('ca\u0301fe\u0301', 'cafe'),
                                ('arm日本😀', 'arm'), ('日本😀', 'Layer'),
                                ('ASCII layer 12', 'ASCII layer 12'), ('', '')]:
            self.assertEqual(ascii_layer_name(value), expected)
            self.assertEqual(ascii_layer_name(expected), expected)

    def test_import_keeps_separate_ids_when_names_become_equal(self):
        psd = PSDImage.new('RGBA', (64, 64))
        for name in ('cáfe', 'cafe'):
            PixelLayer.frompil(self.pixels, psd, name=name)
        psd.save(self.source)
        doc = self.engine.import_psd(self.source)
        self.assertEqual([layer['name'] for layer in doc['layers']], ['cafe', 'cafe'])
        self.assertEqual(len({layer['id'] for layer in doc['layers']}), 2)

    def test_save_reload_and_export_preserve_prompts_and_normalize_names(self):
        source = self.prepared_cut()
        source['name'] = 'cháracter😀'
        self.doc['layerFolders'][0]['name'] = 'Hánds'
        for entry in self.doc['results'] + self.doc['outputs']:
            entry['layerName'] = source['name']
            entry['prompt'] = 'hánd'
        original = copy.deepcopy(self.doc)
        target = self.root / 'names.cuttr'
        self.engine.save(self.doc, target)
        self.assertEqual(self.doc, original)
        with zipfile.ZipFile(target) as archive:
            saved = json.loads(archive.read('project.json'))
        restored = self.engine.load(target)
        for doc in (saved, restored):
            self.assertEqual(doc['layers'][0]['name'], 'character')
            self.assertEqual(doc['layerFolders'][0]['name'], 'Hands')
            self.assertEqual(doc['results'][0]['layerName'], 'character')
            self.assertEqual(doc['results'][0]['displayName'], 'hand')
            self.assertEqual(doc['results'][0]['prompt'], 'hánd')
            self.assertEqual(doc['results'][0]['cacheKey'], original['results'][0]['cacheKey'])
        # Export also handles an unnormalized document from an older caller.
        output = self.root / 'names.psd'
        self.engine.export(original, output)
        psd = PSDImage.open(output)
        self.assertEqual([layer.name for layer in psd.descendants()], ['character', 'Hands', 'hand'])

    def test_loading_legacy_names(self):
        self.prepared_cut()
        target = self.root / 'legacy.cuttr'
        self.engine.save(self.doc, target)
        with zipfile.ZipFile(target) as archive:
            files = {name: archive.read(name) for name in archive.namelist()}
        doc = json.loads(files['project.json'])
        doc['layers'][0]['name'] = 'cáfé'
        files['project.json'] = json.dumps(doc).encode()
        with zipfile.ZipFile(target, 'w') as archive:
            for name, content in files.items():
                archive.writestr(name, content)
        self.assertEqual(self.engine.load(target)['layers'][0]['name'], 'cafe')


if __name__ == '__main__':
    unittest.main()
