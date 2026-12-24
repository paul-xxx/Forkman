"""Рисует четыре кассеты серии BASF для экрана кассеты (720x1280, как остальные картинки).

Корпус берётся из assets/cassette/pictures/ahf.jpg, наклейка рисуется заново. Катушки плеер
накладывает сам из набора reels/other, поэтому окно здесь только подложка.
Имя на наклейке задаёт BRAND: python tools/cassettes/basf.py [имя]
"""
import os, sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont, ImageEnhance
import numpy as np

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


def unbrand(body):
    """Тиснение на корпусе закрываем той же сеткой пластика, взятой левее с подходящим шагом."""
    px = np.asarray(body).copy()
    x0, x1, y0, y1 = 948, 1098, 12, 52
    edge = px[y0:y1, x0 - 24:x0].astype(np.int32)
    shift = min(range(170, 420), key=lambda s: np.abs(px[y0:y1, x0 - 24 - s:x0 - s].astype(np.int32) - edge).sum())
    px[y0:y1, x0:x1] = px[y0:y1, x0 - shift:x1 - shift]
    return Image.fromarray(px)


def draw(key):
    name, color, note, stripe, kind, kind_color, minutes = TAPES[key]
    body = Image.open(os.path.join(ROOT, "assets/cassette/pictures/ahf.jpg")).convert("RGB")
    body = unbrand(ImageEnhance.Color(body.transpose(Image.Transpose.ROTATE_270)).enhance(0.45))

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
    label = big.resize((1280, 720), Image.Resampling.LANCZOS)

    # печать не идеально ровная: мелкое зерно и мягкий свет сверху
    px = np.asarray(label).astype(np.float32)
    rnd = np.random.default_rng(7)
    grain = rnd.normal(0, 1, (720, 1280))
    fiber = np.asarray(Image.fromarray(rnd.normal(128, 40, (720, 1280)).clip(0, 255).astype(np.uint8)).filter(ImageFilter.BoxBlur(1.2))).astype(np.float32) - 128
    light = 1.06 - 0.12 * np.linspace(0, 1, 720)[:, None] + 0.03 * np.sin(np.linspace(0, 3.1, 1280))[None, :]
    px = px * light[..., None] + (grain * 1.5 + fiber * 0.07)[..., None]
    if key in ("basf_metal", "basf_reference"):                    # металлическая полоса: вертикальный перелив
        sheen = np.interp(np.arange(720), [428, 445, 462, 504], [0.86, 1.14, 1.02, 0.84])[:, None, None]
        zone = np.zeros((720, 1, 1), bool)
        zone[428:505] = True
        px = np.where(zone, px * sheen, px)
    label = Image.fromarray(px.clip(0, 255).astype(np.uint8))

    mask = Image.new("L", (1280 * S, 720 * S))
    ImageDraw.Draw(mask).rounded_rectangle((LEFT * S, TOP * S, RIGHT * S, BOTTOM * S), 12 * S, fill=255)
    mask = mask.resize((1280, 720), Image.Resampling.LANCZOS)
    shade = Image.new("RGB", (1280, 720))                         # наклейка чуть утоплена в корпус
    body = Image.composite(shade, body, mask.filter(ImageFilter.GaussianBlur(4)).point(lambda v: int(v * 0.7)))
    body.paste(label, (0, 0), mask)
    reel = Image.open(os.path.join(ROOT, "assets/cassette/reels/other/frame_00.jpg")).transpose(Image.Transpose.ROTATE_270)
    body.paste(reel, (1280 - 1078, 240))
    return body.transpose(Image.Transpose.ROTATE_90)


if __name__ == "__main__":
    for key in TAPES:
        picture = draw(key)
        for folder in OUT:
            picture.save(os.path.join(folder, key + ".jpg"), quality=93, subsampling=0)
        print(key, picture.size)
