import copy
import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image, ImageDraw
from psd_tools import PSDImage

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'backend'))
from layer_stack import render_tree
from mask_mcp import read_source
from multi_division import divide_model
from worker import Engine


class LayerStackTest(unittest.TestCase):
    def test_split_replaces_depth_and_interleaved_branches_export_in_order(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            size = (80, 48)
            artwork = Image.new('RGBA', size, 'blue')
            arm_bounds = (25, 8, 47, 38)
            ImageDraw.Draw(artwork).rectangle(arm_bounds, fill='red')
            artwork.save(root / 'figure.png')

            def mask(name, bounds):
                image = Image.new('L', size)
                ImageDraw.Draw(image).rectangle(bounds, fill=255)
                path = root / (name + '.png')
                image.save(path)
                return str(path)

            engine = Engine(root / 'assets')
            doc = engine.open_layer_workspace(read_source(engine, str(root / 'figure.png')))
            arm_mask = mask('arm', arm_bounds)
            (arm, body), _ = divide_model(engine, doc, 'image', [dict(name='Arm', path=arm_mask)], 'Body',
                                          remainder_fill=dict(path=arm_mask))

            def export(document):
                path = root / 'stack.psd'
                engine.export(document, path)
                psd = PSDImage.open(path)
                order = [layer.name for layer in psd.descendants() if not layer.is_group()]
                pixel = psd.composite(force=True, ignore_preview=True).getpixel((35, 23))
                return order, pixel

            self.assertEqual(export(doc), (['Body', 'Arm'], (255, 0, 0, 255)))
            doc.pop('stackOrder')   # A legacy document starts at its saved composite order.
            self.assertEqual(export(doc), (['Body', 'Arm'], (255, 0, 0, 255)))
            (leg, torso), _ = divide_model(engine, doc, body['id'],
                                          [dict(name='Leg', path=mask('leg', (0, 0, 14, 47)))], 'Torso')
            self.assertEqual(export(doc), (['Torso', 'Leg', 'Arm'], (255, 0, 0, 255)))
            self.assertTrue(next(layer for layer in doc['layers'] if layer['id'] == body['id'])['isLatent'])

            steps = copy.deepcopy(doc['recipeSteps'])
            doc['stackOrder'].remove(arm['id'])
            doc['stackOrder'].insert(doc['stackOrder'].index(torso['id']), arm['id'])
            doc['stackOrder'].remove(leg['id'])
            doc['stackOrder'].insert(doc['stackOrder'].index(arm['id']), leg['id'])
            self.assertEqual(export(doc), (['Leg', 'Arm', 'Torso'], (0, 0, 255, 255)))
            project = root / 'stack.cuttr'
            engine.save(doc, project)
            loaded = Engine(root / 'reopened')
            reopened = loaded.load(project)
            self.assertEqual(reopened['stackOrder'], doc['stackOrder'])
            self.assertEqual(render_tree(reopened), render_tree(doc))
            self.assertEqual(reopened['recipeSteps'], steps)
            self.assertNotEqual(torso['folderId'], arm['folderId'])

            branch = next(folder for folder in doc['layerFolders'] if folder['id'] == torso['folderId'])
            branch['visible'] = False
            self.assertEqual(export(doc), (['Leg', 'Arm', 'Torso'], (255, 0, 0, 255)))
            branch['visible'] = True
            branch['isRenderGroup'] = True
            self.assertEqual(export(doc), (['Leg', 'Torso', 'Arm'], (255, 0, 0, 255)))


if __name__ == '__main__':
    unittest.main()
