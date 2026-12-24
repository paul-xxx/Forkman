"""Окошко закрытых кассет (катушки из прошивки: other, chf, metal_master): сетка за плёнкой и стекло со шкалой.
Мотки между этими слоями рисует плеер, поэтому они меняются по ходу песни. Размеры — OpenReels.Window в ядре."""
from ecp import *

K = 6                                                            # точек на точку холста при расчёте; в файл — вдвое крупнее холста
WINDOWS = {                                                      # лежачая кассета: x0, y0, x1, y1, скругление, цвет сетки, цвет шкалы, край ступицы
    "other": (461, 258, 735, 397, 0, (120, 117, 106), (206, 200, 188), (196, 192, 180)),
    "chf": (455, 257, 742, 396, 0, (104, 88, 74), (214, 186, 166), (206, 196, 172)),
    "metal_master": (467, 303, 732, 350, 23.5, (74, 66, 54), None, (120, 112, 98)),
}


def lay(rgb, a): return Image.fromarray(np.dstack([rgb * np.ones(a.shape + (1,)) if np.ndim(rgb) != 3 else rgb, np.clip(a, 0, 1) * 255]).clip(0, 255).astype(np.uint8), "RGBA")


def window(style):
    x0, y0, x1, y1, corner, mesh, ink, rim = WINDOWS[style]; w, h = (x1 - x0) * K, (y1 - y0) * K
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32); x, y = xx / K + x0, yy / K + y0
    # сетка: мелкие пирамидки, каждая ловит свет
    p = 6.6; bump = np.maximum(np.abs((x / p) % 1 - .5), np.abs((y / p) % 1 - .5)) * -2 * p * .42 * K; n = normals(nd.gaussian_filter(bump, K * .5))
    cell = np.random.default_rng(2).normal(0, 1, (400, 400))[(y / p).astype(int) % 400, (x / p).astype(int) % 400]
    glow = 0.86 + 0.34 * np.exp(-(((x - 600) / 90) ** 2 + ((y - 300) / 60) ** 2)); spark = np.exp(-((((x / p) % 1) - .36) ** 2 + (((y / p) % 1) - .34) ** 2) / .012)
    back = np.array(mesh, np.float32) * ((0.30 + 0.92 * lit(n)) * glow * (1 + cell * .05))[..., None] + (spark * 62 * np.clip(.8 + cell * .35, 0, 1.6) * glow)[..., None]
    back = Image.fromarray(back.clip(0, 255).astype(np.uint8)).convert("RGBA")
    # край ступиц: светлая дуга у самых стенок окна, поверх плёнки
    glass = Image.new("RGBA", (w, h)); m = 1 / K
    for cx in (LEFT, RIGHT):
        r = np.hypot(x - cx, y - MID); side = (x - cx) * (1 if cx == LEFT else -1) > 0
        shade = 0.70 + 0.34 * np.exp(-((r - 113) / 5) ** 2) - 0.30 * np.exp(-((r - 121) / 2.2) ** 2) - 0.12 * np.exp(-((r - 106) / 2) ** 2) - (y - y0) / (y1 - y0) * .18
        glass.alpha_composite(lay(np.zeros(3), np.exp(-((r - 122) / 5) ** 2) * (r > 121) * .5 * side)); glass.alpha_composite(lay(np.array(rim, np.float32) * shade[..., None], np.clip((HUB - r) * K, 0, 1) * side))
    if ink:                                                      # шкала: двойные отлитые штрихи
        s = Image.new("L", (w, h)); d = ImageDraw.Draw(s); X, Y = lambda v: (v + 202 - x0) * K, lambda v: (v + 240 - y0) * K
        bars = [(277.5, 87.6, 512, 90.0)] + [(v - 1.1, a, v + 1.1, b) for v, a, b in ((277.5, 71, 104), (306.8, 80, 97), (336, 71, 104), (365.2, 80, 97), (394.4, 54, 121), (423.6, 80, 97), (452.8, 71, 104), (482, 80, 97), (511.3, 71, 104))]
        for q in bars: d.rounded_rectangle((X(q[0]), Y(q[1]), X(q[2]), Y(q[3])), 1.1 * K, fill=255)
        a = nd.gaussian_filter(arr(s), K * .16); drop = nd.shift(nd.gaussian_filter(a, K * .8), (1.6 * K, 1.2 * K), order=1); core = np.clip(nd.distance_transform_edt(a > .5) / K / 1.1, 0, 1)
        glass.alpha_composite(lay(np.zeros(3), drop * .5)); glass.alpha_composite(lay(np.array(ink, np.float32) * (1.06 - .42 * core)[..., None], a * .88))
    # рама бросает тень внутрь, стекло чуть бликует
    if corner: q = np.hypot(np.maximum(np.abs(x - (x0 + x1) / 2) - (x1 - x0) / 2 + corner, 0), np.maximum(np.abs(y - (y0 + y1) / 2) - (y1 - y0) / 2 + corner, 0)); d_edge = corner - q; top = np.clip(1 - (y - y0) / 14, 0, 1)
    else: d_edge = np.minimum(np.minimum(x - x0, x1 - x), np.minimum(y - y0, y1 - y)); top = np.clip(1 - (y - y0) / 20, 0, 1)
    glass.alpha_composite(lay(np.zeros(3), np.clip(np.exp(-d_edge / 5) * .55 + top ** 1.5 * .42 + .10 * ((y - y0) / (y1 - y0)), 0, .9)))
    u = x + (y - y0) * .62; side = lambda v: 1 / (1 + np.exp(-np.clip(v, -40, 40)))
    glass.alpha_composite(lay(np.array((250, 250, 246)), (side((u - 520) / 3) * side((600 - u) / 3) * .085 + side((u - 612) / 2) * side((624 - u) / 2) * .07 + np.exp(-((d_edge - 1.4) / .7) ** 2) * .16) * (d_edge > 0)))
    z = lambda im: im.resize(((x1 - x0) * 2, (y1 - y0) * 2), Image.Resampling.LANCZOS)
    write_layer(z(back), f"window_{style}_back"); write_layer(z(glass), f"window_{style}_front"); return z(back), z(glass)


if __name__ == "__main__":
    tapes = {"other": winding((23, 23, 26), (104, 108, 120)), "chf": pack(), "metal_master": winding((23, 23, 26), (104, 108, 120))}; shots = []
    for style in WINDOWS:
        back, glass = window(style); x0, y0, x1, y1, corner, *_ = WINDOWS[style]
        base = Image.open(os.path.join(ROOT, f"assets/cassette/reels/{style}/frame_00.jpg")).transpose(Image.Transpose.ROTATE_270).convert("RGBA").resize((1584, 350), Image.Resampling.LANCZOS)
        for p in (0.02, 0.5, 0.95):
            im = back.copy(); total = 262 ** 2 - HUB ** 2
            for cx, r in ((LEFT, math.sqrt(262 ** 2 - p * total)), (RIGHT, math.sqrt(HUB ** 2 + p * total))):
                q = round(r * 2 * 1.07 * 2); im.alpha_composite(tapes[style].resize((q, q), Image.Resampling.LANCZOS).crop(((x0 - cx) * 2 + q // 2, (y0 - MID) * 2 + q // 2, (x1 - cx) * 2 + q // 2, (y1 - MID) * 2 + q // 2)))
            im.alpha_composite(glass); m = Image.new("L", im.size); ImageDraw.Draw(m).rounded_rectangle((0, 0, im.width - 1, im.height - 1), round(corner * 2), fill=255); b = base.copy(); b.paste(im, ((x0 - 202) * 2, (y0 - 240) * 2), m); shots.append(b.convert("RGB"))
    import sys
    if len(sys.argv) > 1:
        W0 = Image.new("RGB", (1600, 9 * 358)); [W0.paste(s, (8, i * 358 + 4)) for i, s in enumerate(shots)]; W0.resize((1100, 2215), Image.Resampling.LANCZOS).save(sys.argv[1])
