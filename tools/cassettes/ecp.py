"""Рисует линейку ECP: Extra Ferro, UF, Green Mount, Ultra Ferro.

Окно прозрачное, поэтому кассета состоит из слоёв (cassette/layers), а плёнку и катушки между ними
рисует сам плеер (OpenReels в ядре): back — что за плёнкой, front — корпус с вырезом, надписи и блики.
Готовая картинка целиком (cassette/pictures) нужна для списка в «Темах».
Координаты — лежачая кассета 1280x720, как у остальных картинок; в файл пишется повёрнутой.
"""
import math, os
import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont
from matter import *

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
OUT = [os.path.join(ROOT, p) for p in ("assets/cassette", "Android/Hoditman.Android/Assets/cassette")]
OUTPUT = 1.5                                                    # слои пишутся в полтора раза крупнее холста
LEFT, RIGHT, MID, HUB, WINDOW = 360, 834, 321, 122, 280        # центры катушек, радиус ступицы и окна
GOLD, WHITE = (222, 200, 92), (238, 240, 240)

TAPES = {
    "ecp_extra": dict(body=None, name="EXTRA FERRO·60", ink=(206, 212, 218), full=240),
    "ecp_uf": dict(body=(33, 34, 38), name="UF 90", ink=GOLD, full=262),
    "ecp_green": dict(body=(24, 92, 74), name="GREEN MOUNT·90", ink=WHITE, full=262),
    "ecp_ultra": dict(body=(40, 40, 42), name="ULTRA FERRO·46", ink=(120, 214, 226), full=218),
}


def new(color=(0, 0, 0, 0)): return Image.new("RGBA", (W, H), color)
def mask(): return Image.new("L", (W, H), 0)
def box(*v): return tuple(round(a * S) for a in v)
def circle(d, x, y, r, **k): d.ellipse(box(x - r, y - r, x + r, y + r), **k)


def letters(text, font, size, color, stretch=1.0, slant=0.0, spacing=0):
    """Надпись отдельной картинкой: растянуть, наклонить."""
    f = ImageFont.truetype("C:/Windows/Fonts/" + font, size * S * 2)
    w = sum(f.getlength(c) + spacing * S * 2 for c in text)
    im = Image.new("L", (int(w) + size * S * 2, int(size * S * 2.8)), 0)
    d, x = ImageDraw.Draw(im), size * S * 0.5
    for c in text:
        d.text((x, size * S * 2.1), c, font=f, fill=255, anchor="ls")
        x += f.getlength(c) + spacing * S * 2
    if slant: im = im.transform(im.size, Image.Transform.AFFINE, (1, slant, -slant * size * S * 2.1, 0, 1, 0), Image.Resampling.BICUBIC)
    im = im.crop(im.getbbox())
    im = im.resize((max(1, round(im.width * stretch / 2)), im.height // 2), Image.Resampling.LANCZOS)
    out = Image.new("RGBA", im.size, color + (0,))
    out.putalpha(im)
    return out


def put(layer, im, x, y, anchor="m"):
    """x, y — середина (или левый край) надписи."""
    a = np.asarray(im.getchannel("A"), np.float32); g = np.random.default_rng(im.width)
    im = im.copy(); im.putalpha(Image.fromarray((a * (0.95 - np.clip(nd.gaussian_filter(g.normal(0, 1, a.shape), 1.1) * 3 - 1.5, 0, 1) * 0.25)).clip(0, 255).astype(np.uint8)))
    layer.alpha_composite(im, (round(x * S - (im.width / 2 if anchor == "m" else 0)), round(y * S - im.height / 2)))


def shell_mask():
    m = mask(); d = ImageDraw.Draw(m)
    d.rounded_rectangle(box(28, 2, 1175, 717), 26 * S, fill=255)
    d.rounded_rectangle(box(20, 468, 1184, 660), 8 * S, fill=255)          # утолщение у головок
    return m


def trapezoid(grow=0):
    return [(a * S, b * S) for a, b in ((238 - grow, 541 - grow), (962 + grow, 541 - grow), (1010 + grow, 730), (190 - grow, 730))]


def window_mask():
    m = mask(); d = ImageDraw.Draw(m)
    circle(d, LEFT, MID, WINDOW, fill=255)
    circle(d, RIGHT, MID, WINDOW, fill=255)
    d.rectangle(box(LEFT, 250, RIGHT, 540), fill=255)
    d.polygon(trapezoid(12), fill=0)
    # впадина между окнами скруглена
    return m.filter(ImageFilter.GaussianBlur(9 * S)).point(lambda v: 255 if v > 127 else 0).filter(ImageFilter.GaussianBlur(S * 0.7))


def logo(color):
    """Знак и ECP: широкие тяжёлые буквы."""
    e = letters("ECP", "arialbd.ttf", 44, color, 1.72)
    a = e.height
    im = Image.new("RGBA", (a + 8 * S + e.width, a), color + (0,))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle((0, 0, a - 1, a - 1), 3 * S, fill=color + (255,))
    dark = (30, 28, 22, 255); u = a / 40
    d.arc((7 * u, 6 * u, 33 * u, 32 * u), 150, 400, fill=dark, width=round(3.2 * u))
    d.arc((13 * u, 13 * u, 27 * u, 27 * u), 20, 290, fill=dark, width=round(3 * u))
    d.line((6 * u, 34 * u, 17 * u, 30 * u, 26 * u, 35 * u, 35 * u, 30 * u), fill=dark, width=round(2.6 * u))
    im.alpha_composite(e, (a + 8 * S, 0))
    return im


def prints(layer, key, t):
    if key == "ecp_uf":
        put(layer, logo(GOLD), 597, 205)
        put(layer, letters("UF 90", "timesbd.ttf", 74, GOLD, 0.62), 597, 272)
        return
    put(layer, letters("PRECISION  MECHANISM", "bahnschrift.ttf", 14, WHITE, 1.1, 0, 1.5), 352, 128)
    put(layer, letters("HEAT RESISTANT CASSETTE SHELL", "bahnschrift.ttf", 14, WHITE, 1.1, 0, 1.2), 352, 149)
    put(layer, letters(t["name"], "ariblk.ttf", 33, t["ink"], 0.96, 0.2), 352, 180)
    put(layer, logo(GOLD), 597, 268)
    put(layer, letters("IECI/ TYPE I/", "bahnschrift.ttf", 15, WHITE, 1.05, 0, 0.8), 597, 366)
    put(layer, letters("POSITION NORMAL", "bahnschrift.ttf", 15, WHITE, 1.05, 0, 0.8), 597, 386)


def paper_tag(layer, x0, y0, x1, y1, lines, start):
    """Бумажная наклейка с линейками и тенью."""
    m = mask(); ImageDraw.Draw(m).rounded_rectangle(box(x0, y0, x1, y1), 7 * S, fill=255)
    im = Image.new("RGB", (W, H), (237, 233, 222)); d = ImageDraw.Draw(im)
    for y in lines: d.line(box(start, y, x1 - 16, y), fill=(142, 146, 158), width=S)
    layer.alpha_composite(shadow_of(m, 2, 4, 3.5, 0.55)); layer.alpha_composite(printed(im, m, 0.035, 1.6))


def sticker(layer):
    """Белая наклейка для записи; строки — по базовым линиям модели «ecp» в CassetteLayout."""
    paper_tag(layer, 194, 414, 1044, 508, (460, 497), 268)
    put(layer, letters("A", "timesi.ttf", 50, (30, 30, 34)), 230, 466)


def interior(color, ribs=True, liner=True):
    """Задняя половинка изнутри: матовый полупрозрачный пластик, скользкий вкладыш, тени по углам."""
    y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S
    h = noise(170) * 10 + noise(1.3) * 0.022
    if ribs:
        strip = mask(); d = ImageDraw.Draw(strip)
        for i in range(-4, 5): d.line(box(597 + i * 17, 262, 597 + i * 17, 404), fill=255, width=3 * S)
        h = h + bevel(strip, 2 * S) * 0.9
    n = normals(h); glow = 1.02 + 0.30 * np.exp(-(((x - 930) / 430) ** 2 + ((y - 170) / 250) ** 2)) - 0.22 * (y / 720)
    px = np.array(color, np.float32) * ((0.62 + 0.55 * lit(n)) * glow)[..., None] + (studio(n, 0.4) * 26)[..., None]
    if liner:                                              # вкладыш под мотками: видны дуги от трения
        for cx in (LEFT, RIGHT):
            r = np.hypot(x - cx, y - MID); v = nd.gaussian_filter1d(np.random.default_rng(int(cx)).normal(0, 1, 700), 1.2); px += (np.interp(r, np.arange(700), v / v.std()) * 1.7 * (r < 285))[..., None]
    corner = np.minimum(np.minimum(x - 28, 1175 - x), np.minimum(y - 2, 717 - y)); px *= (0.62 + 0.38 * np.clip(corner / 60, 0, 1) ** 0.6)[..., None]
    im = rgba(px, np.ones((H, W), np.float32))
    for cx in (LEFT, RIGHT):                               # отверстия под шпиндель
        r = np.hypot(x - cx, y - MID); im.alpha_composite(rgba((5, 5, 6), np.clip((72 - r) / 2, 0, 1))); im.alpha_composite(rgba((255, 255, 255), np.exp(-((r - 74) / 2.2) ** 2) * np.clip(((x - cx) * .4 + (y - MID) * .7) / 74, 0, 1) * 0.35))
    return im


def back(key):
    return interior({"ecp_extra": (168, 168, 160), "ecp_green": (122, 124, 118), "ecp_uf": (102, 96, 112)}.get(key, (112, 112, 114)))


def clear_shell(layer, shell, tint, haze):
    """Прозрачный корпус целиком: стенки, площадка головок, перемычки, ролики."""
    a = arr(shell); y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S
    d = nd.distance_transform_edt(a > 0.5) / S
    layer.alpha_composite(rgba(tint, a * (haze / 255 + 0.20 * np.exp(-d / 9))))                       # у края пластика больше
    glass_edge(layer, shell, ((1.2, 1.3, .85), (4.6, 1.9, -.42), (9.5, 1.1, .42), (13.5, 2.0, -.28), (21, 1.4, .20), (26, 2.4, -.12)))
    m = mask(); ImageDraw.Draw(m).polygon(trapezoid(-4), fill=255); m = m.filter(ImageFilter.GaussianBlur(4 * S)).point(lambda v: 255 if v > 127 else 0); m = ImageChops.multiply(m, shell)
    layer.alpha_composite(shadow_of(m, 1, -2, 6, 0.26)); layer.alpha_composite(rgba(tint, arr(m) * (0.17 + 0.05 * np.clip((600 - y) / 60, 0, 1))))
    glass_edge(layer, m, ((1.0, 1.1, .75), (4.0, 1.7, -.40), (8.5, 1.1, .34), (12, 2.2, -.18)))
    for b, p in (((262, 612, 300, 716), .45), ((372, 598, 392, 716), .35), ((478, 590, 500, 640), .40), ((694, 590, 716, 640), .40), ((802, 598, 822, 716), .35), ((896, 612, 934, 716), .45), ((58, 4, 156, 26), .5), ((1046, 4, 1144, 26), .5)):
        r = mask(); ImageDraw.Draw(r).rounded_rectangle(box(*b), 5 * S, fill=255); glass_edge(layer, r, ((0.9, 0.9, .8), (3.2, 1.3, -.45), (6.4, 0.9, .25)), p)
    for cx in (112, 1092):                                                              # направляющие ролики
        r = np.hypot(x - cx, y - 640); layer.alpha_composite(rgba((0, 0, 0), np.clip(1 - (np.hypot(x - cx - 3, y - 645) - 40) / 13, 0, 1) * 0.42 * (r > 41)))
        c = mask(); circle(ImageDraw.Draw(c), cx, 640, 43, fill=255); g = mask(); circle(ImageDraw.Draw(g), cx, 640, 33, fill=255); circle(ImageDraw.Draw(g), cx, 640, 19, fill=0)
        n = normals(bevel(c, 5 * S) - bevel(g, 3 * S) * 0.7); px = np.array((216, 214, 204), np.float32) * (0.40 + 0.80 * lit(n) + studio(n, .15) * 0.10)[..., None]
        layer.alpha_composite(rgba(px, arr(c) * 0.94)); hole(layer, cx, 640, 11)


def front(key, t):
    layer, shell = new(), shell_mask()
    clear = t["body"] is None
    if clear:
        clear_shell(layer, shell, (214, 216, 210), 30)
        glass = shell
    else:
        glass = window_mask()
        solid = ImageChops.subtract(shell, glass)
        layer.alpha_composite(plastic(t["body"], solid))
        inner_shadow(layer, glass, solid)
        edge(layer, glass, .5, .35, 2)
        # рельефная площадка у головок
        tm = mask(); ImageDraw.Draw(tm).polygon(trapezoid(), fill=255); tm = ImageChops.multiply(tm, shell)
        layer.alpha_composite(shadow_of(tm, 0, -3, 4, 0.45)); layer.alpha_composite(plastic(tuple(int(c * 0.92) for c in t["body"]), tm, 0.15, 6))
        g = mask(); d = ImageDraw.Draw(g)
        for y in range(556, 622, 7): d.rectangle(box(0, y, 1280, y + 4), fill=255)
        edge(layer, ImageChops.multiply(g, tm), .40, .75, 1.2)
        for x in (100, 1102):
            c = mask(); circle(ImageDraw.Draw(c), x, 574, 34, fill=255); edge(layer, c, .45, .7, 2)
        sign = mask(); ImageDraw.Draw(sign).polygon([(a * S, b * S) for a, b in ((114, 50), (134, 22), (154, 50))], fill=255)
        big = letters("A", "arialbd.ttf", 44, (0, 0, 0)); sign.paste(255, (round(1062 * S - big.width / 2), round(42 * S - big.height / 2)), big.getchannel("A")); moulded(layer, sign)
    for x, y in ((56, 30), (1147, 30), (56, 690), (1147, 690), (597, 594)): screw(layer, x, y)
    for x, r, sq in ((320, 23, False), (430, 19, True), (764, 19, True), (874, 23, False)): hole(layer, x, 672, r, sq)
    for cx in (LEFT, RIGHT): ring_light(layer, cx, MID, 52, HUB)
    gloss(layer, glass, .8 if not clear else .7)
    prints(layer, key, t)
    sticker(layer)
    layer.putalpha(ImageChops.multiply(layer.getchannel("A"), shell))
    return layer


def strand(whole, full, color=(74, 74, 82), p=0.3):
    """Плёнка от мотка к мотку через ролики — как OpenReels.Paths в ядре: сходит с мотка плавно."""
    total = full ** 2 - HUB ** 2; points = []
    for cx, rx, side, r in ((LEFT, 112, -1, math.sqrt(full ** 2 - p * total)), (RIGHT, 1092, 1, math.sqrt(HUB ** 2 + p * total))):
        dx, dy = 640 - MID, (rx - cx) * side; n = math.atan2(dy, dx) + math.acos((r - 43) / math.hypot(dx, dy)); at = lambda c, y, q, a: (c + side * q * math.sin(a), y + q * math.cos(a))
        a, b = at(cx, MID, r, n), at(rx, 640, 43, n); bow = lambda k: 2.4 * math.sin(math.pi * k)
        leg = [at(cx, MID, r, n + 1.4 * (1 - k / 14)) for k in range(14)] + [(a[0] + (b[0] - a[0]) * k / 16 - side * math.sin(n) * bow(k / 16), a[1] + (b[1] - a[1]) * k / 16 - math.cos(n) * bow(k / 16)) for k in range(17)] + [at(rx, 640, 43, n * k / 8) for k in range(7, -1, -1)]
        points += leg if side < 0 else leg[::-1]
    im = Image.new("RGBA", (W * 2, H * 2)); ImageDraw.Draw(im).line([(a * S * 2, b * S * 2) for a, b in points], fill=color + (255,), width=round(1.05 * S * 2), joint="curve")
    whole.alpha_composite(im.resize(whole.size, Image.Resampling.LANCZOS))


def hub(red, clip=None, teeth=(236, 234, 226)):
    """Ступица: бортик, рёбра, зажим ракорда, шесть зубцов; в отверстии — вал магнитофона с тремя лопастями,
    они упираются в зубцы и крутят катушку. Свет без направления — деталь вращается."""
    k, n = 6, 256; c = n * k / 2; field = lambda: Image.new("L", (n * k, n * k)); P = lambda r, a: (c + r * k * math.cos(a), c + r * k * math.sin(a))
    def disc(im, r, v=255): ImageDraw.Draw(im).ellipse((c - r * k, c - r * k, c + r * k, c + r * k), fill=v)
    def ring(r1, r0): im = field(); disc(im, r1); disc(im, r0, 0); return im
    body = ring(HUB, 50); ribs, grip, crown = field(), field(), ring(78, 50); d = ImageDraw.Draw(ribs)
    for i in range(12): a = math.radians(i * 30 + 8); d.line(P(72, a) + P(114, a), fill=255, width=5 * k)
    tooth = field()
    for i in range(6):
        a = math.radians(i * 60 + 30); q = lambda r, w: (c + (math.cos(a) * r - math.sin(a) * w) * k, c + (math.sin(a) * r + math.cos(a) * w) * k)
        for im in (crown, tooth): ImageDraw.Draw(im).polygon([q(58, -8.5), q(34, -6), q(34, 6), q(58, 8.5)], fill=255)
    ImageDraw.Draw(grip).arc((c - 111 * k, c - 111 * k, c + 111 * k, c + 111 * k), -62, -8, fill=255, width=25 * k)
    # вал магнитофона, как у кассет из прошивки: чёрный диск, три тёмных плеча упираются в зубцы, на торце — белые лапки
    arms, paws, shaft = field(), field(), field(); d, e = ImageDraw.Draw(arms), ImageDraw.Draw(paws)
    for i in range(3):
        a = math.radians(i * 120 + 47); d.line(P(20, a) + P(45, a), fill=255, width=9 * k)
        q = lambda r, w: (c + (math.cos(a) * r - math.sin(a) * w) * k, c + (math.sin(a) * r + math.cos(a) * w) * k); e.polygon([q(6, -4.6), q(25, -4.6), q(25, 4.6), q(6, 4.6)], fill=255)
    disc(shaft, 31); yy, xx = np.mgrid[0:n * k, 0:n * k].astype(np.float32) - c; r = np.hypot(xx, yy) / k
    h = bevel(body, 3 * k) + bevel(ring(HUB, 113), 4 * k) * 1.2 + bevel(crown, 5 * k) * 1.5 + bevel(ribs, 2.2 * k) * 1.2 + bevel(grip, 3 * k) * 1.2
    deep = bevel(shaft, 5 * k) * 0.9 + bevel(arms, 3 * k) + np.exp(-((r - 21) / .8) ** 2) * 1.2 * k + bevel(paws, 2.4 * k) * 1.7 - np.exp(-(r / 3.5) ** 2) * 3 * k
    color = np.full((n * k, n * k, 3), (224, 222, 212), np.float32); g = arr(grip)[..., None]; color += (np.array((clip or (150, 26, 58)) if red else (164, 164, 158), np.float32) - color) * g
    t = np.maximum(arr(tooth), arr(ring(60, 50)) * (teeth[1] < 120))[..., None]; color += (np.array(teeth, np.float32) - color) * t
    solid = np.maximum(arr(body), arr(crown)); im = turned(h, color, solid)
    metal = np.full_like(color, 7); metal += (np.array((40, 40, 43), np.float32) - metal) * np.maximum(arr(shaft), arr(arms))[..., None]; metal += (np.array((244, 242, 234), np.float32) - metal) * arr(paws)[..., None]
    well = turned(deep, metal, np.clip((54 - r) * k, 0, 1)); px = np.asarray(well, np.float32).copy(); lip = nd.gaussian_filter(np.maximum(solid, (r > 50)), 3.2 * k)         # край ступицы затеняет вал
    px[..., :3] *= (1 - np.clip(lip, 0, 1) * 0.72)[..., None]; well = Image.fromarray(px.clip(0, 255).astype(np.uint8), "RGBA")
    well.alpha_composite(im); z = round(n * OUTPUT); return with_shadow(well.resize((z, z), Image.Resampling.LANCZOS), round(HUB_BOX * OUTPUT), blur=6)


HUB_BOX = 288                                                    # картинка ступицы вместе с тенью (OpenReels: Size)


def pack(): return winding((47, 33, 28), (128, 98, 82))


def write(im, name, **k):
    for folder in OUT: im.save(os.path.join(folder, name), **k)


def turn(im): return im.transpose(Image.Transpose.ROTATE_90)


def write_layer(im, name):
    """Слой: цвет — JPEG, прозрачность — отдельный серый PNG. Зернистый PNG целиком весил бы втрое больше.
    Под прозрачным лежит цвет соседних точек, чтобы по краю не было каймы."""
    px = np.asarray(im, np.float32); near = nd.distance_transform_edt(px[..., 3] <= 6, return_distances=False, return_indices=True)
    write(turn(Image.fromarray(px[..., :3][near[0], near[1]].astype(np.uint8))), f"layers/{name}.jpg", quality=88, subsampling=0); write(turn(im.getchannel("A")), f"layers/{name}_a.png", optimize=True)


def layers(key, back, front, tape, supply, take_up, full, color=(74, 74, 82), see=.94):
    """Записать слои кассеты и собрать из них картинку для списка."""
    big = lambda im: im.resize((round(1280 * OUTPUT), round(720 * OUTPUT)), Image.Resampling.LANCZOS)
    b, f = big(back), big(front); body = big(shell_mask())
    through = b.copy(); through.putalpha(body.point(lambda v: v * see)); write_layer(through, f"{key}_back"); write_layer(f, f"{key}_front")      # see — сквозь пластик видно фон плеера
    whole = b.copy(); o = OUTPUT; total = full ** 2 - HUB ** 2; pair = ((LEFT, math.sqrt(full ** 2 - .3 * total), supply, 8), (RIGHT, math.sqrt(HUB ** 2 + .3 * total), take_up, 44))
    for x, r, _, _ in pair: z = round(r * 2 * 1.07 * o); whole.alpha_composite(tape.resize((z, z), Image.Resampling.LANCZOS), (round(x * o - z / 2), round(MID * o - z / 2)))
    strand(whole, full, color)
    for x, _, h, g in pair: whole.alpha_composite(h.rotate(g, Image.Resampling.BICUBIC), (round(x * o - h.width / 2), round(MID * o - h.width / 2)))
    whole.alpha_composite(f); out = Image.new("RGB", (1280, 720)); out.paste(whole.convert("RGB").resize((1280, 720), Image.Resampling.LANCZOS), (0, 0), shell_mask().resize((1280, 720), Image.Resampling.LANCZOS))
    write(turn(out), f"pictures/{key}.jpg", quality=92)


if __name__ == "__main__":
    import sys
    for folder in OUT: os.makedirs(os.path.join(folder, "layers"), exist_ok=True)
    hubs, tape = {False: hub(False), True: hub(True)}, pack()
    write_layer(tape, "ecp_pack"); write_layer(hubs[False], "ecp_hub"); write_layer(hubs[True], "ecp_hub_red")
    for key in sys.argv[1:] or TAPES:
        t = TAPES[key]; h = hubs[key == "ecp_uf"]; layers(key, back(key), front(key, t), tape, h, h, t["full"], (96, 72, 62), .78 if t["body"] is None else .94)
