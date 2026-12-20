"""SONY -> SUKA on the cassette shells.

    python tools/art/relabel.py <folder with the original pictures> <output folder> [preview.png]

The S stays the original one; U, K and A are drawn as outlines with the proportions of the
original letters and "printed" the way the originals are: the colour across a letter's edge
(rim, halo, emboss) is measured on the old letters and applied to the new ones, so gold foil
stays foil and moulded letters stay moulded.
Needs Pillow, numpy, scipy.
"""
import glob
import os
import sys

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage as nd

SS = 8                      # supersampling of the outlines


def bezier(p0, p1, p2, p3, n=24):
    t = np.linspace(0, 1, n)[:, None]
    p0, p1, p2, p3 = map(np.array, (p0, p1, p2, p3))
    return [tuple(p) for p in (1 - t) ** 3 * p0 + 3 * (1 - t) ** 2 * t * p1 + 3 * (1 - t) * t ** 2 * p2 + t ** 3 * p3]


# Outlines: cap height 100, baseline 0, y up. Slabs 14 high, thick stems ~32, thin ones ~19.
U = [
    [(0, 86), (62, 86), (62, 100), (0, 100)], [(98, 86), (158, 86), (158, 100), (98, 100)],
    [(14, 90), (14, 38)] + bezier((14, 38), (14, 8), (38, -5), (77, -5)) + bezier((77, -5), (116, -5), (139, 8), (139, 38))
    + [(139, 90), (119, 90), (119, 38)] + bezier((119, 38), (119, 20), (107, 9.5), (84, 9.5))
    + bezier((84, 9.5), (59, 9.5), (46, 20), (46, 38)) + [(46, 90)],
]
K = [
    [(14, 0), (46, 0), (46, 100), (14, 100)], [(0, 86), (60, 86), (60, 100), (0, 100)], [(0, 0), (60, 0), (60, 14), (0, 14)],
    [(46, 27), (131, 90), (106, 90), (46, 51)], [(90, 86), (152, 86), (152, 100), (90, 100)],
    [(66, 44), (94, 62), (160, 10), (112, 10)], [(98, 0), (172, 0), (172, 14), (98, 14)],
]
A = [
    [(64, 100), (101, 100), (153, 10), (113, 10)], [(64, 100), (78, 76), (43, 10), (20, 10)], [(34, 27), (120, 27), (112, 40), (42, 40)],
    [(0, 0), (58, 0), (58, 14), (0, 14)], [(95, 0), (170, 0), (170, 14), (95, 14)],
]
GLYPHS = [(U, 0), (K, 164), (A, 333)]
WIDTH = 503


def draw_letters(shape, left, right, top, base):
    """Coverage mask of UKA inside a crop; returned at SS resolution."""
    h, w = shape
    img = Image.new('L', (w * SS, h * SS))
    d = ImageDraw.Draw(img)
    kx, ky = (right - left) / WIDTH, (base - top) / 100
    for outline, offset in GLYPHS:
        for poly in outline:
            d.polygon([((left + (x + offset) * kx) * SS, (base - y * ky) * SS) for x, y in poly], fill=255)
    m = nd.gaussian_filter(np.asarray(img, float) / 255, SS * 0.35)          # corners as soft as in print
    return m > 0.5


def signed_distance(mask_ss):
    """Distance to the letter edge in picture pixels: positive inside."""
    d = nd.distance_transform_edt(mask_ss) - nd.distance_transform_edt(~mask_ss)
    h, w = mask_ss.shape[0] // SS, mask_ss.shape[1] // SS
    return d.reshape(h, SS, w, SS).mean((1, 3)) / SS


def upscaled(mask_like):
    h, w = mask_like.shape
    return np.asarray(Image.fromarray(mask_like.astype(np.float32)).resize((w * SS, h * SS), Image.BICUBIC))


def edge_profile(crop, sdf, where, background):
    """Colour offset from the background as a function of distance to the edge."""
    steps = np.arange(-4, 6.01, 0.25)
    rows = []
    for s in steps:
        pick = where & (np.abs(sdf - s) < 0.3)
        rows.append(np.median((crop - background)[pick], 0) if pick.sum() > 5 else np.full(3, np.nan))
    rows = np.array(rows)
    for c in range(3):
        ok = ~np.isnan(rows[:, c])
        rows[:, c] = np.interp(steps, steps[ok], rows[ok, c])
    return steps, rows


def clean(crop, dirty, write, along, streaks):
    """The picture without the letters: the material continued along its grain.

    Broad tone comes from the clean pixels around, the texture is copied as a whole strip from
    the nearest clean place, so brushed metal, foil paper and print keep their own structure."""
    work, bad = (crop, dirty) if along == 1 else (crop.transpose(1, 0, 2), dirty.T)
    good = (~bad).astype(float)
    across = 0.0 if streaks else 2.5
    blur = lambda v, s: nd.gaussian_filter(v, (across, s), mode='nearest')
    tone = np.empty_like(work)
    near, far = blur(good, 5), blur(good, 45)
    for c in range(3):
        a = blur(work[..., c] * good, 5) / np.maximum(near, 1e-6)
        b = blur(work[..., c] * good, 45) / np.maximum(far, 1e-6)
        k = np.clip(near * 3, 0, 1)
        tone[..., c] = a * k + b * (1 - k)
    rest = work - tone
    free = np.flatnonzero(~bad.any(0))
    run = max(np.split(free, np.flatnonzero(np.diff(free) != 1) + 1), key=len)       # widest clean strip
    strip = rest[:, run]
    strip = strip - strip.mean((0, 1)) if not streaks else strip - strip.mean(1, keepdims=True)
    mirrored = np.concatenate([strip, strip[:, ::-1]], 1)
    texture = mirrored[:, np.arange(work.shape[1]) % mirrored.shape[1]]
    filled = tone + texture if along == 1 else tone        # see-through shell: no paper to copy
    edge = nd.gaussian_filter(bad.astype(float), 0.6)[..., None]
    out = work * (1 - np.clip(edge * 1.6, 0, 1)) + filled * np.clip(edge * 1.6, 0, 1)
    out = out if along == 1 else out.transpose(1, 0, 2)
    return np.where(write[..., None], out, crop)


def boxes(contrast, limit):
    lab, n = nd.label(contrast > limit)
    res = []
    for s in nd.find_objects(lab):
        res.append((s[1].start, s[0].start, s[1].stop, s[0].stop))
    return sorted(res)


def replace(pic, box, letters, cap, old_mask, erase, along, rng, streaks=False, moulded=False, foil=False):
    """letters: x-range for UKA; cap: (top, baseline); old_mask: old letters at SS; erase: area allowed to change."""
    x0, y0, x1, y1 = box
    crop = pic[y0:y1, x0:x1].copy()
    old = signed_distance(old_mask)
    dirty = old > -3.0
    everywhere = np.ones(crop.shape[:2], bool)
    bare = clean(crop, dirty, everywhere, along, streaks)          # as if nothing had ever been printed
    back = np.where(erase[..., None], bare, crop)
    new = signed_distance(draw_letters(crop.shape[:2], letters[0], letters[1], cap[0], cap[1]))
    if moulded:
        # a moulded letter is only its outline catching the light: strength taken from the old S
        lift = (crop - bare)[~erase & (old > -1.2)]
        lift = lift[np.argsort(lift.sum(1))][-max(8, len(lift) // 5):].mean(0)
        ink = np.exp(-(new / 0.62) ** 2)[..., None] * lift
    else:
        steps, profile = edge_profile(crop, old, old > -4.5, bare)
        ink = np.stack([np.interp(new, steps, profile[:, c]) for c in range(3)], 2)
        ink[new < -3] = 0
        if foil:                                          # gold foil glints along its edge
            rim = crop[~erase & (np.abs(old - 0.4) < 0.9)]
            glint = rim[np.argsort(rim.sum(1))][-len(rim) // 3:].mean(0) - np.median(crop[old > min(2.0, old.max() * 0.6)], 0)
            light = 0.55 + 0.45 * nd.gaussian_filter(rng.random(new.shape), 1.5) * 2 - 0.2
            ink += np.exp(-((new - 0.35) / 0.5) ** 2)[..., None] * np.maximum(glint, 0) * light[..., None]
        inside = old > 2.0
        if inside.sum() > 40:
            grain = crop[inside] - np.median(crop[inside], 0)
            grain = grain[np.abs(grain).max(1) < 22]
            spots = grain[rng.integers(0, len(grain), new.shape)]
            ink += nd.gaussian_filter(spots, (0.5, 0.5, 0)) * 1.3 * np.clip(new - 0.5, 0, 1)[..., None]
    pic[y0:y1, x0:x1] = np.clip(back + ink, 0, 255)


def label_logo(pic, name, rng):
    """The printed logo. Returns the mask of the old SONY at SS with its S box, for the moulded one."""
    if name == 'metal_master':
        box = (866, 20, 1102, 78)
    elif name == 'metal':
        box = (136, 432, 430, 496)
    else:
        box = (150, 434, 440, 478)
    x0, y0, x1, y1 = box
    crop = pic[y0:y1, x0:x1]
    middle = np.median(crop.reshape(-1, 3), 0)
    contrast = np.abs(crop - middle).max(2)
    peak = np.percentile(contrast, 99.5)
    big = [b for b in boxes(nd.gaussian_filter(contrast, 0.5), peak * 0.42) if b[3] - b[1] > 11 and b[2] - b[0] > 9]
    # S, O, N, Y stand in a row with the same height; the ® is smaller
    tall = np.median([b[3] - b[1] for b in big])
    row = [b for b in big if b[3] - b[1] > 0.75 * tall][:4]
    assert len(row) == 4, (name, big)
    s, o, n, y = row
    old_mask = upscaled(nd.gaussian_filter(contrast, 0.3)) > peak * 0.5
    if name == 'metal':                                  # foil sparkle must not punch holes in the letters
        old_mask = nd.binary_closing(np.pad(old_mask, SS), np.ones((3, 3), bool), iterations=SS)[SS:-SS, SS:-SS]
    keep = np.zeros(crop.shape[:2], bool)
    keep[max(0, s[1] - 4):s[3] + 5, o[0] - 2:min(crop.shape[1], y[2] + {'metal': 18, 'metal_master': 4, 'ucx': 24}.get(name, 12))] = True
    wide = np.zeros_like(old_mask)                       # only the letters themselves are "old ink"
    wide[(s[1] - 1) * SS:(s[3] + 1) * SS, max(0, s[0] - 1) * SS:(y[2] + 1) * SS] = True
    marks = old_mask & np.kron(keep, np.ones((SS, SS), bool))
    print(f'{name:13} label S{s} O{o} N{n} Y{y}')
    replace(pic, box, (o[0] + 0.2, y[2] + 1.0), (n[1] + 0.3, n[3] - 0.3), (old_mask & wide) | marks, keep, 1, rng, streaks=name.startswith('ucx'), foil=name == 'metal')
    return (old_mask & wide)[(s[1] - 1) * SS:(s[3] + 1) * SS, s[0] * SS:y[2] * SS], (o[0] - s[0]) / (y[2] - s[0])


def moulded_logo(pic, name, template, share, rng):
    """The same word moulded into the dark shell; found by its place, shaped by the printed one."""
    if name == 'chf':
        box, word = (968, 12, 1094, 50), (973.6, 1081.0, 23.2, 41.8)
    else:
        box, word = (964, 12, 1090, 48), (970.2, 1079.4, 20.4, 40.0)
    x0, y0, x1, y1 = box
    left, right, top, bottom = word
    mask = np.zeros(((y1 - y0) * SS, (x1 - x0) * SS), bool)
    w, h = int((right - left) * SS), int((bottom - top) * SS)
    shape = np.asarray(Image.fromarray(template).resize((w, h), Image.BILINEAR)) if template.dtype != bool else \
        np.asarray(Image.fromarray(template.astype(np.uint8) * 255).resize((w, h), Image.BILINEAR)) > 127
    ox, oy = int((left - x0) * SS), int((top - y0) * SS)
    mask[oy:oy + h, ox:ox + w] = shape
    start = left + share * (right - left)
    erase = np.zeros((y1 - y0, x1 - x0), bool)
    erase[:, int(start - x0 - 2):int(right - x0 + 4)] = True
    cap = (top - y0 + 1.0, bottom - y0 - 1.0)
    replace(pic, box, (start - x0, right - x0 + 1.0), cap, mask, erase, 0 if name == 'chf' else 1, rng, moulded=True)


def main():
    source, target = sys.argv[1], sys.argv[2]
    os.makedirs(target, exist_ok=True)
    rng = np.random.default_rng(46)
    files = sorted(glob.glob(os.path.join(source, '*.jpg')))
    sheet = Image.new('RGB', (1500, len(files) * 170))
    masks = {}
    pictures = {}
    for path in files:
        name = os.path.splitext(os.path.basename(path))[0]
        image = Image.open(path)
        pictures[name] = (path, image.info.get('icc_profile'), np.asarray(image.convert('RGB').rotate(-90, expand=True), float).copy())
        masks[name] = label_logo(pictures[name][2], name, rng)
    template, share = masks['metal']                     # the largest and cleanest print
    for i, (name, (path, icc, pic)) in enumerate(pictures.items()):
        if name != 'metal_master':
            moulded_logo(pic, name, template, share, rng)
        out = Image.fromarray(np.round(pic).astype(np.uint8))
        out.rotate(90, expand=True).save(os.path.join(target, name + '.jpg'), quality=95, subsampling=0, **({'icc_profile': icc} if icc else {}))
        a = out.crop((930, 10, 1150, 90) if name == 'metal_master' else (130, 425, 440, 510))
        sheet.paste(a.resize((int(a.width * 165 / a.height), 165), Image.LANCZOS), (0, i * 170))
        b = out.crop((950, 0, 1170, 60))
        sheet.paste(b.resize((605, 165), Image.LANCZOS).point(lambda v: min(255, int(v * 2.4))), (640, i * 170))
    if len(sys.argv) > 3:
        sheet.save(sys.argv[3])


main()
