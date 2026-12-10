"""Package the Lucide vector contours as WinUI-compatible icon glyphs."""
import json
import sys
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

outlines, output = (Path(arg) for arg in sys.argv[1:])
records = json.loads(outlines.read_text(encoding="utf-8-sig"))
codes = {0xE001 + index: icon["name"] for index, icon in enumerate(records)}

# Native templates use these code points for text-field, menu and scrollbar glyphs.
codes.update({
    0xE70D: "ChevronDown", 0xE712: "ChevronUp", 0xE715: "Eye",
    0xE721: "Search", 0xE73E: "Check", 0xE76B: "ChevronLeft",
    0xE76C: "ChevronRight", 0xE8BB: "X", 0xE915: "Check",
    0xE974: "ChevronRight", 0xEDD9: "ChevronRight", 0xEDDA: "ChevronLeft",
    0xEDDB: "ChevronDown", 0xEDDC: "ChevronUp",
})
glyphs = {".notdef": TTGlyphPen(None).glyph()}
metrics = {".notdef": (1024, 0)}
for icon in records:
    pen = TTGlyphPen(None)
    left = 1024
    for contour in icon["contours"]:
        points = [(round(x * 1024 / 24), round(880 - y * 1024 / 24)) for x, y in contour]
        left = min(left, *[x for x, _ in points])
        pen.moveTo(points[0])
        for point in points[1:]:
            pen.lineTo(point)
        pen.closePath()
    glyphs[icon["name"]] = pen.glyph()
    metrics[icon["name"]] = (1024, left)

font = FontBuilder(1024, isTTF=True)
font.setupGlyphOrder(list(glyphs))
font.setupCharacterMap(codes)
font.setupGlyf(glyphs)
font.setupHorizontalMetrics(metrics)
font.setupHorizontalHeader(ascent=880, descent=-144)
font.setupNameTable({
    "familyName": "Nightframe Lucide", "styleName": "Regular",
    "uniqueFontIdentifier": "Nightframe Lucide Regular", "fullName": "Nightframe Lucide",
    "psName": "NightframeLucide", "version": "Version 1.0",
})
font.setupOS2(sTypoAscender=880, sTypoDescender=-144, usWinAscent=880, usWinDescent=144)
font.setupPost()
font.save(output / "NightframeLucide.ttf")

resources = [
    '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"',
    '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
    '    <FontFamily x:Key="LucideFont">ms-appx:///Assets/Icons/NightframeLucide.ttf#Nightframe Lucide</FontFamily>',
]
for code, icon in list(codes.items())[:len(records)]:
    resources.append(f'    <x:String x:Key="Icon{icon}">&#x{code:X};</x:String>')
resources.append('</ResourceDictionary>')
(output.parents[1] / 'LucideGlyphs.xaml').write_text("\n".join(resources) + "\n", encoding="utf-8")
