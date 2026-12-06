"""Rebuild Cuttr's embedded monochrome glyphs with fontTools (artwork build only)."""
from pathlib import Path
from xml.etree import ElementTree

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.svgLib.path import parse_path

assets = Path(__file__).resolve().parents[1] / "src/Cuttr.App/Assets"
logo = ElementTree.parse(assets / "Cuttr.svg").find("{http://www.w3.org/2000/svg}path")
# Each glyph occupies a 64 by 64 design cell. Order matches AppIcons.cs.
paths = {
    "scissors": logo.attrib["d"],
    "folded": "M4 19H60V24H4Z M4 30H60V35H4Z M4 41H60V46H4Z",
    "expanded": "M4 9H60V14H4Z M4 30H60V35H4Z M4 51H60V56H4Z",
    "cutout": "M9 49 Q0 19 36 10 Q62 8 51 39 Q39 63 9 49 Z "
              "M16 46 Q37 57 47 37 Q55 14 37 16 Q8 21 16 46 Z "
              "M5 42H18V55H5Z M32 6H45V19H32Z M43 34H56V47H43Z",
    "merge": "M4 9H27L47 29V38H53L44 49L35 38H41V32L25 16H4Z "
             "M4 24H26L40 35V42L24 31H4Z M20 53H60V60H20Z",
}
glyphs = {".notdef": TTGlyphPen(None).glyph()}
for name, path in paths.items():
    pen = TTGlyphPen(None)
    # SVG and font axes point in opposite directions. Store quadratic outlines.
    parse_path(path, TransformPen(Cu2QuPen(pen, 0.5, reverse_direction=True),
                                 (16, 0, 0, -16, 0, 1024)))
    glyphs[name] = pen.glyph()
font = FontBuilder(1024, isTTF=True)
font.setupGlyphOrder(list(glyphs))
font.setupCharacterMap({0xE000 + i: name for i, name in enumerate(paths)})
font.setupGlyf(glyphs)
font.setupHorizontalMetrics({name: (1024, getattr(glyph, "xMin", 0)) for name, glyph in glyphs.items()})
font.setupHorizontalHeader(ascent=1024, descent=0)
font.setupNameTable({"familyName": "Cuttr Icons", "styleName": "Regular",
                     "fullName": "Cuttr Icons Regular", "psName": "CuttrIcons-Regular"})
font.setupOS2(sTypoAscender=1024, sTypoDescender=0, usWinAscent=1024, usWinDescent=0)
font.setupPost()
font.font.recalcTimestamp = False
font.font["head"].created = font.font["head"].modified = 2082844800
font.save(assets / "CuttrIcons.ttf")
