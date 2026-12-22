#!/usr/bin/env python3
"""Draws the Subcontracting Office's own signs: the roof board (twice on the building) and the round sign above the entrance.

Writes art/OfficeSigns/RoofBoard.png, art/OfficeSigns/RoundSign.png and a preview, art/OfficeSigns_preview.png.
The pictures are meant to replace the game's "Advertise Here" boards on the office (not yet in the game: preview for the owner).
Needs Pillow and the Noto Sans fonts (/usr/share/fonts/noto).
"""
import pathlib
from PIL import Image, ImageDraw, ImageFont

ART = pathlib.Path(__file__).resolve().parent
OUT = ART / "OfficeSigns"
BOLD = "/usr/share/fonts/noto/NotoSans-Bold.ttf"
REG = "/usr/share/fonts/noto/NotoSans-Regular.ttf"
NAVY, STEEL, PAPER, INK, BLUE = (24, 38, 66), (138, 144, 153), (242, 239, 230), (77, 82, 90), (64, 132, 210)


def logo(size):
    """The mark: a contract with a signature on a navy disc, read at a glance from afar (no text)."""
    s = size * 4  # drawn large, then scaled down smoothly
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.ellipse((0, 0, s - 1, s - 1), fill=NAVY)
    d.ellipse((s * 0.04, s * 0.04, s * 0.96, s * 0.96), outline=STEEL, width=int(s * 0.025))
    x0, y0, x1, y1 = s * 0.30, s * 0.20, s * 0.70, s * 0.80
    d.rounded_rectangle((x0, y0, x1, y1), radius=s * 0.03, fill=PAPER)
    for i, w in enumerate((0.30, 0.30, 0.22)):
        y = y0 + s * (0.12 + 0.09 * i)
        d.line((x0 + s * 0.06, y, x0 + s * (0.06 + w), y), fill=STEEL, width=int(s * 0.035))
    # the signature: a quick wave
    pts = [(x0 + s * (0.06 + 0.02 * k), y1 - s * (0.12 + (0.035 if k % 2 else 0))) for k in range(14)]
    d.line(pts, fill=BLUE, width=int(s * 0.035), joint="curve")
    return im.resize((size, size), Image.LANCZOS)


def roof_board(w=1024, h=256):
    im = Image.new("RGBA", (w, h), NAVY + (255,))
    d = ImageDraw.Draw(im)
    d.rectangle((6, 6, w - 7, h - 7), outline=STEEL, width=6)
    m = logo(int(h * 0.72))
    im.alpha_composite(m, (int(h * 0.14), int(h * 0.14)))
    left = int(h * 0.14) * 2 + m.width
    name = "SUBCONTRACTING OFFICE"
    size = 120
    while ImageDraw.Draw(im).textlength(name, font=ImageFont.truetype(BOLD, size)) > w - left - 40:
        size -= 2
    d.text((left, h * 0.18), name, font=ImageFont.truetype(BOLD, size), fill=(255, 255, 255))
    d.text((left + 4, h * 0.62), "CITY CONTRACTS  ·  AI PLANNING", font=ImageFont.truetype(REG, int(h * 0.15)), fill=(190, 205, 225))
    return im


def main():
    OUT.mkdir(exist_ok=True)
    board, disc = roof_board(), logo(512)
    board.save(OUT / "RoofBoard.png")
    disc.save(OUT / "RoundSign.png")
    # The preview: the two boards and the round sign on a light grey ground, with labels.
    W, H = 1400, 900
    p = Image.new("RGBA", (W, H), (226, 229, 233, 255))
    d = ImageDraw.Draw(p)
    f = ImageFont.truetype(REG, 26)
    d.text((40, 24), "Subcontracting Office: its own signs, in place of \"Advertise Here\"", font=ImageFont.truetype(BOLD, 34), fill=INK)
    d.text((40, 90), "Roof boards (both sides of the roof edge)", font=f, fill=INK)
    p.alpha_composite(board.resize((900, 225), Image.LANCZOS), (40, 130))
    d.text((40, 390), "Round sign above the entrance: the mark only, as text would not read at that size", font=f, fill=INK)
    p.alpha_composite(logo(300), (40, 430))
    for s, x in ((120, 400), (60, 560), (30, 660)):
        p.alpha_composite(logo(s), (x, 430 + 300 - s))
    d.text((400, 750), "the round sign as it appears from further away", font=ImageFont.truetype(REG, 20), fill=INK)
    p.convert("RGB").save(ART / "OfficeSigns_preview.png")
    print("wrote", OUT / "RoofBoard.png", OUT / "RoundSign.png", ART / "OfficeSigns_preview.png")


if __name__ == "__main__":
    main()
