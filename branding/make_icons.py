#!/usr/bin/env python3
"""Draws the EzShell logo: an E made of menu rows, with the selected row opening a submenu.

Writes branding/ezshell.svg, branding/ezshell.png and src/EzShell/Assets/EzShell.ico from the one set of
measurements below. Needs Pillow:  pip install pillow && python branding/make_icons.py

The tray loads the .ico frame that matches its size exactly, so every frame is drawn on whole pixels
rather than scaled down from the large one. Below 48 px the submenu arrow would only be a smudge: left out.
"""
import io
import itertools
import struct
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
FRAMES = (16, 20, 24, 28, 32, 36, 40, 48, 56, 64, 72, 80, 96, 128, 256)  # 100 % to 300 % tray scaling, then Explorer

# Measurements on a 64-unit square.
TILE_RADIUS, CORNER = 14, 2.5
MARGIN, ARM, GAP, ROW = 13, 9, 5, 10  # top to bottom: margin, arm, gap, selected row, gap, arm, margin
LEFT, SPINE, ARM_RIGHT, ROW_LEFT, ROW_RIGHT = 13, 10, 46, 28, 53
ARROW = ((45.5, 28.6), (49.1, 32), (45.5, 35.4))
ARROW_WIDTH, ARROW_MIN_SIZE = 2.6, 48

TOP, BOTTOM, LETTER, SELECTED = "#1A8F82", "#0A5A57", "#FFFFFF", "#FFC247"


def rows(size):
    """Whole-pixel margin, arm, gap and selected-row heights that fill the frame exactly and stay closest to the design."""
    k = size / 64
    best = None
    near = lambda v: range(max(1, int(v * k) - 1), int(v * k) + 3)
    for m, a, g in itertools.product(near(MARGIN), near(ARM), near(GAP)):
        r = size - 2 * (m + a + g)
        if r < a or g < 2:  # the selected row never looks thinner than the letter, and one-pixel gaps close up
            continue
        error = 2 * (m - MARGIN * k) ** 2 + 6 * (a - ARM * k) ** 2 + 2 * (g - GAP * k) ** 2 + (r - ROW * k) ** 2
        if best is None or error < best[0]:
            best = (error, m, a, g, r)
    return best[1:]


def draw(size):
    ss = 16 if size <= 64 else 8  # supersampling; straight edges sit on whole pixels, so only corners blend
    k, big = size / 64, size * ss
    m, a, g, r = rows(size)
    px = lambda v: max(1, round(v * k))
    left, spine, right = px(LEFT), px(SPINE), px(ARM_RIGHT)
    row_left, row_right = left + spine + px(GAP), size - px(64 - ROW_RIGHT)
    corner = CORNER * k * ss if size > 20 else 0  # under a pixel of rounding only blurs the ends

    rgb = lambda c: tuple(int(c[i:i + 2], 16) for i in (1, 3, 5))
    ramp = Image.new("RGB", (1, size))
    for y in range(size):
        t = (y + 0.5) / size
        ramp.putpixel((0, y), tuple(round(p + (q - p) * t) for p, q in zip(rgb(TOP), rgb(BOTTOM))))
    colour = ramp.resize((size, size))

    def mask(paint):
        layer = Image.new("L", (big, big))
        paint(ImageDraw.Draw(layer))
        return layer.resize((size, size), Image.BOX)

    def box(d, x0, y0, x1, y1, radius, fill=255, **kw):
        d.rounded_rectangle((x0 * ss, y0 * ss, x1 * ss - 1, y1 * ss - 1), radius, fill=fill, **kw)

    def letter(d):
        box(d, left, m, left + spine, size - m, corner)
        box(d, left, m, right, m + a, corner)
        box(d, left, size - m - a, right, size - m, corner)

    def arrow(d):
        pts, w = [(x * k * ss, y * k * ss) for x, y in ARROW], ARROW_WIDTH * k * ss
        d.line(pts, fill=255, width=round(w))
        for x, y in pts:
            d.ellipse((x - w / 2, y - w / 2, x + w / 2, y + w / 2), fill=255)

    colour.paste(LETTER, (0, 0), mask(letter))
    colour.paste(SELECTED, (0, 0), mask(lambda d: box(d, row_left, m + a + g, row_right, m + a + g + r, corner)))
    if size >= ARROW_MIN_SIZE:
        colour.paste(BOTTOM, (0, 0), mask(arrow))
    colour.putalpha(mask(lambda d: box(d, 0, 0, size, size, TILE_RADIUS * k * ss)))
    return colour


def frame_bytes(im):
    """PNG for 64 px and up; below that a classic 32-bit bitmap with its mask, which every icon reader understands."""
    if im.width >= 64:
        out = io.BytesIO()
        im.save(out, "PNG", optimize=True)
        return out.getvalue()
    n, stride = im.width, (im.width + 31) // 32 * 4
    flipped = im.transpose(Image.FLIP_TOP_BOTTOM)
    alpha, clear = flipped.getchannel("A").load(), bytearray(stride * n)
    for y, x in itertools.product(range(n), range(n)):
        if alpha[x, y] == 0:
            clear[y * stride + x // 8] |= 0x80 >> (x % 8)
    pixels = flipped.tobytes("raw", "BGRA")
    return struct.pack("<IiiHHIIiiII", 40, n, n * 2, 1, 32, 0, len(pixels) + len(clear), 0, 0, 0, 0) + pixels + bytes(clear)


def write_ico(path):
    frames = [(n, frame_bytes(draw(n))) for n in FRAMES]
    offset = 6 + 16 * len(frames)
    head = struct.pack("<HHH", 0, 1, len(frames))
    for n, data in frames:
        head += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    path.write_bytes(head + b"".join(data for _, data in frames))


def write_svg(path):
    c = CORNER
    turn = lambda dx, dy: f"a{c} {c} 0 0 1 {dx} {dy}"
    # One outline, clockwise from the top left: overlapping rectangles would show a seam where their edges blend.
    letter = (f"M{LEFT + c} {MARGIN}H{ARM_RIGHT - c}{turn(c, c)}v{ARM - 2 * c}{turn(-c, c)}H{LEFT + SPINE}V{64 - MARGIN - ARM}"
              f"H{ARM_RIGHT - c}{turn(c, c)}v{ARM - 2 * c}{turn(-c, c)}H{LEFT + c}{turn(-c, -c)}V{MARGIN + c}{turn(c, -c)}z")
    arrow = " ".join(f"{x},{y}" for x, y in ARROW)
    path.write_text(f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" role="img" aria-label="EzShell">
  <defs>
    <linearGradient id="tile" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="{TOP}"/>
      <stop offset="1" stop-color="{BOTTOM}"/>
    </linearGradient>
  </defs>
  <rect width="64" height="64" rx="{TILE_RADIUS}" fill="url(#tile)"/>
  <path d="{letter}" fill="{LETTER}"/>
  <rect x="{ROW_LEFT}" y="{MARGIN + ARM + GAP}" width="{ROW_RIGHT - ROW_LEFT}" height="{ROW}" rx="{c}" fill="{SELECTED}"/>
  <polyline points="{arrow}" fill="none" stroke="{BOTTOM}" stroke-width="{ARROW_WIDTH}" stroke-linecap="round" stroke-linejoin="round"/>
</svg>
""", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    write_svg(ROOT / "branding/ezshell.svg")
    draw(256).save(ROOT / "branding/ezshell.png", optimize=True)
    write_ico(ROOT / "src/EzShell/Assets/EzShell.ico")
    for n in FRAMES:
        print(n, "margin/arm/gap/row", *rows(n))
