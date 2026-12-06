"""Fast regression tests for import, graph identity, and project integrity."""
import copy
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import numpy as np
from PIL import Image
from psd_tools import PSDImage
from psd_tools.api.layers import PixelLayer

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from worker import Engine, clean_prompts


class ProjectRules(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.engine = Engine(self.root / 'session')
        rgba = np.zeros((20, 16, 4), dtype=np.uint8)
        rgba[:, :, :3] = [17, 123, 211]
        rgba[:, :, 3] = np.arange(20, dtype=np.uint8)[:, None] * 12
        self.pixels = Image.fromarray(rgba)
        psd = PSDImage.new('RGBA', (64, 64))
        PixelLayer.frompil(self.pixels, psd, name='same name', left=3, top=4)
        PixelLayer.frompil(self.pixels, psd, name='same name', left=30, top=25)
        self.source = self.root / 'source.psd'
        psd.save(self.source)
        self.doc = self.engine.import_psd(self.source)
        self.doc['promptLists'] = [dict(id='p', name='Parts', text='hand\nhair', x=0, y=0, expanded=True)]
        self.doc['connections'] = [dict(id='c'+l['id'], promptListId='p', layerId=l['id']) for l in self.doc['layers']]
        for layer in self.doc['layers']:
            layer['cut'] = True
        # Shared fixtures are tiny and faint; artifact filtering opts in per test.
        self.doc.update(artifactThreshold=0, minIslandAlpha=0)

    def tearDown(self):
        self.temp.cleanup()

    def test_plain_raster_preserves_every_channel(self):
        for layer in self.doc['layers']:
            with Image.open(self.engine.path(layer['image'])) as imported:
                self.assertTrue(np.array_equal(np.array(self.pixels), np.array(imported)))

    def test_same_pixels_and_names_have_separate_graph_identity(self):
        self.assertEqual(len({l['id'] for l in self.doc['layers']}), 2)
        self.assertEqual(len({key for _, _, key in self.engine.desired(self.doc)}), 4)

    def test_duplicate_links_and_whitespace_do_not_duplicate_jobs(self):
        self.doc['connections'].append(copy.deepcopy(self.doc['connections'][0]))
        self.doc['promptLists'][0]['text'] = '  hand  \nHAND\n\nhair\n hair '
        self.assertEqual(len(self.engine.desired(self.doc)), 4)
        self.assertEqual(clean_prompts('left   hand\nleft hand'), ['left hand'])

    def test_unmarked_layer_is_skipped(self):
        self.doc['layers'][0]['cut'] = False
        self.assertEqual(len(self.engine.desired(self.doc)), 2)

    def test_threshold_changes_invalidate_cache(self):
        original = [k for _, _, k in self.engine.desired(self.doc)]
        self.doc['threshold'] = .5
        self.assertTrue(set(original).isdisjoint(k for _, _, k in self.engine.desired(self.doc)))

    def test_resolution_is_validated_and_part_of_cache_identity(self):
        original = [k for _, _, k in self.engine.desired(self.doc)]
        self.doc['samResolution'] = 672
        self.assertTrue(set(original).isdisjoint(k for _, _, k in self.engine.desired(self.doc)))
        self.doc['samResolution'] = 999
        with self.assertRaisesRegex(ValueError, '336, 672, 1008, 1344, 1680'):
            self.engine.validate(self.doc)

    def test_portable_project_after_original_is_removed(self):
        target = self.root / 'portable.cuttr'
        self.engine.save(self.doc, target)
        self.source.unlink()
        other = Engine(self.root / 'other')
        self.assertEqual(other.load(target), self.doc)
        for layer in self.doc['layers']:
            self.assertTrue(other.path(layer['image']).exists())

    def test_unknown_version_and_broken_link_are_rejected(self):
        self.doc['version'] = 999
        with self.assertRaises(ValueError): self.engine.validate(self.doc)
        self.doc['version'] = 1
        self.doc['connections'][0]['layerId'] = 'missing'
        with self.assertRaises(ValueError): self.engine.validate(self.doc)

    def test_failed_save_does_not_replace_existing_file(self):
        target = self.root / 'existing.cuttr'
        target.write_bytes(b'previous contents')
        self.doc['layers'][0]['image'] = 'missing.png'
        with self.assertRaises(FileNotFoundError): self.engine.save(self.doc, target)
        self.assertEqual(target.read_bytes(), b'previous contents')

    def test_legacy_manifest_above_128_mib_reopens(self):
        original = self.root / 'original.cuttr'
        target = self.root / 'large.cuttr'
        self.engine.save(self.doc, original)
        with zipfile.ZipFile(original) as source, zipfile.ZipFile(target, 'w', compression=zipfile.ZIP_DEFLATED) as archive:
            for item in source.infolist():
                if item.filename == 'project.json':
                    with archive.open(item.filename, 'w') as manifest:
                        manifest.write(source.read(item))
                        # Valid JSON whitespace exercises the real former byte
                        # boundary without creating millions of test objects.
                        for _ in range(128):
                            manifest.write(b' ' * 1024**2)
                else:
                    archive.writestr(item.filename, source.read(item))
        with zipfile.ZipFile(target) as archive:
            self.assertGreater(archive.getinfo('project.json').file_size, 128 * 1024**2)
        self.assertEqual(Engine(self.root / 'reopened').load(target), self.doc)

    def test_manifest_limit_is_shared_and_counts_utf8_bytes(self):
        self.doc['name'] = '\u754c' * 100
        target = self.root / 'bounded.cuttr'
        self.engine.save(self.doc, target)
        with zipfile.ZipFile(target) as archive:
            size = archive.getinfo('project.json').file_size
        with patch('worker.MAX_PROJECT_MANIFEST_BYTES', size):
            self.engine.save(self.doc, target)
            self.assertEqual(Engine(self.root / 'at-limit').load(target), self.doc)
        original = target.read_bytes()
        with patch('worker.MAX_PROJECT_MANIFEST_BYTES', size - 1):
            with self.assertRaisesRegex(ValueError, 'manifest exceeds'):
                self.engine.save(self.doc, target)
            with self.assertRaisesRegex(ValueError, 'manifest exceeds'):
                Engine(self.root / 'over-limit').load(target)
        self.assertEqual(target.read_bytes(), original)
        self.assertEqual(list(self.root.glob('*.tmp')), [])

    def test_archive_limit_preserves_existing_save(self):
        target = self.root / 'bounded.cuttr'
        self.engine.save(self.doc, target)
        original = target.read_bytes()
        with zipfile.ZipFile(target) as archive:
            size = sum(item.file_size for item in archive.infolist())
        with patch('worker.MAX_PROJECT_ARCHIVE_BYTES', size - 1):
            with self.assertRaisesRegex(ValueError, 'archive exceeds'):
                self.engine.save(self.doc, target)
            with self.assertRaisesRegex(ValueError, 'archive exceeds'):
                Engine(self.root / 'over-limit').load(target)
        self.assertEqual(target.read_bytes(), original)
        self.assertEqual(list(self.root.glob('*.tmp')), [])

    def test_archive_path_traversal_is_rejected(self):
        target = self.root / 'bad.cuttr'
        with zipfile.ZipFile(target, 'w') as archive:
            archive.writestr('project.json', json.dumps(self.doc))
            archive.writestr('../outside', b'bad')
        with self.assertRaises(ValueError): self.engine.load(target)
        self.assertFalse((self.root / 'outside').exists())

    def test_nonfinite_graph_position_rejected(self):
        self.doc['layers'][0]['x'] = float('nan')
        with self.assertRaises(ValueError): self.engine.validate(self.doc)


if __name__ == '__main__':
    unittest.main(verbosity=2)
