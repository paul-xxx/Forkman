"""The HODITMAN mark: an H whose strokes end in drops and melt into each other, and a dot.

    python tools/art/logo.py <repository root> [preview.png]

Writes the "no cover" picture, the Windows icon, the Android launcher icons and the Discord
art. The mark is a smooth union of capsules and circles, so it is sharp at any size.
Needs Pillow and numpy.
"""
import os
import sys

import numpy as np
from PIL import Image, ImageDraw

ACCENT = (222, 145, 44)
# canvas 720x720; every stroke: x1, y1, x2, y2, radius; every drop: x, y, rx, ry
STROKES = [(176, 428, 206, 316, 25), (322, 420, 372, 300, 31), (190, 378, 345, 356, 27)]
DROPS = [(170, 440, 33, 37), (211, 303, 37, 41), (318, 428, 47, 47), (388, 290, 61, 57)]
DOT = (517, 418, 60, 57)
MELT = 46


def field(size, box):
    """Signed distance of the mark (negative inside) over a square `box` = (x, y, side) of the canvas."""
    x0, y0, side = box
    t = (np.arange(size) + 0.5) / size * side
    x, y = np.meshgrid(x0 + t, y0 + t)

    def capsule(x1, y1, x2, y2, r):
        dx, dy = x2 - x1, y2 - y1
        k = np.clip(((x - x1) * dx + (y - y1) * dy) / (dx * dx + dy * dy), 0, 1)
        return np.hypot(x - x1 - k * dx, y - y1 - k * dy) - r

    def drop(cx, cy, rx, ry):
        k = np.hypot((x - cx) / rx, (y - cy) / ry)
        return (k - 1) * min(rx, ry)

    def melt(a, b):
        h = np.clip(0.5 + 0.5 * (b - a) / MELT, 0, 1)
        return b + (a - b) * h - MELT * h * (1 - h)

    d = capsule(*STROKES[0])
    for s in STROKES[1:]:
        d = melt(d, capsule(*s))
    for p in DROPS:
        d = melt(d, drop(*p))
    return np.minimum(d, drop(*DOT))


def mark(size, box):
    """Antialiased coverage 0..255."""
    d = field(size * 4, box) * (size * 4 / box[2])
    a = np.clip(0.5 - d, 0, 1).reshape(size, 4, size, 4).mean((1, 3))
    return Image.fromarray(np.round(a * 255).astype(np.uint8))


def bounds():
    d = field(1440, (0, 0, 720)) < 0
    ys, xs = np.where(d)
    return xs.min() / 2, ys.min() / 2, (xs.max() + 1) / 2, (ys.max() + 1) / 2


def framed(size, share, color, ground=None, radius=0.0):
    """The mark centred on a square, `share` of its width."""
    l, t, r, b = bounds()
    side = (r - l) / share
    box = ((l + r) / 2 - side / 2, (t + b) / 2 - side / 2, side)
    out = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    if ground:
        big = Image.new('L', (size * 4, size * 4))
        ImageDraw.Draw(big).rounded_rectangle((0, 0, size * 4 - 1, size * 4 - 1), radius * size * 4, fill=255)
        out.paste(Image.new('RGBA', (size, size), ground + (255,)), (0, 0), big.resize((size, size), Image.LANCZOS))
    ink = Image.new('RGBA', (size, size), color + (0,))
    ink.putalpha(mark(size, box))
    return Image.alpha_composite(out, ink)


def main():
    root = sys.argv[1]
    at = lambda *p: os.path.join(root, *p)

    blank = Image.new('RGB', (720, 720), (38, 38, 38))
    l, t, r, b = bounds()
    side = (r - l) / (484 / 720)
    blank.paste((77, 77, 77), (0, 0), mark(720, ((l + r) / 2 - side / 2, (t + b) / 2 - side / 2, side)))
    for p in (at('assets', 'ui'), at('PC', 'Hoditman.PC', 'assets', 'ui'), at('Android', 'Hoditman.Android', 'Assets', 'ui')):
        blank.save(os.path.join(p, 'no_track.png'))

    white = (255, 255, 255)
    for p in (at('assets', 'app'), at('PC', 'Hoditman.PC', 'assets', 'app')):
        framed(1024, 0.97, white).save(os.path.join(p, 'hoditman.png'))
        framed(256, 0.97, white).save(os.path.join(p, 'hoditman-256.png'))
        sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
        icons = [framed(s, 0.97, white) for s in sizes]
        icons[-1].save(os.path.join(p, 'hoditman.ico'), format='ICO', append_images=icons[:-1], sizes=[(s, s) for s in sizes])

    res = at('Android', 'Hoditman.Android', 'Resources')
    for density, k in (('mdpi', 1), ('hdpi', 1.5), ('xhdpi', 2), ('xxhdpi', 3), ('xxxhdpi', 4)):
        plate = framed(int(48 * k), 0.53, ACCENT, (10, 10, 10), 56 / 256)
        for folder in ('drawable-' + density, 'mipmap-' + density):
            if os.path.isdir(os.path.join(res, folder)):
                plate.save(os.path.join(res, folder, 'ic_launcher.png'))
        framed(int(108 * k), 0.355, ACCENT).save(os.path.join(res, 'mipmap-' + density, 'ic_launcher_foreground.png'))

    os.makedirs(at('tools', 'discord'), exist_ok=True)
    framed(1024, 0.7, ACCENT, (10, 10, 10)).convert('RGB').save(at('tools', 'discord', 'app_icon_1024.png'))
    framed(1024, 0.7, ACCENT, (10, 10, 10)).convert('RGB').save(at('tools', 'discord', 'hoditman.png'))

    if len(sys.argv) > 2:
        sheet = Image.new('RGB', (1500, 520), (70, 70, 90))
        sheet.paste(blank.resize((500, 500), Image.LANCZOS), (10, 10))
        i = framed(500, 0.53, ACCENT, (10, 10, 10), 56 / 256)
        sheet.paste(i, (520, 10), i)
        for n, s in enumerate((256, 64, 32, 16)):
            w = framed(s, 0.97, white)
            sheet.paste(w, (1040 + (0, 280, 360, 410)[n], 20), w)
        sheet.save(sys.argv[2])


main()
