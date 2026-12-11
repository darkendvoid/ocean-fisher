"""Ocean Fisher's plugin icon: a three-masted ship on the sea behind a big blue Font Awesome fish.

    python3 tools/icon/make.py OceanFisher/images/icon.png
"""
import glob
import os
import sys

from PIL import Image, ImageDraw, ImageFilter, ImageFont

# The Font Awesome font Dalamud ships (XIVLauncher.Core on Linux keeps its assets here); FA_FONT overrides it.
FA = os.environ.get("FA_FONT") or sorted(glob.glob(os.path.expanduser("~/.xlcore/dalamudAssets/*/UIRes/FontAwesomeFreeSolid.otf")))[-1]
FISH = ""  # fa-fish
S = 1024
ACCENT = (51, 199, 189, 255)


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3)) + (255,)


def gradient(top, bot, y0, y1, img):
    d = ImageDraw.Draw(img)
    for y in range(y0, y1):
        d.line([(0, y), (S, y)], fill=lerp(top, bot, (y - y0) / max(1, y1 - y0 - 1)))


scene = Image.new("RGBA", (S, S))
HORIZON = 640
gradient((52, 78, 112), (150, 120, 120), 0, HORIZON, scene)          # dusk sky
gradient((30, 70, 104), (10, 24, 40), HORIZON, S, scene)             # sea

# ---- the ship, in the background (muted so the fish stands out)
ship = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(ship)
HULL, SAIL, MAST, TRIM = (34, 44, 60, 255), (214, 204, 182, 255), (52, 40, 34, 255), (120, 82, 52, 255)
deck = 600
d.polygon([(150, deck - 30), (880, deck - 30), (830, deck + 70), (210, deck + 70)], fill=HULL)       # hull
d.polygon([(800, deck - 30), (930, deck - 70), (880, deck - 30)], fill=HULL)                          # bow
d.rectangle([150, deck - 30, 880, deck - 18], fill=TRIM)                                               # rail
for x in range(240, 800, 70):
    d.ellipse([x, deck + 8, x + 18, deck + 26], fill=(20, 26, 36, 255))                                # portholes
masts = [(300, 230, 3), (520, 140, 4), (730, 250, 3)]                                                  # x, top, sails
for x, top, n in masts:
    d.rectangle([x - 8, top, x + 8, deck - 30], fill=MAST)
    span, y = 100 if n == 4 else 82, top + 30
    h = (deck - 70 - y) // n
    for i in range(n):
        w = span - (n - 1 - i) * 12
        bulge = 14
        d.polygon([(x - w + 10, y), (x + w - 10, y), (x + w + bulge // 2, y + h - 10), (x - w - bulge // 2, y + h - 10)], fill=SAIL)
        d.line([(x - w + 6, y), (x + w - 6, y)], fill=MAST, width=6)                                    # yard
        y += h
    d.polygon([(x + 8, top - 4), (x + 60, top + 12), (x + 8, top + 28)], fill=(196, 64, 64, 255))      # pennant
d.polygon([(745, 272), (935, deck - 72), (790, deck - 62)], fill=SAIL)                                 # jib
d.line([(730, 250), (935, deck - 72)], fill=MAST, width=5)
scene.alpha_composite(ship.filter(ImageFilter.GaussianBlur(1.2)))
haze = Image.new("RGBA", (S, S), (40, 60, 90, 70))                                                      # push it back
scene.alpha_composite(haze)

# waves in front of the hull
d = ImageDraw.Draw(scene)
for i, y in enumerate(range(HORIZON + 20, S, 70)):
    for x in range(-60 + (i % 2) * 70, S, 140):
        d.arc([x, y, x + 140, y + 46], 200, 340, fill=(90, 150, 190, 150 - i * 12), width=8)

# ---- the fish, front and centre
font = ImageFont.truetype(FA, 560)
l, t, r, b = d.textbbox((0, 0), FISH, font=font)
fx, fy = S / 2 - (l + r) / 2, 600 - (t + b) / 2
glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(glow).text((fx, fy), FISH, font=font, fill=(0, 0, 0, 210), stroke_width=34, stroke_fill=(0, 0, 0, 210))
scene.alpha_composite(glow.filter(ImageFilter.GaussianBlur(22)))
fish = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(fish).text((fx, fy), FISH, font=font, fill=(255, 255, 255, 255), stroke_width=16, stroke_fill=(12, 40, 92, 255))
# blue gradient body, lighter on top
body = Image.new("RGBA", (S, S))
gradient((110, 196, 255), (26, 104, 224), int(fy + t), int(fy + b), body)
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).text((fx, fy), FISH, font=font, fill=255)
fish.paste(body, (0, 0), mask)
scene.alpha_composite(fish)

# ---- rounded-square frame like the user's other plugins
out = Image.new("RGBA", (S, S), (0, 0, 0, 0))
m = Image.new("L", (S, S), 0)
ImageDraw.Draw(m).rounded_rectangle([8, 8, S - 9, S - 9], 190, fill=255)
out.paste(scene, (0, 0), m)
ImageDraw.Draw(out).rounded_rectangle([8, 8, S - 9, S - 9], 190, outline=ACCENT, width=14)
out.resize((512, 512), Image.LANCZOS).save(sys.argv[1] if len(sys.argv) > 1 else "icon.png")
