"""BASF Edition N4, Futura и Master Chrome Super II с металлическими бобинами; Kenwood ND, N, CD и C50 с бобинами."""
from samsung import *

SILVER = (214, 216, 218)
BASF_RED = (206, 44, 40)
X = lambda x: 28 + x * 1.852                                       # с картинки 620x390 на холст
Y = lambda y: y * 1.846


def basf_sign(size, square=BASF_RED, ink=(244, 244, 242)):
    t = letters("BASF", "ariblk.ttf", size, ink, 0.94); a = t.height + 4 * S
    im = Image.new("RGBA", (a + 8 * S + t.width, a)); d = ImageDraw.Draw(im); d.rectangle((0, 0, a - 1, a - 1), fill=square + (255,))
    for k, c in ((.42, WHITE), (.3, square), (.18, WHITE), (.07, square)): d.ellipse((a * (.5 - k), a * (.5 - k), a * (.5 + k), a * (.5 + k)), fill=c + (255,))
    im.alpha_composite(t, (a + 8 * S, 2 * S)); return im


def smoky(color, ribs=True): return interior(color, ribs, liner=True)


def solid_shell(color, glass, trap):
    shell = shell_mask(); layer = new(); solid = ImageChops.subtract(shell, glass)
    for cx in (LEFT, RIGHT): ring_light(layer, cx, MID, 52, HUB)
    layer.alpha_composite(plastic(color, solid)); inner_shadow(layer, glass, solid); edge(layer, glass, .5, .35, 2)
    m = mask(); ImageDraw.Draw(m).polygon([(a * S, b * S) for a, b in trap], fill=255); m = ImageChops.multiply(m.filter(ImageFilter.GaussianBlur(3 * S)).point(lambda v: 255 if v > 127 else 0), shell)
    layer.alpha_composite(shadow_of(m, 0, -3, 4, 0.40)); layer.alpha_composite(plastic(tuple(min(255, int(c * 0.98)) for c in color), m, 0.15, 6))
    return layer, shell


def fittings(layer, screws=None):
    for x, y in ((56, 30), (1147, 30), (56, 690), (1147, 690)): screw(layer, x, y)
    for x, r, sq in ((320, 23, False), (430, 19, True), (764, 19, True), (874, 23, False)): hole(layer, x, 672, r, sq)
    if screws: screw(layer, *screws)


def finish(layer, shell):
    layer.putalpha(ImageChops.multiply(layer.getchannel("A"), shell)); return layer


# ── BASF Maxima Edition N°4 ─────────────────────────────────────────────────
def n4():
    P = lambda *p: [(X(a) * S, Y(b) * S) for a, b in p]
    g = mask(); d = ImageDraw.Draw(g); d.polygon(P((55, 62), (565, 62), (565, 305), (512, 305), (502, 290), (55, 290)), fill=255)
    left = mask(); a = ImageDraw.Draw(left); a.polygon(P((40, 212), (134, 131), (230, 224), (166, 300), (40, 300)), fill=255); circle(a, LEFT, MID, 122, fill=255)
    right = mask(); a = ImageDraw.Draw(right); a.polygon(P((462, 50), (575, 50), (575, 140), (489, 225), (391, 130)), fill=255); circle(a, RIGHT, MID, 124, fill=255)
    for m in (left, right): g = ImageChops.subtract(g, m)
    for cx in (LEFT, RIGHT): circle(ImageDraw.Draw(g), cx, MID, 72, fill=255)
    white = (222, 222, 216)
    layer, shell = solid_shell(white, g, ((225, 560), (965, 560), (1015, 730), (185, 730)))
    # чёрные полосы на правой лапе и вокруг окна
    bars = new(); d = ImageDraw.Draw(bars)
    for y in range(int(Y(62)), int(Y(338)), 13): d.rectangle(box(X(380), y, X(602), y + 6), fill=(24, 24, 28, 255))
    zone = right.copy(); ImageDraw.Draw(zone).polygon(P((565, 50), (602, 62), (602, 338), (520, 338), (516, 310), (565, 310)), fill=255)
    zone = ImageChops.subtract(zone.filter(ImageFilter.MinFilter(6 * S + 1)), g.filter(ImageFilter.MaxFilter(6 * S + 1)))
    ImageDraw.Draw(zone).rectangle(box(0, 0, 1280, Y(60)), fill=0)
    bars.putalpha(ImageChops.multiply(bars.getchannel("A"), zone)); layer.alpha_composite(bars)
    four = letters("4", "arialbd.ttf", 21, (52, 58, 70), 1.05, 0.1); field = ImageDraw.Draw(left); field.polygon(P((14, 236), (60, 196), (166, 300), (100, 322), (14, 322)), fill=255)
    dots = new()
    for r, y in enumerate(range(218, 600, 27)):
        for x in range(50 + (r % 2) * 15, 560, 31): put(dots, four, x, y)
    keep = ImageChops.subtract(left.filter(ImageFilter.MinFilter(10 * S + 1)), g.filter(ImageFilter.MaxFilter(12 * S + 1)))
    dots.putalpha(ImageChops.multiply(dots.getchannel("A"), keep)); layer.alpha_composite(dots)
    fittings(layer, (597, 604)); gloss(layer, g, .9)
    put(layer, letters("EDITION N°4", "bahnschrift.ttf", 46, (52, 62, 78), 1.18, 0, 2), 372, 62); put(layer, letters("90", "bahnschrift.ttf", 46, (52, 62, 78), 1.25, 0, 2), 836, 62)
    put(layer, letters("CHROME POSITION", "bahnschrift.ttf", 22, (190, 192, 196), .95, 0, 2), 620, 496); put(layer, basf_sign(30, (240, 240, 238)), 978, 494)
    return smoky((126, 112, 98), False), finish(layer, shell)


# ── BASF Maxima Edition N°3, Futura ─────────────────────────────────────────
def futura():
    g = mask(); d = ImageDraw.Draw(g); d.rectangle(box(X(26), Y(46), X(588), Y(312)), fill=255)
    trap = ((X(118), Y(254)), (X(502), Y(254)), (X(522), 730), (X(98), 730)); d.polygon([(a * S, b * S) for a, b in trap], fill=0)
    layer, shell = solid_shell((30, 30, 34), g, trap)
    fittings(layer, (597, 646)); gloss(layer, g, .7); d = ImageDraw.Draw(layer)
    for x, c in ((X(42), (232, 220, 40)), (X(560), (40, 150, 210))): d.rectangle(box(x, Y(56), x + 24, Y(112)), fill=c + (255,))
    d.line(box(X(52), Y(74), X(300), Y(74)), fill=(232, 210, 40, 255), width=4 * S); d.line(box(X(300), Y(90), X(566), Y(90)), fill=(40, 150, 210, 255), width=4 * S)
    for dx, c in ((-38, (232, 220, 40)), (-8, (40, 150, 210)), (22, (150, 120, 60))):
        for s in (1, -1): d.line(box(X(300) + dx, Y(82) - 34 * s, X(300) + dx + 30, Y(82), X(300) + dx, Y(82) + 34 * s), fill=c + (255,), width=8 * S)
    put(layer, letters("FUTURA", "bahnschrift.ttf", 40, (46, 52, 74), .8, 0, 13), X(462), Y(72)); put(layer, letters("POSITION HIGH.", "arialbd.ttf", 19, WHITE, 1.0, 0, 7), X(172), Y(104))
    put(layer, basf_sign(32), X(184), Y(274)); d.rectangle(box(X(258), Y(264), X(480), Y(284)), fill=(232, 232, 230, 255))
    put(layer, letters("MAXIMA EDITION N°3", "bahnschrift.ttf", 23, (20, 20, 22), 1.0, 0, 8), X(369), Y(274))
    return smoky((176, 184, 206)), finish(layer, shell)


# ── прозрачные с металлическими бобинами ────────────────────────────────────
def crystal(grid, tint):
    layer, shell = new(), shell_mask()
    for cx in (LEFT, RIGHT): metal_light(layer, cx, MID, 74, 229); ring_light(layer, cx, MID, 52, 76, .24)
    if grid:                                                      # отлитая сетка на передней стенке
        g = mask(); d = ImageDraw.Draw(g)
        for y in range(120, 720, 38): d.line(box(30, y, 1172, y), fill=255, width=3 * S)
        for x in range(60, 1172, 62): d.line(box(x, 100, x, 716), fill=255, width=3 * S)
        g = ImageChops.multiply(g, shell); e = new(); edge(e, g, .55, .5, 1); e.putalpha(e.getchannel("A").point(lambda v: v * 0.55)); layer.alpha_composite(e)
    clear_shell(layer, shell, tint, 18); gloss(layer, shell, .8)
    return layer, shell


def paper(layer, x0, y0, x1, y1, lines, start, color):
    paper_tag(layer, x0, y0, x1, y1, lines, start); t = mask(); ImageDraw.Draw(t).rounded_rectangle(box(x0 + 8, y0 + 8, x0 + 62, y0 + 62), 5 * S, fill=255)
    layer.alpha_composite(printed(Image.new("RGB", (W, H), color), t, 0.06)); put(layer, letters("A", "arialbd.ttf", 42, (244, 244, 242)), x0 + 35, y0 + 35)


def master():
    layer, shell = crystal(True, (206, 198, 202)); t = mask(); ImageDraw.Draw(t).rounded_rectangle(box(118, 12, 1050, 84), 6 * S, fill=255)
    layer.alpha_composite(shadow_of(t, 1, 3, 3, 0.5)); layer.alpha_composite(printed(Image.new("RGB", (W, H), (17, 17, 19)), t, 0.10, 0.4))
    put(layer, basf_sign(44, BASF_RED, (222, 200, 110)), 262, 48); put(layer, letters("60", "arial.ttf", 52, WHITE, 1.0, .16), 474, 48)
    put(layer, letters("Master Chrome Super II", "ariali.ttf", 34, (222, 200, 110), 1.06, 0, 1), 730, 50); put(layer, letters("IEC II", "arialbd.ttf", 22, WHITE, 1.05), 990, 48)
    paper(layer, 250, 556, 950, 640, (596, 632), 322, BASF_RED); fittings(layer)
    return smoky((116, 106, 112), False), finish(layer, shell)


def c50():
    layer, shell = crystal(True, (226, 226, 228)); paper(layer, 110, 8, 1012, 90, (48, 82), 184, (20, 20, 22)); fittings(layer, (597, 604))
    return smoky((168, 170, 176), False), finish(layer, shell)


def bobbin(text=None):
    """Точёная алюминиевая бобина с тремя окнами: фаски, бортик, винты. Блики — в слое корпуса (metal_light)."""
    k, n = 4, 480; c = n * k / 2; yy, xx = np.mgrid[0:n * k, 0:n * k].astype(np.float32) - c; r = np.hypot(xx, yy) / k; field = lambda: Image.new("L", (n * k, n * k))
    P = lambda rr, g: (c + rr * k * math.cos(math.radians(g)), c + rr * k * math.sin(math.radians(g)))
    plate, screws = field(), field(); ImageDraw.Draw(plate).ellipse((c - 230 * k, c - 230 * k, c + 230 * k, c + 230 * k), fill=255); windows = field()
    for g in (-90, 30, 150):
        ImageDraw.Draw(windows).polygon([P(197, g + s) for s in range(-16, 17, 2)] + [P(116, g + s) for s in range(14, -15, -2)], fill=255)
        q = P(120, g + 60); ImageDraw.Draw(screws).ellipse((q[0] - 8 * k, q[1] - 8 * k, q[0] + 8 * k, q[1] + 8 * k), fill=255)
    windows = windows.filter(ImageFilter.GaussianBlur(5 * k)).point(lambda v: 255 if v > 127 else 0); plate = ImageChops.subtract(plate, windows)
    g = np.random.default_rng(9); groove = nd.gaussian_filter1d(g.normal(0, 1, 2600), .8); groove = np.interp(r, np.linspace(0, 260, 2600), groove / groove.std())
    h = bevel(plate, 3.5 * k) * 1.5 + np.exp(-((r - 224) / 3.5) ** 2) * 3 * k + np.exp(-((r - 82) / 5) ** 2) * 3.5 * k - bevel(screws, 3 * k) * 1.4 + groove * 0.30
    base = np.dstack([np.full_like(r, v) for v in (186, 189, 194)]) * (1 + groove * 0.030)[..., None]
    im = turned(h, base, nd.gaussian_filter(arr(plate), .8), 0.15)
    if text:
        f = ImageFont.truetype("C:/Windows/Fonts/arial.ttf", 40 * k); ink = Image.new("RGBA", im.size)
        for g0 in (-30, 90, 210):
            step = [f.getlength(ch) / k / 168 * 57.3 + .8 for ch in text]; at = g0 - sum(step) / 2
            for ch, s in zip(text, step):
                tile = Image.new("RGBA", (90 * k, 90 * k)); ImageDraw.Draw(tile).text((45 * k, 45 * k), ch, font=f, fill=(24, 26, 30, 238), anchor="mm"); q = P(168, at + s / 2)
                ink.alpha_composite(tile.rotate(-(at + s / 2 + 90), Image.Resampling.BICUBIC), (int(q[0] - 45 * k), int(q[1] - 45 * k))); at += s
        im.alpha_composite(ink)
    z = round(n * OUTPUT); im = im.resize((z, z), Image.Resampling.LANCZOS); im = with_shadow(im, round(BOBBIN_BOX * OUTPUT), blur=8, power=.6)
    core = hub(False, None, (226, 212, 170)); m = Image.new("L", core.size); q, w = core.width / 2, 69 * OUTPUT; ImageDraw.Draw(m).ellipse((q - w, q - w, q + w, q + w), fill=255); m = m.filter(ImageFilter.GaussianBlur(1))
    im.paste(core, ((im.width - core.width) // 2,) * 2, m); return im


BOBBIN_BOX = 512


# ── Kenwood с закрытым окном ────────────────────────────────────────────────
def kenwood(model, minutes, color, kind, grey=False):
    def paint(l, d):
        d.rectangle((0, 0, W, H), fill=(24, 25, 28, 255)); d.rounded_rectangle(box(100, 64, 1098, 212), 10 * S, fill=(242, 241, 236, 255))
        for y in (132, 190): d.line(box(118, y, 1080, y), fill=(168, 168, 172, 255), width=S)
        d.rectangle(box(120, 292, 178, 350), outline=(236, 236, 234, 255), width=3 * S); put(l, letters("A", "arialbd.ttf", 46, WHITE), 149, 321)
        for i, s in enumerate(("Noise", "Reduction", "□ IN", "□ OUT")): put(l, letters(s, "arial.ttf", 14, WHITE), 1050, 292 + i * 19)
        if not grey: d.line(box(96, 432, 1102, 432), fill=(90, 92, 98, 255), width=S)
        put(l, letters(model, "arialbd.ttf", 56, color, 1.12), 176, 468); d.rectangle(box(238, 442, 340, 494), fill=color + (255,)); put(l, letters(minutes, "arialbd.ttf", 54, (20, 21, 24), 1.3), 289, 468)
        for i, s in enumerate(kind): put(l, letters(s, "arial.ttf", 17, WHITE), 352, 456 + i * 23, "l")
        for g in (-90, -50, -130, -10, 190): d.line(box(684, 484, 684 + 22 * math.cos(math.radians(g)), 468 + 22 * math.sin(math.radians(g))), fill=WHITE + (255,), width=4 * S)
        circle(d, 684, 468, 24, outline=WHITE + (255,), width=3 * S); put(l, letters("KENWOOD", "arialbd.ttf", 50, WHITE, 1.22), 890, 468)
    body = None
    if grey:
        b = np.asarray(dark_shell().convert("RGB")).astype(np.float32); g = b.mean(-1, keepdims=True); body = Image.fromarray(np.where(g > 3, 96 + g * 1.5, 0).repeat(3, 2).clip(0, 236).astype(np.uint8)).convert("RGBA")
    return closed(paint, body=body)


OPEN = {"basf_n4": (n4, "hub_n4", "hub_n4", 262), "basf_futura": (futura, "hub_yellow", "hub_blue", 250), "basf_master": (master, "reel_metal", "reel_metal", 216), "kenwood_c50": (c50, "reel_kenwood", "reel_kenwood", 216)}
CLOSED = {"kenwood_nd": ("ND", "60", (224, 150, 36), ("BIAS·NORMAL", "EQ·120μs")), "kenwood_n": ("N", "60", (222, 52, 44), ("BIAS·NORMAL", "EQ·120μs"), True), "kenwood_cd": ("CD", "90", (52, 196, 92), ("BIAS·CrO2", "EQ·70μs"))}
HUBS = {"hub_n4": lambda: hub(False, None, (176, 36, 36)), "hub_yellow": lambda: hub(True, (222, 210, 30)), "hub_blue": lambda: hub(True, (30, 84, 180)), "reel_metal": bobbin, "reel_kenwood": lambda: bobbin("KENWOOD")}

if __name__ == "__main__":
    import sys
    want = sys.argv[1:] or [*OPEN, *CLOSED]; tape = black_pack()
    for key in want:
        if key in CLOSED: write(turn(kenwood(*CLOSED[key])), f"pictures/{key}.jpg", quality=94); continue
        make, a, b, full = OPEN[key]; hubs = {n: HUBS[n]() for n in {a, b}}
        for n, im in hubs.items(): write_layer(im, n)
        bk, fr = make(); layers(key, bk, fr, tape, hubs[a], hubs[b], full, see=.80 if key in ("basf_master", "kenwood_c50") else .94)
