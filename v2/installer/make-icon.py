"""Render the OnlyPolemic desktop icon from geometry; Requires Pillow for release builds only."""
from math import cos, radians, sin
from pathlib import Path
from PIL import Image, ImageDraw

S = 4
ROOT = Path(__file__).resolve().parents[1] / "src" / "TelegramPoster.Desktop" / "Brand"
ROOT.mkdir(parents=True, exist_ok=True)

def rect(coords):
    return tuple(round(x*S) for x in coords)

def px(x):
    return round(x*S)

logo = Image.new("RGBA", (px(256),)*2)
mask = Image.new("L", logo.size)
ImageDraw.Draw(mask).rounded_rectangle(rect((9,9,247,247)), radius=px(53), fill=255)
ink = [(12,29,33), (22,74,66)]
background = Image.new("RGBA", logo.size)
fill = ImageDraw.Draw(background)
for y in range(px(256)):
    t = y/(px(256)-1)
    color = tuple(round(ink[1][i]*(1-t)+ink[0][i]*t) for i in range(3)) + (255,)
    fill.line((0,y,px(256),y), fill=color)
logo.paste(background, (0,0), mask)
draw = ImageDraw.Draw(logo)
draw.rounded_rectangle(rect((10,10,246,246)), radius=px(52), outline="#35766A", width=px(2))
# Open O. The gap gives the warm dot room without changing the mark's silhouette.
center = (126,129)
radius = 70
width = 17
ring = "#81F0CA"
draw.arc(rect((56,59,196,199)), -18, 313, fill=ring, width=px(width))
for angle in (-18,313):
    x, y = (center[0] + (radius-width/2)*cos(radians(angle)), center[1] + (radius-width/2)*sin(radians(angle)))
    w = width/2
    draw.ellipse(rect((x-w,y-w,x+w,y+w)), fill=ring)
# Play symbol with soft corners.
draw.polygon([rect(point) for point in [(110,103),(157,129),(110,155)]], fill="#F9FFFA")
draw.line([rect(point) for point in [(110,103),(157,129),(110,155),(110,103)]], fill="#F9FFFA", width=px(10), joint="curve")
for x,y in [(110,103),(157,129),(110,155)]:
    draw.ellipse(rect((x-5,y-5,x+5,y+5)), fill="#F9FFFA")
draw.ellipse(rect((179,54,204,79)), fill="#FFDA90")

art = logo.resize((256,256), Image.Resampling.LANCZOS)
art.save(ROOT / "OnlyPolemic.png", optimize=True)
art.save(ROOT / "OnlyPolemic.ico", sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])

