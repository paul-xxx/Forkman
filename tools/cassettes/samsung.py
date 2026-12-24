"""Samsung: прозрачные New Super, Md и SQX (слоями, как ECP) и закрытая XM-5 (одной картинкой)."""
import math
from ecp import *
from shells import *

YELLOW, INK = (228, 206, 40), (24, 26, 40)
CLEAR = {
    "samsung_super": dict(back=(112, 112, 120), tint=(92, 70, 190)),
    "samsung_md": dict(back=(74, 122, 158), tint=(40, 120, 200)),
    "samsung_sqx": dict(back=(88, 90, 92), tint=None),
}


def back(key):
    im = interior(CLEAR[key]["back"], ribs=False)
    for i in range(-5, 6):                                       # окошко-шкала: ряд отлитых точек
        m = mask(); circle(ImageDraw.Draw(m), 597 + i * 15, MID, 3.4, fill=255); im.alpha_composite(rgba((255, 255, 255), arr(m) * 0.5)); edge(im, m, .6, .6, 1)
    return im


def oval(w, h):
    im = Image.new("RGBA", (w * S, h * S)); d = ImageDraw.Draw(im)
    d.ellipse((0, 0, w * S - 1, h * S - 1), fill=(24, 74, 176, 255))
    t = letters("SAMSUNG", "arialbd.ttf", round(h * 0.42), WHITE, 1.12)
    im.alpha_composite(t, ((im.width - t.width) // 2, (im.height - t.height) // 2))
    return im.rotate(4, Image.Resampling.BICUBIC, expand=True)


def front(key):
    layer, shell, t = new(), shell_mask(), CLEAR[key]
    if t["tint"]:                                                  # цветная печать снизу, кверху тает
        y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S
        a = np.clip((y - 372 + noise(230, seed=21) * 15) / 118, 0, 1); a = a * a * (3 - 2 * a) * (y < 548) * 0.80
        layer.alpha_composite(rgba(np.array(t["tint"], np.float32) * (1.12 - 0.22 * (y - 330) / 220)[..., None], a * arr(shell)))
    for cx in (LEFT, RIGHT): ring_light(layer, cx, MID, 52, HUB)
    clear_shell(layer, shell, (206, 210, 216), 22)
    frame = mask(); ImageDraw.Draw(frame).rounded_rectangle(box(52, 34, 1151, 548), 16 * S, fill=255); glass_edge(layer, frame, ((0.9, 0.9, .55), (3, 1.3, -.32)), .8)
    for x in (62, 1142):
        c = mask(); circle(ImageDraw.Draw(c), x, 566, 22, fill=255); glass_edge(layer, c, ((1, 1, .7), (3.4, 1.4, -.4)), .7)
    for x, y in ((56, 30), (1147, 30), (56, 690), (1147, 690), (597, 598)): screw(layer, x, y)
    for x, r, sq in ((320, 23, False), (430, 19, True), (764, 19, True), (874, 23, False)): hole(layer, x, 672, r, sq)
    gloss(layer, shell, 1.1)
    if key == "samsung_super":
        put(layer, letters("SAMSUNG", "arialbd.ttf", 34, YELLOW, 1.2, 0, 3), 330, 174)
        put(layer, letters("90", "arialbd.ttf", 38, YELLOW, 1.0), 846, 174)
        put(layer, letters("NEW SUPER", "timesbd.ttf", 58, (26, 22, 40), 1.05), 610, 486)
        put(layer, letters("MADE IN KOREA", "timesbd.ttf", 23, (26, 22, 40), 1.1), 965, 496)
    elif key == "samsung_md":
        put(layer, letters("SAMSUNG", "arialbd.ttf", 38, (214, 218, 224), 1.16, 0, 2), 330, 174)
        d = ImageDraw.Draw(layer)
        for a in (90, 210, 330): circle(d, 812 + math.cos(math.radians(a)) * 15, 172 - math.sin(math.radians(a)) * 15, 12, outline=(222, 226, 230, 255), width=5 * S)
        put(layer, letters("Md", "timesbi.ttf", 46, (226, 214, 70), 1.0), 895, 174)
        put(layer, letters("90", "timesbd.ttf", 62, (226, 214, 70), 0.9), 275, 480)
        put(layer, letters("High-Fi for Music Recording", "ariali.ttf", 33, WHITE, 1.02), 590, 482)
        put(layer, letters("A", "arialbd.ttf", 58, WHITE), 940, 478)
    else:
        put(layer, oval(206, 64), 330, 174)
        put(layer, letters("HIGH POSITION · CrO2", "arialbd.ttf", 17, (255, 84, 96), 1.05), 850, 164)
        put(layer, letters("HIGH BIAS 70μs EQ", "arialbd.ttf", 17, (255, 84, 96), 1.05), 850, 187)
        put(layer, letters("90", "arialbd.ttf", 84, (226, 52, 74), 1.08), 1040, 324)
        put(layer, letters("SQX", "arialbd.ttf", 64, (226, 228, 232), 1.2, 0.14), 597, 482)
    # наклейка для записи сверху, строки — по модели «samsung» в CassetteLayout
    paper_tag(layer, 150, 52, 1050, 146, (98, 135), 224)
    put(layer, letters("A", "arialbd.ttf", 44, (24, 74, 176)), 187, 100)
    layer.putalpha(ImageChops.multiply(layer.getchannel("A"), shell))
    return layer


def xm5(l, d):
    d.rectangle((0, 0, W, H), fill=(240, 240, 236, 255))
    for y in (102, 144, 186, 228): d.line(box(186, y, 1086, y), fill=(120, 132, 150, 255), width=S)
    d.rectangle(box(120, 84, 170, 146), fill=(16, 16, 18, 255)); put(l, letters("A", "arialbd.ttf", 48, (244, 244, 240)), 145, 115)
    for y0, y1, c in ((246, 262, (128, 34, 44)), (262, 274, (240, 240, 236)), (274, 284, (178, 150, 96))): d.rectangle(box(0, y0, 1280, y1), fill=c + (255,))
    for i, s in enumerate(("High Bias", "70 μs EQ")): put(l, letters(s, "arial.ttf", 13, (60, 60, 64)), 148, 330 + i * 18)
    for i, s in enumerate(("Noise", "Reduction", "□ ON", "□ OFF")): put(l, letters(s, "arial.ttf", 13, (60, 60, 64)), 1046, 312 + i * 18)
    put(l, letters("SAMSUNG", "arialbd.ttf", 54, (18, 18, 20), 1.04), 270, 464)
    put(l, letters("Compact Cassette", "timesbi.ttf", 22, (18, 18, 20)), 600, 468)
    put(l, letters("XM-5 60", "arialbd.ttf", 60, (150, 30, 44), 1.06, 0.08), 950, 462)


def black_pack(): return winding((23, 23, 26), (104, 108, 120))


if __name__ == "__main__":
    import sys
    want = sys.argv[1:] or [*CLEAR, "samsung_xm5"]
    if "samsung_super" in want: write_layer(black_pack(), "samsung_pack")
    h, tape = hub(False), black_pack()
    for key in want:
        if key in CLEAR: layers(key, back(key), front(key), tape, h, h, 262, see=.80)
        else: write(turn(closed(xm5)), "pictures/samsung_xm5.jpg", quality=94)
