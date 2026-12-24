"""Материалы кассет: рельеф освещается, а не раскрашивается.

Для каждой детали строится карта высот, из неё — нормали; дальше обычная студия: рассеянный свет сверху
слева и две лампы-софтбокса, которые отражаются в пластике. Всё считается в пикселях холста (W x H, масштаб S).
"""
import math
import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter
from scipy import ndimage as nd

S = 2
W, H = 1280 * S, 720 * S
LIGHT = np.array((-0.38, -0.62, 0.69), np.float32)
rnd = np.random.default_rng(11)


def noise(sigma, shape=(H, W), seed=None):
    """Мягкий шум: среднее 0, разброс 1. Крупный считается на уменьшенном поле и сглаживается после увеличения."""
    g = np.random.default_rng(seed) if seed is not None else rnd
    k = max(1, int(sigma / 5)); pad = 3; small = (shape[0] // k + 2 * pad + 2, shape[1] // k + 2 * pad + 2)
    n = nd.gaussian_filter(g.normal(0, 1, small).astype(np.float32), sigma / k)
    if k > 1: n = nd.gaussian_filter(np.repeat(np.repeat(n, k, 0), k, 1), k * 0.75)[pad * k:, pad * k:]
    n = n[:shape[0], :shape[1]]; return (n - n.mean()) / (n.std() + 1e-6)


def arr(m): return np.asarray(m, np.float32) / 255


def bevel(m, width):
    """Высота детали со скруглённым краем шириной width."""
    d = np.clip(nd.distance_transform_edt(arr(m) > 0.5).astype(np.float32) / width, 0, 1)
    return nd.gaussian_filter(width * np.sqrt(np.clip(1 - (1 - d) ** 2, 0, 1)), 0.9)


def normals(h, power=1.0):
    gy, gx = np.gradient(h); gx, gy = -gx * power, -gy * power
    k = 1 / np.sqrt(gx * gx + gy * gy + 1)
    return gx * k, gy * k, k


def studio(n, rough):
    """Что отражается: большой софтбокс сверху, узкая лампа справа, тёплый пол снизу."""
    nx, ny, nz = n; h, w = nx.shape
    y, x = np.mgrid[0:h, 0:w].astype(np.float32); y, x = y / h - 0.5, x / w - 0.5
    rx, ry = 2 * nz * nx + x * 0.75, 2 * nz * ny + y * 0.55
    soft = 0.035 + rough * 0.5
    step = lambda v: 1 / (1 + np.exp(-np.clip(v / soft * 4, -30, 30)))
    top = step(rx + 0.62) * step(0.34 - rx) * step(ry + 0.36) * step(-0.17 - ry + rx * 0.10)
    side = step(rx - 0.52) * step(0.66 - rx) * step(ry + 0.45) * step(0.5 - ry)
    return top * 1.0 + side * 0.55 + np.clip(0.13 - ry * 0.18, 0.02, 0.4)


def lit(n): return np.clip(n[0] * LIGHT[0] + n[1] * LIGHT[1] + n[2] * LIGHT[2], 0, 1)


def rgba(rgb, alpha):
    a = np.dstack([np.broadcast_to(rgb, (H, W, 3)) if np.ndim(rgb) == 1 else rgb, np.clip(alpha, 0, 1) * 255])
    return Image.fromarray(a.clip(0, 255).astype(np.uint8), "RGBA")


def plastic(color, m, grain=0.17, width=8):
    """Литой непрозрачный пластик: тонкая матовая шагрень, скруглённые края, мягкий отблеск лампы."""
    base = bevel(m, width * S); y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S
    grain *= 1 - 0.55 * np.mean(color) / 255                                               # на светлом шагрень видна сильнее
    n = normals(base + (noise(1.15) + noise(2.4) * 0.5) * grain); smooth = normals(base)
    ao = np.clip(1 - (nd.gaussian_filter(base, 12 * S) - base) / (width * S) * 0.30, 0.62, 1.05)
    fall = 1.10 - 0.20 * (y / 720) - 0.08 * (x / 1280)                                     # лампа ближе к левому верхнему углу
    sheen = np.exp(-(((x - 330) + (y - 40) * 0.9) / 420) ** 2) * np.clip(1.15 - y / 640, 0, 1)
    c = np.array(color, np.float32); dark = 1 - c.mean() / 255
    px = c * ((0.42 + 0.80 * lit(n)) * ao * fall)[..., None]
    px += (sheen * (13 + 13 * dark) * (0.7 + 0.6 * lit(n)))[..., None] + (studio(smooth, 0.10) * (1 - smooth[2]) * 190)[..., None]
    px *= (1 + noise(150) * 0.012 + noise(0.8) * 0.012)[..., None]
    return rgba(px, arr(m))


def edge(layer, m, up, down, width=3):
    """Грань прозрачной или отлитой детали: блик со стороны лампы, тень с другой."""
    n = normals(bevel(m, width * 2 * S)); d = lit(n) - LIGHT[2]; a = arr(m)
    layer.alpha_composite(rgba((255, 255, 255), np.clip(d * 1.7 * up, 0, 0.85) * a))
    layer.alpha_composite(rgba((0, 0, 0), np.clip(-d * 1.25 * down, 0, 0.75) * a))


def inner_shadow(layer, glass, solid, power=0.62):
    """Толщина корпуса: край выреза бросает тень внутрь."""
    s = arr(solid); s = np.maximum(nd.shift(nd.gaussian_filter(s, 9 * S), (9 * S, 6 * S), order=1), nd.gaussian_filter(s, 5 * S) * 0.8)
    layer.alpha_composite(rgba((0, 0, 0), np.clip(s, 0, 1) * power * arr(glass)))


def glass_edge(layer, m, lines, power=1.0):
    """Стенка прозрачной детали: внутренние отражения идут вдоль края тонкими светлыми и тёмными линиями.
    lines — (отступ от края, толщина, сила: плюс — свет, минус — тень)."""
    a = arr(m); d = nd.gaussian_filter(nd.distance_transform_edt(a > 0.5).astype(np.float32), 0.8) / S
    soft = nd.gaussian_filter(d, 3 * S); gy, gx = np.gradient(soft); k = np.sqrt(gx * gx + gy * gy) + 1e-5; facing = (gx * 0.52 + gy * 0.85) / k     # +1 — край смотрит на лампу
    light = np.zeros((H, W), np.float32); dark = light.copy()
    for at, width, gain in lines:
        p = np.exp(-((d - at) / width) ** 2) * (d > 0) * abs(gain)
        if gain > 0: light = np.maximum(light, p * (0.62 + 0.38 * facing))
        else: dark = np.maximum(dark, p * (0.75 - 0.25 * facing))
    layer.alpha_composite(rgba((0, 0, 0), dark * power * a)); layer.alpha_composite(rgba((255, 255, 255), light * power * a))


def gloss(layer, m, power, seed=5):
    """Прозрачный пластик: косое отражение окна, чуть изогнутое, мелкие царапины и пыль."""
    a = arr(m); g = np.random.default_rng(seed); y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S
    u = x + y * 0.62 + noise(170, seed=seed) * 9 + (y - 300) ** 2 * 0.00018
    side = lambda v: 1 / (1 + np.exp(-np.clip(v, -40, 40)))
    band = lambda lo, hi, soft: side((u - lo) / soft) * side((hi - u) / soft)
    fade = np.clip(1.12 - y / 760, 0.15, 1)
    env = (band(330, 560, 4) * 0.20 + band(584, 612, 3) * 0.16 + band(1020, 1230, 7) * 0.11) * fade + np.exp(-y / 120) * 0.050
    env *= 1 + noise(60, seed=seed + 1) * 0.07
    layer.alpha_composite(rgba((248, 251, 255), np.clip(env * power, 0, 0.6) * a))
    lines = Image.new("L", (W, H)); d = ImageDraw.Draw(lines)
    for _ in range(120):
        px, py, t, l, bend = g.uniform(0, W), g.uniform(0, H), g.normal(0.12, 0.45), g.exponential(45 * S), g.normal(0, 0.12)
        d.line([(px + math.cos(t + bend * k / 6) * l * k / 6, py + math.sin(t + bend * k / 6) * l * k / 6) for k in range(7)], fill=int(g.uniform(30, 140)), width=1)
    for _ in range(170):
        px, py, r = g.uniform(0, W), g.uniform(0, H), g.exponential(0.6) + 0.4
        d.ellipse((px - r, py - r, px + r, py + r), fill=int(g.uniform(50, 170)))
    layer.alpha_composite(rgba((255, 255, 255), nd.gaussian_filter(arr(lines), 0.6) * (0.10 + env * 2.2) * a))


def metal_light(layer, cx, cy, r0, r1, power=0.62, seed=6):
    """Неподвижный свет на точёном металле: веера, у каждой бороздки угол чуть свой."""
    y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S; dx, dy = x - cx, y - cy; r, t = np.hypot(dx, dy), np.arctan2(dy, dx); g = np.random.default_rng(seed)
    fine, slow = (nd.gaussian_filter1d(g.normal(0, 1, 1200), s) for s in (0.8, 14)); ring = lambda v: np.interp(r, np.linspace(0, 260, 1200), v / v.std())
    p = t + ring(slow) * 0.05 + ring(fine) * 0.045
    fan = lambda c, w: np.exp(-((np.angle(np.exp(1j * (p - c)))) / w) ** 2)
    v = fan(-2.2, .30) + fan(0.95, .26) * .85 + fan(-0.7, .13) * .5 + fan(2.45, .15) * .42; v *= 0.80 + ring(fine) * 0.12
    dark = fan(-1.45, .30) + fan(1.7, .30) + fan(0.1, .3) * .7 + fan(3.0, .25) * .7; zone = np.clip((r1 - r) * S, 0, 1) * np.clip((r - r0) * S, 0, 1)
    layer.alpha_composite(rgba((0, 0, 0), np.clip(dark, 0, 1) * zone * power * 0.42)); layer.alpha_composite(rgba((255, 255, 255), np.clip(v, 0, 1) * zone * power))


def printed(im, m, gloss_power=0.10, fibre=1.0):
    """Наклейка: едва заметные волокна бумаги, мягкая неровность, светлая кромка среза, потёртости у края."""
    a = arr(m); px = np.asarray(im.convert("RGB"), np.float32); y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S
    f = nd.gaussian_filter1d(rnd.normal(0, 1, (H, W)).astype(np.float32), 4, axis=1); f = f / f.std() * 0.6 + noise(1.6) * 0.6
    n = normals(bevel(m, 1.6 * S) + f * 0.035 * fibre + noise(140) * 7)
    px = px * (0.985 + (lit(n) - LIGHT[2]) * 0.95 + f * 0.007 * fibre + noise(90) * 0.006 + noise(9) * 0.004 * fibre - 0.05 * (y / 720))[..., None]
    sheen = np.exp(-((x + y * 0.62 - 420) / 190) ** 2) + np.exp(-((x + y * 0.62 - 1120) / 120) ** 2) * 0.5
    px += (sheen * 255 * gloss_power * 0.9)[..., None]
    worn = np.clip(noise(2.2) - 2.3, 0, 1) * np.exp(-nd.distance_transform_edt(a > 0.5) / (6 * S)) + np.clip(noise(1.6) - 3.6, 0, 1) * 0.5
    px += (np.array((236, 232, 224), np.float32) - px) * np.clip(worn, 0, 0.6)[..., None]
    return rgba(px, a)


def shadow_of(m, dx, dy, blur, power):
    s = nd.shift(nd.gaussian_filter(arr(m), blur * S), (dy * S, dx * S), order=1)
    return rgba((0, 0, 0), np.clip(s, 0, 1) * power)


def turned(h, albedo, alpha, dirt=0.35):
    """Деталь, которая крутится: свет без направления (тени в углублениях), направленный блик лежит в слое корпуса."""
    n = normals(h); cavity = np.clip((nd.gaussian_filter(h, 7) - h) / 9, -0.25, 1); wide = np.clip((nd.gaussian_filter(h, 22) - h) / 16, 0, 1)
    k = 0.60 + 0.42 * n[2] ** 1.5 - cavity * 0.42 - wide * 0.22
    g = np.random.default_rng(3); grit = nd.gaussian_filter(g.normal(0, 1, h.shape), 1.2); cloud = nd.gaussian_filter(g.normal(0, 1, h.shape), 26); cloud /= cloud.std()
    px = albedo * k[..., None] + grit[..., None] * 5 + cloud[..., None] * 2.2
    px -= np.array((30, 40, 56), np.float32) * np.clip(cavity + wide * 0.6, 0, 1)[..., None] * dirt
    return Image.fromarray(np.dstack([px, alpha * 255]).clip(0, 255).astype(np.uint8), "RGBA")


def with_shadow(im, size, dx=3, dy=5, blur=5, power=0.55):
    """Поля вокруг вращающейся детали с мягкой тенью под ней (тень без сдвига: деталь крутится)."""
    a = np.zeros((size, size), np.float32); o = (size - im.width) // 2; a[o:o + im.height, o:o + im.width] = arr(im.getchannel("A"))
    s = nd.gaussian_filter(a, blur); out = Image.fromarray(np.dstack([np.zeros((size, size, 3)), np.clip(s * power * 1.5, 0, power) * 255]).astype(np.uint8), "RGBA")
    out.alpha_composite(im, (o, o)); return out


def winding(base, tint, n=960):
    """Моток: торцы тысяч витков. Блестит двумя веерами, у каждого витка угол чуть свой."""
    spread = 1.07; y, x = np.mgrid[0:n, 0:n].astype(np.float32) - (n - 1) / 2; R = n / 2 / spread
    r, a = np.hypot(x, y) / R, np.arctan2(y, x); g = np.random.default_rng(8); m = 2400
    fine, mid, slow = (nd.gaussian_filter1d(g.normal(0, 1, m), s) for s in (0.7, 5, 60)); fine, mid, slow = fine / fine.std(), mid / mid.std(), slow / slow.std()
    ring = lambda v: np.interp(r, np.linspace(0, 1.1, m), v)
    phase = a + ring(slow) * 0.10 + ring(mid) * 0.07 + noise(40, (n, n), 4) * 0.03
    fan = lambda c, w: np.exp(-((np.angle(np.exp(1j * (phase - c)))) / w) ** 2)
    shine = fan(-2.15, .34) * 1.0 + fan(0.98, .30) * 0.62 + fan(-0.75, .16) * 0.30 + fan(2.4, .18) * 0.22
    shine *= np.clip(0.72 + ring(mid) * 0.20 + ring(fine) * 0.16, 0.1, 1.5)
    k = 1 + ring(fine) * 0.10 + ring(mid) * 0.07 + ring(slow) * 0.05
    px = np.array(base, np.float32) * k[..., None] + np.array(tint, np.float32) * (shine * 0.80)[..., None]
    px *= np.clip((1.004 - r) / 0.02, 0, 1)[..., None] * 0.55 + 0.45                          # внешний виток уходит вниз
    solid = np.clip((1 - r) * R, 0, 1); shade = np.clip(1 - (r - 1) / (spread - 1), 0, 1) ** 1.6 * 0.6
    return Image.fromarray(np.dstack([px * solid[..., None], np.maximum(solid, shade * (r > 0.9)) * 255]).clip(0, 255).astype(np.uint8), "RGBA")


def ring_light(layer, cx, cy, inner, outer, power=0.30):
    """Неподвижный свет на вращающихся ступицах: бортик у края и у отверстия."""
    y, x = np.mgrid[0:H, 0:W].astype(np.float32) / S; r = np.hypot(x - cx, y - cy)
    h = np.exp(-((r - outer + 7) / 5) ** 2) * 7 + np.exp(-((r - inner - 8) / 6) ** 2) * 8
    n = normals(h * S); d = lit(n) - LIGHT[2]; zone = np.clip(outer - r, 0, 1) * np.clip(r - inner, 0, 1)
    layer.alpha_composite(rgba((255, 255, 255), np.clip(d * 2.2, 0, 1) * power * zone * 1.4)); layer.alpha_composite(rgba((0, 0, 0), np.clip(-d * 1.8, 0, 1) * power * zone * 1.3))
    slope = ((x - cx) * LIGHT[0] + (y - cy) * LIGHT[1]) / outer
    layer.alpha_composite(rgba((255, 255, 255), np.clip(slope, 0, 1) * 0.16 * zone)); layer.alpha_composite(rgba((0, 0, 0), np.clip(-slope, 0, 1) * 0.26 * zone))


def screw(layer, x, y, r=15):
    """Крестовый винт в гнезде: металл с круговой шлифовкой."""
    n = int((r + 9) * S * 2); q = 2; k = n * q; yy, xx = np.mgrid[0:k, 0:k].astype(np.float32) - k / 2; d = np.hypot(xx, yy) / (S * q); a = np.arctan2(yy, xx)
    dome = np.sqrt(np.clip(1 - (d / (r * 1.35)) ** 2, 0, 1)) * r * 0.55
    u, v = xx * math.cos(.5) + yy * math.sin(.5), -xx * math.sin(.5) + yy * math.cos(.5); u, v = np.abs(u) / (S * q), np.abs(v) / (S * q)
    cross = np.clip(np.maximum(2.6 - u, 2.6 - v) / 1.2, 0, 1) * np.clip((r * 0.66 - d) / 1.5, 0, 1)
    h = (dome - cross * 5) * S * q; nn = normals(nd.gaussian_filter(h, 1.2)); f = lit(nn)
    metal = 26 + 95 * f ** 2.2 + 85 * np.clip(np.cos(a - math.atan2(LIGHT[1], LIGHT[0])), 0, 1) ** 6 * (1 - cross) * np.clip(d / r, 0, 1) - cross * 48
    metal += nd.gaussian_filter1d(np.random.default_rng(1).normal(0, 1, (k, k)), 3, axis=1) * 5
    head = np.clip(r - d, 0, 1); pit = np.clip((r + 7 - d) / 7, 0, 1) ** 0.7 * 0.85
    px = np.dstack([metal * head * 1.0, metal * head * 1.0, metal * head * 1.04, np.maximum(head, pit) * 255]).clip(0, 255).astype(np.uint8)
    im = Image.fromarray(px, "RGBA").resize((n, n), Image.Resampling.LANCZOS); layer.alpha_composite(im, (round(x * S - n / 2), round(y * S - n / 2)))


def hole(layer, x, y, r, square=False):
    """Сквозное отверстие с толщиной стенки: дальний край ловит свет."""
    n = int((r + 10) * S * 2); c = n / 2; yy, xx = np.mgrid[0:n, 0:n].astype(np.float32) - c
    dist = (lambda dx, dy: np.hypot(np.maximum(np.abs(xx - dx * S) - (r - 7) * S, 0), np.maximum(np.abs(yy - dy * S) - (r - 7) * S, 0)) / S + r - 7) if square else (lambda dx, dy: np.hypot(xx - dx * S, yy - dy * S) / S)
    mouth, deep = np.clip((r - dist(0, 0)) * S, 0, 1), np.clip((r - 1 - dist(-4, -7)) * 0.35, 0, 1)
    wall = np.clip(1 - deep, 0, 1) * mouth; ang = np.clip((xx * -LIGHT[0] + yy * -LIGHT[1]) / (r * S), 0, 1)
    px = 5 + wall * (18 + 95 * ang); rim = np.exp(-((dist(0, 0) - r - 1.6) / 1.4) ** 2)
    side = -(xx * LIGHT[0] + yy * LIGHT[1]) / (r * S)
    im = np.dstack([np.where(mouth > 0, px, np.where(side > 0, 255, 0))] * 3 + [np.maximum(mouth, rim * np.abs(side) * 0.45) * 255])
    layer.alpha_composite(Image.fromarray(im.clip(0, 255).astype(np.uint8), "RGBA"), (round(x * S - c), round(y * S - c)))


def moulded(layer, m, depth=1.0):
    """Знак, отлитый в корпусе: только свет и тень по краю."""
    edge(layer, m, 0.5 * depth, 0.75 * depth, 1.0); layer.alpha_composite(rgba((0, 0, 0), arr(m) * 0.10 * depth))
