"""Digitaliza el terreno del mapa MEPBM Tercera Edad 2950 desde la imagen oficial.
Herramienta de digitalización (no se compila ni se despliega con el paquete TS).
Fuente única del mapa: backend/MEPBMmanager.Api/Data/map2950_initial.json.

Uso:
    python digitize_map_2950_auto.py [--image ruta_al_mapa.jpg] [--json ruta_a_map2950_initial.json]

Reescribe en el JSON el campo "terrain" de TODOS los hexes (01x01..44x39, 1716) usando:
  - Rejilla ajustada por autocorrelacion de las lineas del mapa:
        paso columna px=56, paso fila py=52, filas pares desplazadas +28 px,
        centro de (col,row):  x = x0 + (col-1)*px + (28 si (row-1) par)
                              y = y0 + (row-1)*py     con x0=50.6 y0=72.6
  - Clasificacion por mayoria de votos sobre un disco de radio ~11 px
    (los píxeles negros == numeros/simbolos impresos se ignoran).
  - Un hex cuyo centro 3x3 es claramente agua (predominio de azul) => 'coastal'
    (recupera lagos/bahias dibujados como blobs pequenos dentro de un hex).

Precision: alta en bloques grandes de terreno; los hexes costeros/rios/pequenas
islas pueden requerir retoques manuales.
"""
import argparse, json, os
import numpy as np
from collections import Counter
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--image", default=r"C:\Users\Iratxe\AppData\Local\Temp\opencode\2950map.jpg")
    # Fuente única: backend/MEPBMmanager.Api/Data/map2950_initial.json
    ap.add_argument("--json", default=os.path.normpath(os.path.join(
        HERE, "..", "..", "..", "backend", "MEPBMmanager.Api", "Data", "map2950_initial.json")))
    a = ap.parse_args()

    arr = np.array(Image.open(a.image).convert("RGB")).astype(np.float32)
    H, W, _ = arr.shape

    prototypes = {
        "plain": np.array([228, 232, 196]), "shore": np.array([176, 248, 184]),
        "forest": np.array([48, 192, 0]), "swamp": np.array([32, 192, 112]),
        "rough": np.array([176, 160, 80]), "mountain": np.array([160, 160, 80]),
        "desert": np.array([240, 224, 144]), "coastal": np.array([48, 232, 208]),
        "ocean": np.array([0, 112, 240]),
    }
    NAMES = list(prototypes.keys())
    PMAT = np.array([prototypes[k] for k in NAMES])
    PRIO = {"coastal": 0, "ocean": 0, "shore": 1, "plain": 2, "swamp": 2,
            "forest": 2, "rough": 3, "mountain": 4, "desert": 4}

    def cls1(p):
        return NAMES[int(np.argmin(np.linalg.norm(PMAT - p, axis=1)))]

    offs = [(dx, dy) for dy in range(-10, 11, 2) for dx in range(-10, 11, 2)
            if dx * dx + dy * dy <= 11 * 11]

    def is_water_center(x, y):
        m = np.median(arr[max(0, y - 1):y + 2, max(0, x - 1):x + 2].reshape(-1, 3), axis=0)
        return m.argmax() == 2 and m[2] > 110 and m.min() < 95

    def terrain_of(x, y):
        xi, yi = int(round(x)), int(round(y))
        votes = []
        for dx, dy in offs:
            xr, yr = np.clip(xi + dx, 0, W - 1), np.clip(yi + dy, 0, H - 1)
            p = arr[yr, xr]
            if p.max() < 80:
                continue
            votes.append(cls1(p))
        c = Counter(votes)
        mx = max(c.values())
        cands = sorted((k for k, v in c.items() if v == mx), key=lambda k: PRIO[k])
        primary = cands[0]
        if is_water_center(xi, yi) and primary not in ("ocean", "coastal", "shore", "swamp"):
            primary = "coastal"
        return primary

    px, py, x0, y0, ofs, par = 56.0, 52.0, 50.6, 72.6, 28.0, 1

    def center(col, row):
        r0 = row - 1
        return x0 + (col - 1) * px + (ofs if (r0 % 2) == par else 0.0), y0 + r0 * py

    with open(a.json, encoding="utf-8") as f:
        data = json.load(f)
    hexes = data["hexes"]
    n_new = 0
    for row in range(1, 40):
        for col in range(1, 45):
            hid = f"{col:02d}{row:02d}"
            x, y = center(col, row)
            xi, yi = int(round(x)), int(round(y))
            t = terrain_of(xi, yi) if (0 <= xi < W and 0 <= yi < H) else "ocean"
            if hid in hexes:
                hexes[hid]["terrain"] = t
            else:
                hexes[hid] = {"hexId": hid, "q": col, "r": row, "terrain": t,
                              "populationCentre": None, "armies": []}
                n_new += 1

    data["metadata"]["terrainStatus"] = (
        "DIGITIZED_FROM_IMAGE by script digitize_map_2950_auto.py. "
        "Lattice: px=56, py=52, origen=(50.6,72.6), filas pares +28px. "
        "Muestreo: mayoria por disco r~11px excluyendo negro; hex con centro azul -> coastal. "
        "Hexes costeros/lagos pequenos/rios pueden requerir retoques manuales.")
    data["metadata"]["counts"] = {"nations": 25, "populationCentres": 135,
                                 "armyStacks": 64, "totalHexes": len(hexes),
                                 "terrainClasses": len({h["terrain"] for h in hexes.values()})}
    with open(a.json, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)

    print("total:", len(hexes), "nuevos:", n_new)
    print("terrain totals:", dict(Counter(h["terrain"] for h in hexes.values())))

if __name__ == "__main__":
    main()