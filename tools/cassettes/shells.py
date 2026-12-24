"""Закрытые кассеты: корпус из assets/cassette/pictures/ahf.jpg, наклейка ложится на него как бумага."""
import os
from PIL import ImageEnhance
from matter import *

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
RIGHT_WAY = Image.Transpose.ROTATE_270                           # картинки лежат боком


def unbrand(body):
    """Тиснение на корпусе закрываем той же сеткой пластика, взятой левее с подходящим шагом."""
    px = np.asarray(body).copy()
    x0, x1, y0, y1 = 948, 1098, 12, 52
    edge = px[y0:y1, x0 - 24:x0].astype(np.int32)
    shift = min(range(170, 420), key=lambda s: np.abs(px[y0:y1, x0 - 24 - s:x0 - s].astype(np.int32) - edge).sum())
    px[y0:y1, x0:x1] = px[y0:y1, x0 - shift:x1 - shift]
    return Image.fromarray(px)


def dark_shell(color=0.35):
    body = Image.open(os.path.join(ROOT, "assets/cassette/pictures/ahf.jpg")).convert("RGB").transpose(RIGHT_WAY)
    return unbrand(ImageEnhance.Color(body).enhance(color)).convert("RGBA")


def on_shell(label, area=(96, 60, 1102, 504), sheen=0.045, fibre=0.8, body=None):
    """Наклейка на корпусе: тень, бумага, свет; окно с катушками из reels/other утоплено в неё."""
    b = lambda *v: tuple(round(a * S) for a in v); m = Image.new("L", (W, H)); ImageDraw.Draw(m).rounded_rectangle(b(*area), 12 * S, fill=255)
    well = Image.new("RGBA", (W, H)); well.alpha_composite(shadow_of(m, 1, 2, 3, 0.55)); well.alpha_composite(printed(label, m, sheen, fibre))
    rim = Image.new("L", (W, H)); ImageDraw.Draw(rim).rounded_rectangle(b(198, 236, 998, 419), 12 * S, fill=255); edge(well, rim, .5, .8, 2)
    body = body or dark_shell(); body.alpha_composite(well.resize((1280, 720), Image.Resampling.LANCZOS))
    body.paste(Image.open(os.path.join(ROOT, "assets/cassette/reels/other/frame_00.jpg")).transpose(RIGHT_WAY), (202, 240))
    return body.convert("RGB")


def closed(paint, area=(96, 60, 1102, 504), sheen=0.045, fibre=0.8, body=None):
    label = Image.new("RGBA", (W, H)); paint(label, ImageDraw.Draw(label)); return on_shell(label, area, sheen, fibre, body)
