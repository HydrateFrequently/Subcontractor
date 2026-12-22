#!/usr/bin/env python3
"""Draw the protest slogans (from src/Contract.cs) as sign faces for the planned hand-held sign prop.
One atlas, 2 x 4 cells of 512 x 256: black hand-painted-looking capitals on cardboard. Run: python3 art/make_signs.py"""
import os, random, re, sys
from PIL import Image, ImageDraw, ImageFont

here = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(here, "..", "src", "Contract.cs"), encoding="utf-8").read()
slogans = re.findall(r'"([^"]+)"', re.search(r"Slogans\s*=\s*\{([^}]*)\}", src).group(1))
font_path = os.path.join(here, "..", "ui", "CityMcpMono.ttf")  # DejaVu Sans Mono, licence in ui/

W, H, COLS, ROWS = 512, 256, 2, 4
atlas = Image.new("RGB", (W * COLS, H * ROWS))
rnd = random.Random(7)
for i, text in enumerate(slogans[: COLS * ROWS]):
    cell = Image.new("RGB", (W, H), (205, 176, 128))  # cardboard
    d = ImageDraw.Draw(cell)
    for _ in range(900):  # a little grain
        x, y = rnd.randrange(W), rnd.randrange(H); c = rnd.randrange(185, 215)
        d.point((x, y), fill=(c, c - 30, c - 75))
    d.rectangle([6, 6, W - 7, H - 7], outline=(120, 95, 60), width=6)
    words, lines = text.split(), []
    for w in words:  # at most two lines
        if lines and len(lines[-1]) + 1 + len(w) <= max(10, len(text) // 2 + 1): lines[-1] += " " + w
        else: lines.append(w)
    size = 120
    while size > 20:
        f = ImageFont.truetype(font_path, size)
        boxes = [d.textbbox((0, 0), l, font=f) for l in lines]
        if max(b[2] - b[0] for b in boxes) <= W - 50 and sum(b[3] - b[1] for b in boxes) + 20 * (len(lines) - 1) <= H - 50: break
        size -= 4
    y = (H - (sum(b[3] - b[1] for b in boxes) + 20 * (len(lines) - 1))) // 2
    for l, b in zip(lines, boxes):
        x = (W - (b[2] - b[0])) // 2
        for dx, dy in ((0, 0), (1, 0), (0, 1)):  # thick marker strokes
            d.text((x - b[0] + dx, y - b[1] + dy), l, font=f, fill=(25, 20, 18))
        y += b[3] - b[1] + 20
    atlas.paste(cell.rotate(rnd.uniform(-1.5, 1.5), fillcolor=(205, 176, 128)), ((i % COLS) * W, (i // COLS) * H))
out = os.path.join(here, "ProtestSigns_BaseColor.png")
atlas.save(out)
print(out, len(slogans), "slogans")

# One texture set per sign for the game's asset importer (folder = asset name, <name>_BaseColor/_MaskMap/_Normal/_ControlMask.png).
# 512 x 512: top half the slogan (the front of the board), then plain cardboard (back and edges), then wood (the pole).
cells = [atlas.crop(((i % COLS) * W, (i // COLS) * H, (i % COLS + 1) * W, (i // COLS + 1) * H)) for i in range(min(len(slogans), COLS * ROWS))]
for i, cell in enumerate(cells):
    name = f"ProtestSign{i + 1:02d}"
    folder = os.path.join(here, "ProtestSign", name)
    os.makedirs(folder, exist_ok=True)
    tex = Image.new("RGB", (512, 512), (205, 176, 128))
    tex.paste(cell, (0, 0))
    d = ImageDraw.Draw(tex)
    for _ in range(600):
        x, y = rnd.randrange(512), rnd.randrange(256, 384); c = rnd.randrange(185, 215)
        d.point((x, y), fill=(c, c - 30, c - 75))
    for y in range(384, 512):  # wood grain along the pole
        for x in range(512):
            g = 120 + int(18 * ((x * 7 + (y * 3) % 11) % 23) / 23)
            tex.putpixel((x, y), (g, int(g * 0.72), int(g * 0.45)))
    tex.save(os.path.join(folder, name + "_BaseColor.png"))
    Image.new("RGBA", (512, 512), (0, 255, 0, 40)).save(os.path.join(folder, name + "_MaskMap.png"))  # not metal, no occlusion, rough
    Image.new("RGB", (512, 512), (128, 128, 255)).save(os.path.join(folder, name + "_Normal.png"))  # flat
    Image.new("RGBA", (512, 512), (0, 0, 0, 0)).save(os.path.join(folder, name + "_ControlMask.png"))  # no colour variation
print(len(cells), "sign texture sets in", os.path.join(here, "ProtestSign"))
