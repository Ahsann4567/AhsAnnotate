#!/usr/bin/env python3
"""Generates Assets/icon.png + Assets/AhsAnnotate.ico for AhsAnnotate.

Motif: a wide page on a deep indigo->teal rounded square, a red ink
swoosh drawn across it by a pen nib. Gradient + shadow + gloss give the
realistic 3D feel; shapes stay bold so it reads at 16px.
Run: python3 tools/make_icon.py
"""
from PIL import Image, ImageDraw, ImageFilter
import math, os

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img, "RGBA")

def lerp(a, b, t): return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))

# --- Background rounded square: diagonal indigo -> teal gradient ---
bg = Image.new("RGBA", (S, S))
bd = ImageDraw.Draw(bg)
top, bottom = (79, 70, 229), (13, 148, 136)
for y in range(S):
    bd.line([(0, y), (S, y)], fill=lerp(top, bottom, y / S) + (255,))
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle([8, 8, S - 8, S - 8], radius=210, fill=255)
img.paste(bg, (0, 0), mask)
d = ImageDraw.Draw(img, "RGBA")
# rim light + gloss
d.rounded_rectangle([10, 10, S - 10, S - 10], radius=208, outline=(255, 255, 255, 70), width=5)
gloss = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(gloss).ellipse([-260, -420, 760, 300], fill=(255, 255, 255, 46))
gloss = gloss.filter(ImageFilter.GaussianBlur(60))
img.alpha_composite(Image.composite(gloss, Image.new("RGBA", (S, S), (0,0,0,0)), mask))
d = ImageDraw.Draw(img, "RGBA")

# --- Wide page with shadow ---
px0, py0, px1, py1 = 150, 250, 874, 774
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(shadow).rounded_rectangle([px0 + 14, py0 + 30, px1 + 14, py1 + 30],
                                         radius=42, fill=(0, 0, 0, 130))
img.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(26)))
d = ImageDraw.Draw(img, "RGBA")

page = Image.new("RGBA", (S, S), (0, 0, 0, 0))
pd = ImageDraw.Draw(page)
for y in range(py0, py1):
    t = (y - py0) / (py1 - py0)
    pd.line([(px0, y), (px1, y)], fill=lerp((255, 255, 255), (226, 232, 240), t) + (255,))
pmask = Image.new("L", (S, S), 0)
ImageDraw.Draw(pmask).rounded_rectangle([px0, py0, px1, py1], radius=42, fill=255)
img.paste(page, (0, 0), pmask)
d = ImageDraw.Draw(img, "RGBA")
d.rounded_rectangle([px0, py0, px1, py1], radius=42, outline=(148, 163, 184, 160), width=4)

# folded corner (top-right)
fold = 118
d.polygon([(px1 - fold, py0 + 4), (px1 - 4, py0 + fold), (px1 - fold, py0 + fold)],
          fill=(203, 213, 225, 255))
d.line([(px1 - fold, py0 + 4), (px1 - fold, py0 + fold), (px1 - 4, py0 + fold)],
       fill=(148, 163, 184, 200), width=4)

# faint text lines
for i, w in enumerate([430, 520, 360]):
    y = py0 + 92 + i * 66
    d.rounded_rectangle([px0 + 64, y, px0 + 64 + w, y + 26], radius=13,
                        fill=(148, 163, 184, 120))

# --- Red ink swoosh (cubic bezier, tapered) ---
def bez(p0, p1, p2, p3, t):
    u = 1 - t
    return (u**3*p0[0] + 3*u*u*t*p1[0] + 3*u*t*t*p2[0] + t**3*p3[0],
            u**3*p0[1] + 3*u*u*t*p1[1] + 3*u*t*t*p2[1] + t**3*p3[1])

pts = [bez((px0 + 70, py1 - 120), (px0 + 300, py1 - 330),
           (px0 + 430, py1 - 40), (px1 - 235, py1 - 215), t / 90) for t in range(91)]
for i in range(len(pts) - 1):
    w = 30 * (0.55 + 0.45 * math.sin(math.pi * i / len(pts)))
    d.line([pts[i], pts[i + 1]], fill=(220, 38, 38, 255), width=int(w))
    d.ellipse([pts[i][0] - w/2, pts[i][1] - w/2, pts[i][0] + w/2, pts[i][1] + w/2],
              fill=(220, 38, 38, 255))

# --- Pen nib at swoosh end, angled ---
ex, ey = pts[-1]
ang = math.radians(-38)
def rot(x, y):
    return (ex + x * math.cos(ang) - y * math.sin(ang),
            ey + x * math.sin(ang) + y * math.cos(ang))
nib = [rot(0, 0), rot(150, -52), rot(196, 0), rot(150, 52)]
d.polygon(nib, fill=(15, 23, 42, 255))
d.line([rot(6, 0), rot(150, 0)], fill=(226, 232, 240, 255), width=7)
hx, hy = rot(118, 0)
d.ellipse([hx - 17, hy - 17, hx + 17, hy + 17], fill=(226, 232, 240, 255))
# nib collar
collar = [rot(178, -46), rot(214, -46), rot(214, 46), rot(178, 46)]
d.polygon(collar, fill=(79, 70, 229, 255))
d.line([rot(178, -46), rot(214, -46)], fill=(165, 180, 252, 255), width=9)

root = os.path.join(os.path.dirname(__file__), "..", "Assets")
os.makedirs(root, exist_ok=True)
icon512 = img.resize((512, 512), Image.LANCZOS)
icon512.save(os.path.join(root, "icon.png"))
img.save(os.path.join(root, "AhsAnnotate.ico"),
         sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("icon.png + AhsAnnotate.ico written")
