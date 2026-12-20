# Usage: python -I render.py <pmsh> <pdef> <out.png> [emptiness...]
# Renders a pack at several emptiness values (0 = vanilla) from the side and from behind-left,
# flat shaded so folds show. Uses the pack frame the deformer measured, so every pack faces the
# same way: the wearer is on the left of the side view.
import sys, struct, numpy as np
from PIL import Image, ImageDraw
pm, pd, out = sys.argv[1], sys.argv[2], sys.argv[3]
levels = [float(x) for x in sys.argv[4:]] or [0.0, 0.5, 1.0]
def read_pmsh(p):
    b = open(p, 'rb').read(); o = 4
    nl, n, ni, nb, nn = struct.unpack_from('<iiiii', b, o); o += 20
    name = b[o:o+nl].decode(); o += nl
    def arr(cnt, dt, shape):
        nonlocal o; a = np.frombuffer(b, dt, cnt, o).reshape(shape); o += a.nbytes; return a
    V = arr(n*3, '<f4', (n, 3)); N = arr(n*3, '<f4', (n, 3)); arr(n*4, '<f4', (n, 4))
    T = arr(ni, '<i4', (-1, 3)); BI = arr(n*4, '<i4', (n, 4)); BW = arr(n*4, '<f4', (n, 4))
    return name, V, T, BI, BW
def read_pdef(p, n):
    b = open(p, 'rb').read(); o = 4
    nf, nv = struct.unpack_from('<ii', b, o); o += 8
    frames = []
    for _ in range(nf):
        e = struct.unpack_from('<f', b, o)[0]; o += 4
        dp = np.frombuffer(b, '<f4', nv*3, o).reshape(nv, 3); o += nv*12
        dn = np.frombuffer(b, '<f4', nv*3, o).reshape(nv, 3); o += nv*12
        frames.append((e, dp))
    fr = np.frombuffer(b, '<f4', 12, o).reshape(4, 3)
    return frames, fr
name, V, T, BI, BW = read_pmsh(pm)
frames, (origin, right, up, back) = read_pdef(pd, len(V))
def delta_at(e):
    # Unity's blend shape frames: linear from 0 to the first frame, then between frames.
    pts = [(0.0, np.zeros_like(V))] + frames
    for (e0, d0), (e1, d1) in zip(pts, pts[1:]):
        if e <= e1: a = (e - e0) / (e1 - e0); return d0 + (d1 - d0) * a
    return pts[-1][1]

light = np.array([0.35, 0.55, 0.76]); light /= np.linalg.norm(light)
def project(P, view):
    rel = P - origin
    if view == 'side':   # looking along -right: x = back (away from the wearer), y = up
        return np.stack([rel @ back, rel @ up, rel @ right], 1)
    yaw = np.radians(40); d = np.cos(yaw) * back - np.sin(yaw) * right   # from behind-left
    sx = np.cross(d, up); sx /= np.linalg.norm(sx)
    return np.stack([rel @ sx, rel @ up - 0.12 * (rel @ d), rel @ d], 1)
W = H = 360; pad = 14
cells = []
for view in ('side', 'back-left'):
    projs = [project(V + delta_at(e), view) for e in levels]
    allp = np.concatenate(projs)
    lo, hi = allp[:, :2].min(0), allp[:, :2].max(0); scale = (W - 2 * pad) / max(hi - lo)
    row = []
    for e, a in zip(levels, projs):
        img = Image.new('RGB', (W, H), (27, 29, 32)); dr = ImageDraw.Draw(img)
        nrm = np.cross(a[T[:, 1]] - a[T[:, 0]], a[T[:, 2]] - a[T[:, 0]])
        ln = np.linalg.norm(nrm, axis=1); ok = ln > 1e-12; nrm[ok] /= ln[ok, None]
        nrm[nrm[:, 2] < 0] *= -1
        shade = np.clip(nrm @ light, 0, 1) * 0.85 + 0.12
        order = np.argsort(a[T].mean(1)[:, 2])
        xy = (a[:, :2] - lo) * scale + pad; xy[:, 1] = H - xy[:, 1]
        for t in order:
            s_ = shade[t]
            dr.polygon([tuple(xy[i]) for i in T[t]], fill=(int(200 * s_), int(190 * s_), int(160 * s_)))
        label = 'full (vanilla)' if e == 0 else f'{int(round((1 - e) * 100))}% full'
        dr.text((8, 6), f'{label}  [{view}]', fill=(230, 230, 230))
        if view == 'side': dr.text((8, H - 16), '<- wearer', fill=(140, 140, 140))
        row.append(img)
    cells.append(row)
out_img = Image.new('RGB', (W * len(levels), H * 2 + 20), (27, 29, 32))
for r, row in enumerate(cells):
    for c, img in enumerate(row): out_img.paste(img, (c * W, 20 + r * H))
ImageDraw.Draw(out_img).text((8, 4), name, fill=(255, 255, 255))
out_img.save(out); print(out)
