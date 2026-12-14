#!/usr/bin/env python3
"""Evalua un modelo ONNX de 68 landmarks frente a LBF sobre frames grabados (4.7).

Herramienta de desarrollo, NO forma parte de la aplicacion: requiere Python 3
con numpy, Pillow y onnxruntime.

Captura de datos con el host:
  Simtrack.KinectHost.exe --freenect --quiet --dump-frames=frames --landmarklog=lbf.csv
  (en IR: anadir --ir-video)

Uso:
  python tools/Evaluate-OnnxLandmarks.py --frames frames --landmarks lbf.csv \
      --model face_landmarks.onnx [--overlay overlay.png]

Formato del modelo probado (yinguobing/head-pose-estimation, 28 MB): entrada
float [N,128,128,3] RGB 0..255 (normalizacion interna), salida [N,136] con
68 puntos (x,y) en 0..1 relativos al recorte cuadrado. El recorte se hace como
su codigo: caja de la cara desplazada 15 % en Y, cuadrada al lado mayor y
escalada a 128x128.

Metricas:
  - distancia media ONNX-LBF normalizada por la distancia entre ojos (36-45);
  - ratio de la distancia entre ojos ONNX/LBF;
  - ruido de alta frecuencia (sd de la 1a diferencia / sqrt2) de los 6 puntos
    de PnP (30,36,45,48,54,8) para cada metodo;
  - tiempo de inferencia (mediana/p95).
"""
import argparse
import glob
import math
import os
import statistics
import sys
import time

import numpy as np
from PIL import Image, ImageDraw

KEY = [30, 36, 45, 48, 54, 8]


def refine(x, y, w, h, maxw, maxh, shift=0.15):
    x1, y1, x2, y2 = float(x), float(y), float(x + w), float(y + h)
    y1 += h * shift
    y2 += h * shift
    cx = (x1 + x2) / 2
    cy = (y1 + y2) / 2
    side = max(w, h)
    return (min(max(cx - side / 2, 0), maxw), min(max(cy - side / 2, 0), maxh),
            min(max(cx + side / 2, 0), maxw), min(max(cy + side / 2, 0), maxh))


def dist(a, b):
    return math.hypot(a[0] - b[0], a[1] - b[1])


def load_landmarks(path):
    rows = []
    for line in open(path, encoding="utf-8", errors="ignore"):
        p = line.strip().split(";")
        if len(p) < 6 + 136 or p[1] != "1":
            continue
        ms = float(p[0])
        fx, fy, fw, fh = map(float, p[2:6])
        pts = [(float(p[6 + i * 2]), float(p[7 + i * 2])) for i in range(68)]
        rows.append((ms, fx, fy, fw, fh, pts))
    return rows


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--frames", required=True)
    ap.add_argument("--landmarks", required=True)
    ap.add_argument("--model", required=True)
    ap.add_argument("--overlay")
    ap.add_argument("--max-gap-ms", type=float, default=20.0)
    args = ap.parse_args()

    try:
        import onnxruntime as ort
    except ImportError:
        print("Falta onnxruntime (pip install onnxruntime); es una herramienta de desarrollo.", file=sys.stderr)
        return 2

    sess = ort.InferenceSession(args.model, providers=["CPUExecutionProvider"])
    inp = sess.get_inputs()[0]
    print("modelo: %s (%.1f MB)  entrada %s %s %s  salida %s" % (
        os.path.basename(args.model), os.path.getsize(args.model) / 1048576.0,
        inp.name, inp.type, inp.shape,
        [(o.name, o.shape) for o in sess.get_outputs()]))

    lbf = load_landmarks(args.landmarks)
    frames = sorted(glob.glob(os.path.join(args.frames, "rgb_*.png")) + glob.glob(os.path.join(args.frames, "ir_*.png")))
    print("frames: %d  lbf ok: %d" % (len(frames), len(lbf)))
    if not frames or not lbf:
        print("Sin datos", file=sys.stderr)
        return 1

    times = []
    pairs = []

    for f in frames:
        name = os.path.basename(f)
        ms = float(name.split("_", 1)[1][:-4])
        best = min(lbf, key=lambda r: abs(r[0] - ms))
        if abs(best[0] - ms) > args.max_gap_ms:
            continue

        img = Image.open(f)
        maxw, maxh = img.size
        x1, y1, x2, y2 = refine(best[1], best[2], best[3], best[4], maxw, maxh)
        if x2 - x1 < 8 or y2 - y1 < 8:
            continue

        crop = img.crop((int(x1), int(y1), int(x2), int(y2))).convert("RGB").resize((128, 128), Image.BILINEAR)
        blob = np.asarray(crop, dtype=np.float32)[None, :, :, :]
        t0 = time.perf_counter()
        out = sess.run(None, {inp.name: blob})[0]
        times.append((time.perf_counter() - t0) * 1000.0)

        m = out[0].reshape(68, 2)
        onnx_pts = list(zip(x1 + m[:, 0] * (x2 - x1), y1 + m[:, 1] * (y2 - y1)))
        pairs.append((ms, best[5], onnx_pts, f))

    if not pairs:
        print("Sin pares frame-landmarks", file=sys.stderr)
        return 1

    print("pares: %d  inferencia mediana %.1f ms  p95 %.1f ms" % (
        len(pairs), statistics.median(times), sorted(times)[int(len(times) * 0.95)]))

    d6 = []
    dall = []
    eye_ratio = []
    for _, l, o, _ in pairs:
        e = max(1e-6, dist(l[36], l[45]))
        d6.append(sum(dist(l[i], o[i]) for i in KEY) / 6.0 / e)
        dall.append(sum(dist(l[i], o[i]) for i in range(68)) / 68.0 / e)
        eye_ratio.append(dist(o[36], o[45]) / e)

    print("dist ONNX-LBF / ojos:  6 pts %.3f   68 pts %.3f" % (statistics.mean(d6), statistics.mean(dall)))
    print("dist ojos ONNX/LBF: media %.3f  sd %.3f" % (statistics.mean(eye_ratio), statistics.pstdev(eye_ratio)))

    def jitter(which):
        dx = []
        dy = []
        for i in range(1, len(pairs)):
            dt = (pairs[i][0] - pairs[i - 1][0]) / 1000.0
            if not (0.01 < dt < 0.08):
                continue
            a = pairs[i][1] if which == "lbf" else pairs[i][2]
            b = pairs[i - 1][1] if which == "lbf" else pairs[i - 1][2]
            for k in KEY:
                dx.append(a[k][0] - b[k][0])
                dy.append(a[k][1] - b[k][1])
        return statistics.pstdev(dx) / math.sqrt(2), statistics.pstdev(dy) / math.sqrt(2)

    print("jitter HF (px) LBF  x %.2f  y %.2f" % jitter("lbf"))
    print("jitter HF (px) ONNX x %.2f  y %.2f" % jitter("onnx"))

    if args.overlay:
        _, l, o, f = pairs[len(pairs) // 2]
        img = Image.open(f).convert("RGB")
        dr = ImageDraw.Draw(img)
        for (px, py) in l:
            dr.ellipse([px - 2, py - 2, px + 2, py + 2], outline=(0, 255, 0))
        for (px, py) in o:
            dr.ellipse([px - 2, py - 2, px + 2, py + 2], outline=(255, 60, 60))
        img.save(args.overlay)
        print("overlay: " + args.overlay + " (verde=LBF, rojo=ONNX)")

    return 0


if __name__ == "__main__":
    sys.exit(main())
