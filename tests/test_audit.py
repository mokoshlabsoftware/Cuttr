"""Regressions for failures found during the implementation audit."""
import copy
import hashlib
import io
import json
import zipfile
import unittest

from PIL import Image
from psd_tools import PSDImage
from psd_tools.api.layers import Group, PixelLayer
from psd_tools.constants import BlendMode
import numpy as np
import test_project_rules


class AuditRules(unittest.TestCase):
    setUp = test_project_rules.ProjectRules.setUp
    tearDown = test_project_rules.ProjectRules.tearDown
    def archive(self, doc=None, replace=None, omit=(), extra=None):
        target = self.root / 'audit.cuttr'
        self.engine.save(doc or self.doc, target)
        with zipfile.ZipFile(target) as source:
            entries = {n: source.read(n) for n in source.namelist() if n not in omit}
        entries.update(replace or {})
        entries.update(extra or {})
        with zipfile.ZipFile(target, 'w') as destination:
            for name, data in entries.items():
                destination.writestr(name, data)
        return target

    def test_failed_load_cannot_overwrite_open_assets(self):
        first, second = self.doc['layers']
        old = self.engine.path(first['image']).read_bytes()
        target = self.archive(replace={first['image']: b'corrupt image'}, omit=[second['thumbnail']])
        self.engine.cache = {'existing': {'status': 'No mask'}}
        with self.assertRaises((ValueError, OSError)):
            self.engine.load(target)
        self.assertEqual(self.engine.path(first['image']).read_bytes(), old)
        self.assertEqual(self.engine.cache, {'existing': {'status': 'No mask'}})

    def test_missing_archive_asset_cannot_reuse_open_session_file(self):
        target = self.archive(omit=[self.doc['layers'][0]['image']])
        with self.assertRaisesRegex(ValueError, 'missing'):
            self.engine.load(target)

    def test_successful_load_remaps_collision_and_preserves_previous_pixels(self):
        layer = self.doc['layers'][0]
        original = self.engine.path(layer['image']).read_bytes()
        buffer = io.BytesIO()
        Image.new('RGBA', (layer['width'], layer['height']), 'red').save(buffer, format='PNG')
        changed = copy.deepcopy(self.doc)
        changed['layers'][0]['fingerprint'] = hashlib.sha256(buffer.getvalue()).hexdigest()
        target = self.archive(replace={layer['image']: buffer.getvalue(), 'project.json': json.dumps(changed)})
        loaded = self.engine.load(target)
        self.assertNotEqual(loaded['layers'][0]['image'], layer['image'])
        self.assertEqual(self.engine.path(layer['image']).read_bytes(), original)
        self.assertEqual(self.engine.path(loaded['layers'][0]['image']).read_bytes(), buffer.getvalue())

    def test_nonfinite_prompt_position_and_viewport_rejected(self):
        for field in ('graphX', 'graphY', 'graphZoom'):
            bad = copy.deepcopy(self.doc)
            bad[field] = float('nan')
            with self.assertRaises(ValueError): self.engine.validate(bad)
        self.doc['promptLists'][0]['y'] = float('inf')
        with self.assertRaises(ValueError): self.engine.validate(self.doc)

    def test_layer_parent_cycle_rejected(self):
        layer = self.doc['layers'][0]
        layer.update(kind='group', parentId=layer['id'])
        with self.assertRaisesRegex(ValueError, 'hierarchy'): self.engine.validate(self.doc)

    def test_windows_unsafe_paths_rejected(self):
        for name in ('source/a.png:stream', 'source\\a.png', 'source/../a.png', '/a.png', 'a./x.png'):
            with self.subTest(name=name), self.assertRaises(ValueError): self.engine.path(name)

    def test_duplicate_archive_names_rejected(self):
        target = self.archive(extra={'PROJECT.JSON': '{}'})
        with self.assertRaisesRegex(ValueError, 'duplicate'): self.engine.load(target)

    def test_legacy_cache_cannot_introduce_unverified_assets(self):
        target = self.archive(replace={'cache.json': '{"poison":{"image":"../outside"}}'})
        self.engine.load(target)
        self.assertEqual(self.engine.cache, {})

    def test_missing_selection_mask_invalidates_cached_cut(self):
        entry = {'status': 'Ready', 'image': self.doc['layers'][0]['image'], 'mask': 'missing.png'}
        self.assertFalse(self.engine.cache_valid(entry))
        self.assertFalse(self.engine.cache_valid({}))
        self.assertTrue(self.engine.cache_valid({'status': 'No mask', 'image': None, 'mask': None}))

    def test_hidden_group_preserves_child_visibility_setting(self):
        psd = PSDImage.new('RGBA', (64, 64))
        group = Group.new(psd, name='Hidden folder')
        PixelLayer.frompil(self.pixels, group, name='Visible child')
        group.visible = False
        psd.save(self.source)
        loaded = self.engine.import_psd(self.source)
        self.assertFalse(loaded['layers'][0]['visible'])
        self.assertTrue(loaded['layers'][1]['visible'])

    def test_complex_preview_preserves_group_opacity_blending_and_visibility(self):
        psd = PSDImage.new('RGBA', (64, 64))
        PixelLayer.frompil(Image.new('RGBA', (64, 64), '#bb8899'), psd, name='Backdrop')
        group = Group.new(psd, name='Folder')
        group.opacity = 128
        child = PixelLayer.frompil(Image.new('RGBA', (20, 20), '#4488cc'), group, name='Part', left=10, top=10)
        child.blend_mode = BlendMode.MULTIPLY
        hidden = PixelLayer.frompil(Image.new('RGBA', (20, 20), 'red'), group, name='Hidden', left=10, top=10)
        hidden.visible = False
        psd.save(self.source)
        loaded = self.engine.import_psd(self.source)
        with Image.open(self.engine.path(loaded['sourcePreview'])) as pixels:
            self.assertTrue(np.array_equal(np.array(pixels), np.array(psd.composite(layer_filter=lambda l: l.visible).convert('RGBA'))))
        loaded['layers'][1]['visible'] = False
        result = self.engine.preview(loaded)
        with Image.open(self.engine.path(result['image'])) as pixels:
            self.assertEqual(pixels.getpixel((15, 15)), (187, 136, 153, 255))
        loaded['sourcePreview'] = result['image']
        target = self.root / 'complex.cuttr'
        self.engine.save(loaded, target)
        self.source.unlink()
        other = test_project_rules.Engine(self.root / 'portable')
        reopened = other.load(target)
        reopened['layers'][1]['visible'] = True
        self.assertTrue(other.path(other.preview(reopened)['image']).is_file())


if __name__ == '__main__':
    import unittest
    unittest.main(verbosity=2)
