"""Pioneer: N1a, N2a, N3a и металлическая M1a. Закрытые кассеты с полосой названия под окном."""
from samsung import *

SILVER = (206, 208, 210)
TAPES = {
    # модель, полоса: фон левой части, цветная метка, подпись, верх: белая наклейка или чёрный пластик
    "pioneer_n1a": ("N1a-60", (238, 238, 236), (226, 122, 34), ("TYPE I / NORMAL", "120μs EQ"), "paper"),
    "pioneer_n2a": ("N2a-90", SILVER, (122, 200, 62), ("TYPE I / NORMAL", "120μs EQ"), "dark"),
    "pioneer_n3a": ("N3a-46", SILVER, (44, 176, 164), ("TYPE I / NORMAL", "120μs EQ"), "dark"),
    "pioneer_m1a": ("M1a-60", (206, 178, 112), (206, 178, 112), ("TYPE IV / METAL", "70μs EQ"), "paper"),
}


def mark(color, size):
    """Знак: камертон в омеге."""
    im = Image.new("RGBA", (size * S, size * S)); d = ImageDraw.Draw(im); u = size * S / 40
    d.arc((4 * u, 3 * u, 36 * u, 35 * u), 125, 415, fill=color + (255,), width=round(4 * u))
    d.line((3 * u, 35 * u, 13 * u, 35 * u, 13 * u, 30 * u), fill=color + (255,), width=round(4 * u)); d.line((37 * u, 35 * u, 27 * u, 35 * u, 27 * u, 30 * u), fill=color + (255,), width=round(4 * u))
    d.arc((14 * u, 12 * u, 26 * u, 26 * u), 0, 180, fill=color + (255,), width=round(3 * u))
    for x in (15.5, 24.5): d.line((x * u, 10 * u, x * u, 19 * u), fill=color + (255,), width=round(3 * u))
    d.line((20 * u, 25 * u, 20 * u, 34 * u), fill=color + (255,), width=round(3 * u))
    return im


def label(key):
    model, plate, stripe, kind, top = TAPES[key]
    metal = key == "pioneer_m1a"
    def paint(l, d):
        d.rectangle((0, 0, W, H), fill=(26, 26, 28, 255))
        if top == "paper":
            d.rounded_rectangle(box(100, 64, 1098, 212), 10 * S, fill=(240, 239, 233, 255))
            for y in (132, 190): d.line(box(118, y, 1080, y), fill=(168, 168, 172, 255), width=S)
        else:
            d.line(box(100, 224, 1098, 224), fill=(58, 58, 62, 255), width=2 * S)
            for y in (132, 190): d.line(box(118, y, 1080, y), fill=(52, 52, 56, 255), width=S)
        # сторона и шумоподавление по бокам окна
        light = (232, 232, 230) if top == "paper" and not metal else (84, 84, 88)
        d.rounded_rectangle(box(118, 288, 180, 354), 6 * S, outline=light + (255,), width=3 * S)
        put(l, letters("A", "arialbd.ttf", 50, light), 149, 321)
        for i, s in enumerate(("NOISE", "REDUCTION", "□ ON", "□ OFF")): put(l, letters(s, "arialbd.ttf", 12, light), 1050, 294 + i * 18)
        # полоса названия
        y0, y1 = 436, 494
        d.rectangle(box(98, y0, 1100, y1), fill=(12, 12, 13, 255)); d.rectangle(box(98, y0, 440, y1), fill=plate + (255,))
        d.rectangle(box(98, y0, 1100, y1), outline=plate + (255,), width=3 * S)
        put(l, mark((18, 18, 20), 40), 136, 465); put(l, letters("PIONEER", "arialbd.ttf", 38, (18, 18, 20), 1.2), 294, 466)
        put(l, letters(model, "arial.ttf", 48, plate if metal else (240, 240, 238), 1.0), 556, 466)
        for x, w in ((682, 8), (698, 5)): d.rectangle(box(x, y0 + 3, x + w, y1 - 3), fill=plate + (255,))
        d.rectangle(box(714, y0 + 3, 752, y1 - 3), fill=stripe + (255,))
        put(l, letters(kind[0], "arial.ttf", 23, plate if metal else (236, 236, 234), 1.04), 776, 453, "l"); put(l, letters(kind[1], "arial.ttf", 21, plate if metal else (236, 236, 234), 1.04), 776, 479, "l")
    return paint


if __name__ == "__main__":
    for key in TAPES:
        im = closed(label(key)).transpose(Image.Transpose.ROTATE_90)
        for folder in OUT: im.save(os.path.join(folder, "pictures", key + ".jpg"), quality=93)
