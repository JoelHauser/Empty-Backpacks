# Usage: python -I variety.py <pmsh> <pdef> <out.png>
# The same pack half full, packed four ways: plain, contents to one side, settled low with big
# items, lumpy. Weights come from the same formula as Core/Variety.Weights would give such packs.
import sys, struct, numpy as np, os
sys.path.insert(0, os.path.dirname(__file__)); import pmsh
from PIL import Image, ImageDraw
pm, pd, out = sys.argv[1:4]
m = pmsh.read(pm); V, T = m['V'], m['T']; n = len(V)
b = open(pd, 'rb').read(); o = 4
nf, nv = struct.unpack_from('<ii', b, o); o += 8
frames = []
for _ in range(nf):
    e = struct.unpack_from('<f', b, o)[0]; o += 4
    dp = np.frombuffer(b, '<f4', nv*3, o).reshape(nv, 3); o += nv*24
    frames.append((e, dp))
origin, right, up, back = np.frombuffer(b, '<f4', 12, o).reshape(4, 3); o += 48
nvar = struct.unpack_from('<i', b, o)[0]; o += 4
var = []
for _ in range(nvar):
    var.append(np.frombuffer(b, '<f4', nv*3, o).reshape(nv, 3)); o += nv*12
def empty(e):
    pts = [(0.0, np.zeros_like(V))] + frames
    for (e0, d0), (e1, d1) in zip(pts, pts[1:]):
        if e <= e1: return d0 + (d1 - d0) * (e - e0) / (e1 - e0)
    return pts[-1][1]
# SlackLeft, SlackRight, SlackTop, BulgeLow, LumpsA, LumpsB
cases = [('plain, small items', [0, 0, .45, .25, .1, .1]),
         ('items to the right', [.9, 0, .5, .3, .15, .05]),
         ('items to the left', [0, .9, .5, .3, .05, .15]),
         ('big hard items', [.1, 0, .7, .75, .7, .25])]
light = np.array([0.35, 0.55, 0.76]); light /= np.linalg.norm(light)
W = H = 330; pad = 12
def project(P, view):
    rel = P - origin
    if view == 'side': return np.stack([rel @ back, rel @ up, rel @ right], 1)
    d = back; sx = np.cross(d, up); sx /= np.linalg.norm(sx)
    return np.stack([rel @ sx, rel @ up, rel @ d], 1)
rows = []
for view in ('side', 'behind'):
    projs = []
    for label, wts in cases:
        P = V + empty(0.5) + sum(w * var[i] for i, w in enumerate(wts) if i < len(var))
        projs.append(project(P, view))
    allp = np.concatenate(projs); lo, hi = allp[:, :2].min(0), allp[:, :2].max(0); sc = (W - 2*pad) / max(hi - lo)
    row = []
    for (label, _), a in zip(cases, projs):
        img = Image.new('RGB', (W, H), (27, 29, 32)); dr = ImageDraw.Draw(img)
        nrm = np.cross(a[T[:,1]] - a[T[:,0]], a[T[:,2]] - a[T[:,0]]); ln = np.linalg.norm(nrm, axis=1); ok = ln > 1e-12; nrm[ok] /= ln[ok, None]
        nrm[nrm[:, 2] < 0] *= -1; shade = np.clip(nrm @ light, 0, 1) * .85 + .12
        xy = (a[:, :2] - lo) * sc + pad; xy[:, 1] = H - xy[:, 1]
        for t in np.argsort(a[T].mean(1)[:, 2]):
            s_ = shade[t]; dr.polygon([tuple(xy[i]) for i in T[t]], fill=(int(200*s_), int(190*s_), int(160*s_)))
        dr.text((8, 6), f'50% full, {label} [{view}]', fill=(230, 230, 230)); row.append(img)
    rows.append(row)
img = Image.new('RGB', (W * len(cases), H * 2 + 20), (27, 29, 32))
for r, row in enumerate(rows):
    for c, im in enumerate(row): img.paste(im, (c * W, 20 + r * H))
ImageDraw.Draw(img).text((8, 4), m['name'] + ' - variety', fill=(255, 255, 255)); img.save(out); print(out)
