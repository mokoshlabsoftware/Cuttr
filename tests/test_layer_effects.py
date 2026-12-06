import tempfile
import unittest
from pathlib import Path
import sys

import numpy as np
from PIL import Image, ImageDraw
from psd_tools import PSDImage

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"backend"))
from folder_effects import folder_composites
from layer_effects import NATIVE, apply_effects, lattice, selective_color, smart_blur, validate_effects
from worker import Engine
from layer_effects import correct_reconstruction
from reconstruction import patch_image


class LayerEffectsTest(unittest.TestCase):
    def test_lattice_density_is_independent_of_rendered_deformation(self):
        image = Image.new("RGBA",(90,65))
        ImageDraw.Draw(image).ellipse((22,12,68,50),fill="#FFC040")
        settings = dict(offsets=[0.0]*18, corrections={}, radius=0,threshold=20)
        settings["offsets"][8]=.06
        original=correct_reconstruction(image,settings)
        self.assertEqual(original.tobytes(),lattice(image,settings["offsets"]).tobytes())
        field=np.zeros((25,25,2))
        field[5:20,5:20,0]=.07
        settings["latticeField"]=field.ravel().tolist()
        warped=correct_reconstruction(image,settings)
        self.assertNotEqual(warped.tobytes(),original.tobytes())
        for rows,columns in ((2,2),(5,7),(13,3)):
            self.assertEqual(warped.tobytes(),correct_reconstruction(image,dict(settings,latticeRows=rows,latticeColumns=columns)).tobytes())
        invalid=dict(settings,kind="reconstruction",latticeRows=0,outlinePx=0,featherPx=0)
        with self.assertRaises(ValueError): validate_effects([invalid],attachment=True)

    def test_expanded_antialiased_edge_has_no_inverted_rim(self):
        # A sloping edge crosses the boundary of two processing tiles.
        coverage = Image.new("L", (800, 9))
        for y in range(9):
            end = 381 + y
            coverage.paste(255, (0, y, end, y+1))
            coverage.putpixel((end, y), 1)
        source = Image.new("RGBA", coverage.size, "white")
        self.assertEqual(patch_image(source, coverage, 0, 0).getchannel("A").tobytes(), coverage.tobytes())
        for outline, feather in ((4, 0), (0, 8), (8, 15)):
            alpha = patch_image(source, coverage, outline, feather).getchannel("A")
            for y in range(9):
                samples = list(alpha.crop((370,y,430,y+1)).tobytes())
                self.assertEqual(samples, sorted(samples, reverse=True))
                self.assertEqual((samples[0], samples[-1]), (255,0))
                if outline:
                    self.assertEqual(alpha.getpixel((381+y,y)),255)

    def test_brightness_contrast_preserve_generated_alpha(self):
        image = Image.new("RGBA",(1,1),(32,120,196,127))
        settings = dict(offsets=[0]*18, corrections={}, radius=0, threshold=20)
        self.assertEqual(correct_reconstruction(image,settings).tobytes(),image.tobytes())
        bright = correct_reconstruction(image,dict(settings,brightness=20)).getpixel((0,0))
        self.assertEqual(bright,(83,171,247,127))
        contrast = correct_reconstruction(image,dict(settings,contrast=30)).getpixel((0,0))
        self.assertLess(contrast[0],32)
        self.assertGreater(contrast[2],196)
        self.assertEqual(contrast[3],127)

    def test_native_stack_and_identity(self):
        image=Image.new("RGBA",(96,80))
        ImageDraw.Draw(image).polygon([(8,9),(56,21),(76,66),(18,58)], fill="#E38F54")
        for kind in sorted(NATIVE):
            with self.subTest(kind=kind):
                fx=dict(kind=kind,colorHex="#FFFFFFFF",width=12,blur=20,offsetX=18,offsetY=12,
                        skewX=30,perspectiveX=.25,amount=.65,aberration=20,
                        gradient=dict(stops=[dict(offset=0,colorHex="#FF2040FF"),dict(offset=1,colorHex="#FFFF0000")]))
                validate_effects([fx])
                self.assertNotEqual(apply_effects(image,[fx]).tobytes(),image.tobytes())
                self.assertEqual(apply_effects(image,[dict(fx,visible=False)]).tobytes(),image.tobytes())
        red=dict(kind="ColorOverlay",colorHex="#FFFF0000")
        blue=dict(kind="ColorOverlay",colorHex="#FF0000FF")
        self.assertEqual(apply_effects(image,[red,blue]).getpixel((40,32)),(0,0,255,255))
        self.assertEqual(apply_effects(image,[blue,red]).getpixel((40,32)),(255,0,0,255))

    def test_nested_folder_filters_the_composite_and_exports_it(self):
        with tempfile.TemporaryDirectory() as work:
            e=Engine(work)
            lower=Image.new("RGBA",(64,64),"red")
            upper=Image.new("RGBA",(32,64),"blue")
            a=e.source_layer(lower,"a","Bottom")
            b=e.source_layer(upper,"b","Top")
            doc=dict(version=1,name="FX",width=64,height=64,layers=[a,b],promptLists=[],connections=[],outputs=[],results=[],
                     hasProcessed=False,outputStale=False,threshold=.25,graphZoom=1,graphX=0,graphY=0)
            e.open_layer_workspace(doc)
            # Turn the imported stack into ordinary working layers in nested organizational folders.
            for l in doc["layers"]:
                l["isInitialImage"]=False
            blur=dict(kind="BoxBlur",blur=32)
            def folder(id,parent,fx):
                return dict(id=id,name=id,parentFolderId=parent,scope="Source",visible=True,effects=fx)
            doc["layerFolders"] += [folder("outer",None,[blur]),folder("inner","outer",[])]
            a["folderId"]="outer";b["folderId"]="inner";b["left"]=16
            reference=lower.copy();reference.alpha_composite(upper,(16,0));reference=apply_effects(reference,[blur])
            mapping=folder_composites(e,doc)
            image=Image.open(e.path(mapping["outer"]["image"])).convert("RGBA")
            self.assertEqual(image.tobytes(),reference.tobytes())
            self.assertTrue(0<image.getpixel((16,32))[0]<255)
            project=Path(work)/"folder.cuttr";e.save(doc,project)
            loaded=e.open_layer_workspace(e.load(project))
            for masked in (True,False):
                loaded["exportWithMask"]=masked
                psd=Path(work)/f"folder-{masked}.psd";e.export(loaded,psd)
                group=next(g for g in PSDImage.open(psd) if g.name=="outer")
                self.assertEqual(len(group),1)
                self.assertEqual(group[0].topil().convert("RGBA").getpixel((16,32)),image.getpixel((16,32)))
            doc["layerFolders"][-1]["visible"]=False
            hidden=folder_composites(e,doc)
            with Image.open(e.path(hidden["outer"]["image"])) as rendered:
                self.assertEqual(rendered.getpixel((16,32)),(255,0,0,255))

    def test_correction_stages_on_transparent_pixels(self):
        image=Image.new("RGBA",(60,60),"#888888")
        image.putpixel((30,30),(150,150,150,255))
        image.putpixel((29,30),(0,0,0,255))
        image.putpixel((10,10),(0,0,0,0))
        blurred=smart_blur(image,3,20)
        self.assertLess(blurred.getpixel((30,30))[0],150)
        self.assertEqual(blurred.getpixel((29,30))[0],0)
        self.assertEqual(blurred.getchannel("A").tobytes(),image.getchannel("A").tobytes())
        corrected=selective_color(image,{"Neutrals":[20,0,0,0]})
        self.assertLess(corrected.getpixel((8,8))[0],image.getpixel((8,8))[0])
        offsets=[0.0]*18;offsets[8]=.2
        warped=lattice(image,offsets)
        self.assertNotEqual(image.tobytes(),warped.tobytes())
