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
