"""Rebuild the small, synthetic Photoshop fixture used by the WPF audit."""
from pathlib import Path
from PIL import Image
from psd_tools import PSDImage
from psd_tools.api.layers import Group, PixelLayer
from psd_tools.constants import BlendMode

target = Path(__file__).parent / 'fixtures' / 'grouped.psd'
target.parent.mkdir(exist_ok=True)
psd = PSDImage.new('RGBA', (64, 64))
PixelLayer.frompil(Image.new('RGBA', (64, 64), '#bb8899'), psd, name='Backdrop')
group = Group.new(psd, name='Folder')
group.opacity = 128
child = PixelLayer.frompil(Image.new('RGBA', (20, 20), '#4488cc'), group, name='Part', left=10, top=10)
child.blend_mode = BlendMode.MULTIPLY
psd.save(target)
print(target)
