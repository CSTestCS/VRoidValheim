"""Generates package/icon.png (256x256, required by Thunderstore)."""
import sys
from PIL import Image, ImageDraw, ImageFont

out = sys.argv[1]
S = 256
img = Image.new("RGBA", (S, S))
d = ImageDraw.Draw(img)
for y in range(S):  # night-sky gradient
    t = y / S
    d.line([(0, y), (S, y)], fill=(int(20 + 40 * t), int(30 + 50 * t), int(70 + 60 * t), 255))
d.ellipse([60, 26, 196, 162], fill=(250, 214, 165, 255))           # face
d.pieslice([46, 10, 210, 176], 180, 360, fill=(120, 70, 160, 255))  # hair
d.rectangle([46, 92, 72, 190], fill=(120, 70, 160, 255))
d.rectangle([184, 92, 210, 190], fill=(120, 70, 160, 255))
d.polygon([(70, 30), (128, 4), (186, 30)], fill=(170, 170, 185, 255))  # viking helmet
d.polygon([(70, 30), (40, -10), (60, 40)], fill=(235, 230, 210, 255))
d.polygon([(186, 30), (216, -10), (196, 40)], fill=(235, 230, 210, 255))
for x in (102, 154):  # anime eyes
    d.ellipse([x - 13, 92, x + 13, 126], fill=(60, 120, 200, 255))
    d.ellipse([x - 5, 98, x + 3, 108], fill=(255, 255, 255, 255))
d.arc([112, 128, 144, 146], 20, 160, fill=(170, 60, 70, 255), width=3)
font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", 40)
for txt, y in (("VRoid", 168), ("Valheim", 208)):
    w = d.textlength(txt, font=font)
    d.text(((S - w) / 2 + 2, y + 2), txt, font=font, fill=(0, 0, 0, 200))
    d.text(((S - w) / 2, y), txt, font=font, fill=(255, 225, 120, 255))
img.save(out)
