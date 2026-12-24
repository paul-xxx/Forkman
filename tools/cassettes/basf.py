"""Рисует четыре кассеты серии BASF для экрана кассеты (720x1280, как остальные картинки).

Корпус берётся из assets/cassette/pictures/ahf.jpg, наклейка рисуется заново. Катушки плеер
накладывает сам из набора reels/other, поэтому окно здесь только подложка.
Имя на наклейке задаёт BRAND: python tools/cassettes/basf.py [имя]
"""
import os, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage as nd
import matter
from shells import on_shell

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
OUT = [os.path.join(ROOT, p) for p in ("assets/cassette/pictures", "Android/Hoditman.Android/Assets/cassette/pictures")]
FONTS = "C:/Windows/Fonts/"
BRAND = sys.argv[1] if len(sys.argv) > 1 else "BASF"
S = 3                                             # рисуем втрое крупнее, потом уменьшаем
LEFT, TOP, RIGHT, BOTTOM = 96, 60, 1102, 504      # наклейка; лежачая кассета 1280x720
IVORY, GOLD = (226, 210, 160), (205, 174, 98)

TAPES = {
    # файл: название, цвет, подпись справа, полоса, текст полосы, цвет текста полосы, число
    "basf_super": ("CHROME SUPER II", (214, 66, 58), "90", (204, 52, 46), "TP II  CrO2", (250, 240, 232), "90"),
    "basf_chrome": ("CHROME MAXIMA II", IVORY, "TP II 90", (226, 112, 26), "TYPE II  CrO2", (255, 246, 228), "90"),
    "basf_reference": ("REFERENCE MAXIMA", (226, 228, 230), "TP II 90", (138, 141, 145), "TP II  CrO2", (244, 245, 246), "90"),
    "basf_metal": ("METAL MAXIMA", GOLD, "TP IV 90", (196, 164, 86), "TP IV  METAL", (32, 28, 20), "90"),
}


def font(name, size):
    return ImageFont.truetype(FONTS + name, round(size * S))


def text(d, x, y, s, f, fill, anchor="ls", squeeze=None):
    d.text((x * S, y * S), s, font=f, fill=fill, anchor=anchor)


def width(f, s):
    return f.getlength(s) / S


def draw(key):
    name, color, note, stripe, kind, kind_color, minutes = TAPES[key]
    big = Image.new("RGB", (1280 * S, 720 * S))
    d = ImageDraw.Draw(big)
    d.rectangle((LEFT * S, TOP * S, RIGHT * S, BOTTOM * S), fill=(23, 23, 25))
    # поле под запись: две тонкие линии, на них плеер пишет название и исполнителя
    for y in (194, 232):
        d.line((118 * S, y * S, 1080 * S, y * S), fill=(74, 74, 78), width=S)
    # цветная полоса снизу, над ней тонкая светлая кромка
    d.rectangle((LEFT * S, 428 * S, RIGHT * S, BOTTOM * S), fill=stripe)
    d.rectangle((LEFT * S, 424 * S, RIGHT * S, 426 * S), fill=tuple(min(255, c + 34) for c in stripe))
    # значок: красный квадрат с катушкой
    x, y, a = 120, 80, 52
    d.rectangle((x * S, y * S, (x + a) * S, (y + a) * S), fill=(206, 44, 40), outline=(240, 236, 230), width=2 * S)
    cx, cy = x + a / 2, y + a / 2
    for r, c in ((18, (240, 236, 230)), (13, (206, 44, 40)), (8, (240, 236, 230)), (3.5, (206, 44, 40))):
        d.ellipse(((cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S), fill=c)
    brand = font("arialbd.ttf", 66)
    text(d, 188, 130, BRAND, brand, (244, 244, 242))
    f = font("bahnschrift.ttf", 56)
    f.set_variation_by_axes([350, 88])
    small = font("bahnschrift.ttf", 26)
    small.set_variation_by_axes([400, 90])
    right = 1078
    text(d, right, 130, note, small, color, "rs")
    text(d, right - width(small, note) - 20, 130, name, f, color, "rs")
    left = 188 + width(brand, BRAND)
    assert right - width(small, note) - 20 - width(f, name) > left + 16, key
    k = font("bahnschrift.ttf", 36)
    k.set_variation_by_axes([450, 95])
    text(d, 124, 479, kind, k, kind_color)
    text(d, 1074, 484, minutes, font("arialbd.ttf", 52), kind_color, "rs")
    text(d, 600, 479, "A", font("arialbd.ttf", 42), kind_color, "ms")
    label = big.resize((matter.W, matter.H), Image.Resampling.LANCZOS)
    if key in ("basf_metal", "basf_reference"):                    # полоса под металл: шлифовка и вертикальный перелив
        px = np.asarray(label).astype(np.float32); y = np.arange(matter.H) / matter.S
        brushed = nd.gaussian_filter1d(np.random.default_rng(4).normal(0, 1, px.shape[:2]), 30, axis=1); brushed /= brushed.std()
        k = np.interp(y, [428, 442, 458, 480, 504], [0.80, 1.18, 1.06, 0.92, 0.80])[:, None] * (1 + brushed * 0.022); zone = ((y >= 427) & (y <= 505))[:, None]
        ink = np.abs(px - np.array(stripe, np.float32)).sum(-1) < 90          # сами буквы остаются ровными
        px = np.where((zone & ink)[..., None], px * k[..., None], px); label = Image.fromarray(px.clip(0, 255).astype(np.uint8))
    return on_shell(label, sheen=0.055, fibre=0.35).transpose(Image.Transpose.ROTATE_90)


if __name__ == "__main__":
    for key in TAPES:
        picture = draw(key)
        for folder in OUT:
            picture.save(os.path.join(folder, key + ".jpg"), quality=93, subsampling=0)
        print(key, picture.size)
