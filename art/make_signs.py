#!/usr/bin/env python3
"""Draw the protest slogans (from src/Contract.cs) as faces for the hand-held sign prop, in several colours.

Each slogan comes in VARIANTS colour schemes (board and lettering), rotated so that every scheme is used.
Letters are drawn one by one, each a little off in size, angle and line; then the strokes wobble, the edges fray
and the ink runs uneven, like marker on board (see lettering()). Some signs get a painted underline.
Output, one texture set per sign for the game's asset importer (folder = asset name):
  art/ProtestSign/ProtestSign<slogan><variant letter>/<name>_BaseColor.png, _MaskMap, _Normal, _ControlMask
  512 x 512: top half the slogan (front of the board), then the plain board (back, edges), then wood (pole).
And art/ProtestSigns_BaseColor.png, all faces on one sheet, to look at.
Run: python3 art/make_signs.py, then art/make_sign_prop.py in Blender."""
import os, random, re, shutil
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

here = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(here, "..", "src", "Contract.cs"), encoding="utf-8").read()
slogans = re.findall(r'"([^"]+)"', re.search(r"Slogans\s*=\s*\{([^}]*)\}", src).group(1))
# Noto Sans Black (SIL Open Font License); only the drawn letters end up in the textures.
FONT = next(p for p in ("/usr/share/fonts/noto/NotoSans-Bold.ttf", "/usr/share/fonts/noto/NotoSans-Black.ttf",
                        os.path.join(here, "..", "ui", "CityMcpMono.ttf")) if os.path.exists(p))

# name: board colour, grain spread, lettering colour, accent (underline) colour or None
SCHEMES = [
    ("cardboard", (200, 170, 122), 14, (28, 22, 20), (170, 30, 30)),
    ("white", (238, 236, 228), 6, (190, 25, 30), None),
    ("yellow", (246, 226, 60), 8, (20, 20, 25), (200, 30, 30)),
    ("pink", (240, 176, 196), 8, (30, 35, 110), None),
    ("blue", (160, 200, 232), 8, (20, 20, 30), (210, 40, 40)),
    ("green", (150, 232, 96), 8, (25, 25, 35), None),
    ("white2", (240, 238, 232), 6, (25, 40, 120), (200, 30, 30)),
    ("cardboard2", (214, 186, 140), 14, (110, 12, 16), None),
]
VARIANTS = 3
W, H = 512, 256


def contrast(a, b):
    def lum(c):
        c = [x / 255 for x in c]
        c = [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c]
        return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2]
    la, lb = sorted((lum(a), lum(b)), reverse=True)
    return (la + 0.05) / (lb + 0.05)


def board(size, colour, spread, rnd):
    img = Image.new("RGB", size, colour)
    d = ImageDraw.Draw(img)
    for _ in range(size[0] * size[1] // 250):
        x, y = rnd.randrange(size[0]), rnd.randrange(size[1]); k = rnd.randint(-spread, spread)
        d.point((x, y), fill=tuple(max(0, min(255, c + k)) for c in colour))
    return img


def smooth_noise(w, h, cell, rnd):
    """Smooth random field in -1..1: a coarse random grid, scaled up with bicubic interpolation."""
    g = np.array([[rnd.uniform(-1, 1) for _ in range(w // cell + 3)] for _ in range(h // cell + 3)], dtype=np.float32)
    img = Image.fromarray(((g + 1) * 127.5).astype(np.uint8)).resize(((w // cell + 3) * cell, (h // cell + 3) * cell), Image.BICUBIC)
    return np.asarray(img, dtype=np.float32)[:h, :w] / 127.5 - 1


def lettering(lines, f, rnd, w, h):
    """The letters as an ink mask (0..1), drawn by hand: each letter a little bigger or smaller, tilted, off the line;
    a long line a little smaller; then the strokes wobble and their edges fray like marker on board."""
    S = 2  # draw at double size, smooth on the way down
    mask = Image.new("L", (w * S, h * S), 0)
    asc, desc = f.getmetrics()
    lh = asc * 0.8
    gap = 16
    total = lh * len(lines) + gap * (len(lines) - 1)
    y = (h - total) / 2 + rnd.uniform(-6, 6)
    big = ImageFont.truetype(f.path, f.size * S)
    for l in lines:
        widths = [f.getlength(ch) * (1.5 if ch == ' ' else 1.0) for ch in l]  # a clear gap between words
        wobble = [rnd.uniform(0.93, 1.07) for _ in l]
        lw = sum(c * k for c, k in zip(widths, wobble))
        room = w - 84
        squeeze = min(1.0, room / lw)  # a long line is written smaller as a whole, not squeezed at its end
        x = (w - lw * squeeze) / 2 + rnd.uniform(-1, 1) * min(14, (room - lw * squeeze) / 2 + 6)  # not quite centred
        drift = rnd.uniform(-0.04, 0.04)  # the line runs a little up or down
        for k, (ch, cw) in enumerate(zip(l, widths)):
            sx = squeeze * wobble[k]
            sy = squeeze * rnd.uniform(0.9, 1.1)
            if ch != " ":
                gw, gh = int(cw * S * 1.6) + 60, int((asc + desc) * S * 1.4) + 60
                glyph = Image.new("L", (gw, gh), 0)
                ImageDraw.Draw(glyph).text((30, 30), ch, font=big, fill=255)
                glyph = glyph.resize((max(1, int(gw * sx)), max(1, int(gh * sy))), Image.BICUBIC).rotate(rnd.uniform(-7, 7), resample=Image.BICUBIC)
                px = (x + rnd.uniform(-2, 2)) * S - 30 * sx
                py = (y + drift * (x - w / 2) + rnd.uniform(-5, 5) + lh * (1 - squeeze) / 2) * S - 30 * sy - (asc - lh) * S * 0.9 * squeeze
                mask.paste(255, (int(px), int(py)), glyph)
            x += cw * sx
        y += lh + gap
    m = np.asarray(mask, dtype=np.float32) / 255
    H2, W2 = m.shape
    # wobble: shift every pixel by a smooth random amount, so straight strokes bend a little
    dx = smooth_noise(W2, H2, 48, rnd) * 4 * S
    dy = smooth_noise(W2, H2, 48, rnd) * 4 * S
    yy, xx = np.mgrid[0:H2, 0:W2]
    m = m[np.clip((yy + dy).astype(int), 0, H2 - 1), np.clip((xx + dx).astype(int), 0, W2 - 1)]
    # uneven ink: strokes a bit thicker in some places, thinner in others; frayed edges
    thick = smooth_noise(W2, H2, 64, rnd) * 0.18
    fray = np.array([[rnd.random() for _ in range(W2 // 2 + 1)] for _ in range(H2 // 2 + 1)], dtype=np.float32).repeat(2, 0).repeat(2, 1)[:H2, :W2]
    blur = np.asarray(Image.fromarray((m * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(2.2 * S)), dtype=np.float32) / 255
    ink = np.clip((blur - (0.45 - thick + (fray - 0.5) * 0.12)) * 6, 0, 1)
    out = Image.fromarray((ink * 255).astype(np.uint8)).resize((w, h), Image.LANCZOS)
    return np.asarray(out, dtype=np.float32) / 255, y


def face(text, scheme, rnd):
    name, bg, spread, ink_c, accent = scheme
    cell = board((W, H), bg, spread, rnd)
    d = ImageDraw.Draw(cell)
    edge = tuple(int(c * 0.72) for c in bg)
    d.rectangle([4, 4, W - 5, H - 5], outline=edge, width=5)
    words, lines = text.split(), []
    for wd in words:  # two or three short lines
        if lines and len(lines[-1]) + 1 + len(wd) <= max(9, len(text) // 2 + 1): lines[-1] += " " + wd
        else: lines.append(wd)
    size = 140
    while size > 20:
        f = ImageFont.truetype(FONT, size)
        asc, _ = f.getmetrics()
        if max(f.getlength(l) for l in lines) * 1.1 <= (W - 76) * 1.08 and asc * 0.8 * len(lines) + 16 * (len(lines) - 1) <= H - 64: break
        size -= 3
    ink, ybottom = lettering(lines, f, rnd, W, H)
    # the paint is not even: a little lighter where the marker ran dry
    dry = 1 - np.clip(smooth_noise(W, H, 40, rnd), 0, 1) * 0.25
    a = (ink * dry)[..., None]
    base = np.asarray(cell, dtype=np.float32)
    base = base * (1 - a) + np.array(ink_c, dtype=np.float32) * a
    cell = Image.fromarray(base.astype(np.uint8))
    if accent and contrast(accent, bg) > 2.5:  # a painted underline under the last line
        d = ImageDraw.Draw(cell)
        x0, x1 = 60 + rnd.uniform(-10, 20), W - 60 + rnd.uniform(-20, 10)
        yy = min(H - 22, ybottom - 4)
        pts = [(x0 + (x1 - x0) * t / 10, yy + rnd.uniform(-3, 3) + t * rnd.uniform(-0.4, 0.4)) for t in range(11)]
        d.line(pts, fill=accent, width=rnd.choice((6, 7, 8)), joint="curve")
    return cell


def main():
    rnd = random.Random(7)
    out_dir = os.path.join(here, "ProtestSign")
    if os.path.isdir(out_dir): shutil.rmtree(out_dir)  # generated, rebuilt every run
    faces = []
    for i, text in enumerate(slogans):
        for v in range(VARIANTS):
            scheme = SCHEMES[(i * VARIANTS + v) % len(SCHEMES)]
            assert contrast(scheme[1], scheme[3]) >= 4.5, scheme[0] + " lettering is hard to read"
            cell = face(text, scheme, rnd)
            faces.append(cell)
            name = f"ProtestSign{i + 1:02d}{'abcdefgh'[v]}"
            folder = os.path.join(out_dir, name)
            os.makedirs(folder)
            tex = Image.new("RGB", (512, 512))
            tex.paste(cell, (0, 0))
            tex.paste(board((512, 128), scheme[1], scheme[2], rnd), (0, 256))
            wood = Image.new("RGB", (512, 128))
            for y in range(128):
                for x in range(512):
                    g = 120 + int(18 * ((x * 7 + (y * 3) % 11) % 23) / 23)
                    wood.putpixel((x, y), (g, int(g * 0.72), int(g * 0.45)))
            tex.paste(wood, (0, 384))
            tex.save(os.path.join(folder, name + "_BaseColor.png"))
            Image.new("RGBA", (512, 512), (0, 255, 0, 40)).save(os.path.join(folder, name + "_MaskMap.png"))  # not metal, rough
            Image.new("RGB", (512, 512), (128, 128, 255)).save(os.path.join(folder, name + "_Normal.png"))  # flat
            Image.new("RGBA", (512, 512), (0, 0, 0, 0)).save(os.path.join(folder, name + "_ControlMask.png"))  # no tinting
    cols = VARIANTS
    sheet = Image.new("RGB", (W * cols, H * len(slogans)), (60, 60, 60))
    for k, cell in enumerate(faces):
        sheet.paste(cell, ((k % cols) * W, (k // cols) * H))
    sheet.save(os.path.join(here, "ProtestSigns_BaseColor.png"))
    print(len(faces), "signs:", len(slogans), "slogans x", VARIANTS, "colours, in", out_dir)


main()
