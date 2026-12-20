"""Packs the OPRA headphone database into the single file the player reads.

    python tools/opra/pack.py database_v1.jsonl <source commit> <date>

Source: https://github.com/opra-project/OPRA (dist/database_v1.jsonl), CC BY-SA 4.0.
The output, assets/opra/headphones.bin, is an adaptation of that data and stays under CC BY-SA 4.0.

Output: gzip, UTF-8, one record per line, tab separated:
    OPRA  1  commit  date
    P  vendor  product
    E  id  author  details  gain_db  bands      (belongs to the P above)
bands: type frequency:gain:q, joined by ';'. Types: p peak, l low shelf, h high shelf, c low pass (slope in dB/oct).
"""
import gzip, json, os, sys

TYPES = {"peak_dip": "p", "low_shelf": "l", "high_shelf": "h", "low_pass": "c"}
source, commit, date = sys.argv[1:4]
rows = [json.loads(line) for line in open(source, encoding="utf-8") if line.strip()]
vendors = {r["id"]: r["data"]["name"] for r in rows if r["type"] == "vendor"}
products = {r["id"]: r["data"] for r in rows if r["type"] == "product"}
profiles = {}
for r in rows:
    if r["type"] == "eq" and r["data"]["type"] == "parametric_eq":
        profiles.setdefault(r["data"]["product_id"], []).append(r)


def num(v):
    return format(round(v, 3), "g") if abs(v) < 1e5 else str(int(v))


def clean(s):
    return " ".join((s or "").split())


def band(b):
    kind = TYPES[b["type"]]                       # незнакомый тип — ошибка, а не тихий пропуск
    if kind == "c" and b["slope"] != 12:
        raise ValueError(f"low pass slope {b['slope']}")
    return f"{kind}{num(b['frequency'])}:{num(b.get('gain_db', 0))}:{num(b.get('q', b.get('slope', 12)))}"


def order(r):                                     # сначала ручная настройка, потом автоматические
    d = r["data"]
    return (d["author"] != "oratory1990", "rtings" not in d["author"].lower(), clean(d.get("details")).lower(), r["id"])


out, count = [f"OPRA\t1\t{commit}\t{date}"], 0
models = sorted((vendors[products[p]["vendor_id"]], products[p]["name"], p) for p in profiles)
for vendor, name, pid in sorted(models, key=lambda m: (m[0].lower(), m[1].lower())):
    out.append(f"P\t{clean(vendor)}\t{clean(name)}")
    for r in sorted(profiles[pid], key=order):
        d = r["data"]
        eq = d["parameters"]
        out.append("\t".join(["E", r["id"], clean(d["author"]), clean(d.get("details")), num(eq.get("gain_db", 0)),
                              ";".join(band(b) for b in eq["bands"])]))
        count += 1

target = os.path.join(os.path.dirname(__file__), "..", "..", "assets", "opra", "headphones.bin")
with open(target, "wb") as f:
    f.write(gzip.compress(("\n".join(out) + "\n").encode("utf-8"), 9, mtime=0))
print(len(models), "models,", count, "profiles,", os.path.getsize(target), "bytes")
