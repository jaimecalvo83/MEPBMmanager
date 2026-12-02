"""
Digitalizar terreno del mapa Middle-earth c2950 desde la imagen.
Herramienta manual (no se compila ni se despliega con el paquete TS).
Fuente única del mapa: backend/MEPBMmanager.Api/Data/map2950_initial.json.
Uso:
  python digitize_map_2950.py --image mapa_2950.jpg --json ../../../backend/MEPBMmanager.Api/Data/map2950_initial.json --out map2950_full.json

Como funciona:
  1. El mapa usa numeracion clasica: col 01-44 (X), row 01-39 (Y). hexId = f"{col:02d}{row:02d}".
  2. Los hexes estan en rejilla offset-odd aproximada. Calibra 3 esquinas:
     0101 (arriba-izq), 4401 (arriba-der), 0139 (abajo-izq) pasando --calibrate
     haciendo clic o pasando coordenadas pixel a mano.
  3. Para cada hexId muestrea el pixel central y clasifica al color de leyenda mas cercano.
  4. Fusiona con map2950_initial.json (que ya tiene centros/ejercitos) y rellena "terrain".

Colores leyenda aproximados (ajustar con --sample si tu imagen varia):
  plain #DDE3C8, shore #CDEAC0, forest #2FAA2F, swamp #5E8F5A, rough #B8A26A,
  mountain #6B6B3A, desert #E8A94E, coastal #6ED3C8, ocean #2B6FE3
Requiere: pip install pillow numpy opencv-python (opencv opcional, solo para debug visual)
"""
import json, argparse, math
from pathlib import Path

LEGEND = {
    "plain":    (221, 227, 200),
    "shore":    (205, 234, 192),
    "forest":   (47, 170, 47),
    "swamp":    (94, 143, 90),
    "rough":    (184, 162, 106),
    "mountain": (107, 107, 58),
    "desert":   (232, 169, 78),
    "coastal":  (110, 211, 200),
    "ocean":    (43, 111, 227),
}

def nearest_terrain(rgb):
    best, bestd = "plain", 1e18
    for k, c in LEGEND.items():
        d = (rgb[0]-c[0])**2 + (rgb[1]-c[1])**2 + (rgb[2]-c[2])**2
        if d < bestd:
            bestd, best = d, k
    return best

def hex_pixel(col, row, origin, dx, dy):
    # rejilla del mapa impreso: columnas desplazadas en Y cada 2 cols (offset impar)
    x = origin[0] + (col - 1) * dx
    y = origin[1] + (row - 1) * dy + (dy / 2 if col % 2 == 0 else 0)
    return int(x), int(y)

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--image", required=True)
    ap.add_argument("--json", required=True)
    ap.add_argument("--out", required=True)
    # calibracion: pixel de 0101, pixel de 4401, pixel de 0139
    ap.add_argument("--x0101", type=int, default=None)
    ap.add_argument("--y0101", type=int, default=None)
    ap.add_argument("--x4401", type=int, default=None)
    ap.add_argument("--y4401", type=int, default=None)
    ap.add_argument("--x0139", type=int, default=None)
    ap.add_argument("--y0139", type=int, default=None)
    args = ap.parse_args()

    from PIL import Image
    img = Image.open(args.image).convert("RGB")
    W, H = img.size
    px = img.load()

    if None in (args.x0101, args.y0101, args.x4401, args.y4401, args.x0139, args.y0139):
        print(f"Imagen {W}x{H}. Calibra pasando:")
        print("  --x0101 --y0101  pixel centro del hex 0101 (arriba-izq)")
        print("  --x4401 --y4401  pixel centro del hex 4401 (arriba-der)")
        print("  --x0139 --y0139  pixel centro del hex 0139 (abajo-izq)")
        print("Consejo: abre la imagen, haz zoom y anota 3 centros. Luego relanza.")
        return

    origin = (args.x0101, args.y0101)
    dx = (args.x4401 - args.x0101) / 43.0
    dy = (args.y0139 - args.y0101) / 38.0
    print(f"dx={dx:.2f} dy={dy:.2f}")

    data = json.loads(Path(args.json).read_text(encoding="utf-8"))
    hexes = data["hexes"]
    # generar rejilla completa 01-44 x 01-39, conservar las que ya tienen centros
    full = {}
    for col in range(1, 45):
        for row in range(1, 40):
            hid = f"{col:02d}{row:02d}"
            x, y = hex_pixel(col, row, origin, dx, dy)
            x = max(0, min(W-1, x)); y = max(0, min(H-1, y))
            # media 3x3 para evitar numero impreso en el centro
            rs = gs = bs = n = 0
            for ox in (-1, 0, 1):
                for oy in (-1, 0, 1):
                    xx = max(0, min(W-1, x+ox)); yy = max(0, min(H-1, y+oy))
                    r, g, b = px[xx, yy]
                    rs += r; gs += g; bs += b; n += 1
            terrain = nearest_terrain((rs/n, gs/n, bs/n))
            base = hexes.get(hid, {"hexId": hid, "q": col, "r": row, "populationCentre": None, "armies": []})
            base.update({"hexId": hid, "q": col, "r": row, "terrain": terrain, "terrainSource": "image-digitized"})
            full[hid] = base
    data["hexes"] = full
    data["metadata"]["terrainStatus"] = "digitized-from-image - REVISAR manualmente (precision ~80-90%, numeros impresos y bordes meten ruido)"
    data["metadata"]["gridCalibration"] = {"origin0101": [args.x0101, args.y0101], "dx": dx, "dy": dy}
    Path(args.out).write_text(json.dumps(data, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"OK: {len(full)} hexes -> {args.out}")

if __name__ == "__main__":
    main()
