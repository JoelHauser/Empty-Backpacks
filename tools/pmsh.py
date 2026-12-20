# Shared reader for .pmsh files (tools/export_mesh.py) plus the pack frame, as Core/PackFrame does it.
import struct, numpy as np
def read(p):
    b = open(p, 'rb').read(); o = 4
    nl, n, ni, nb, nn = struct.unpack_from('<iiiii', b, o); o += 20
    name = b[o:o+nl].decode(); o += nl
    def arr(cnt, dt, shape):
        nonlocal o; a = np.frombuffer(b, dt, cnt, o).reshape(shape); o += a.nbytes; return a
    V = arr(n*3, '<f4', (n, 3)); N = arr(n*3, '<f4', (n, 3)); Tg = arr(n*4, '<f4', (n, 4))
    T = arr(ni, '<i4', (-1, 3)); BI = arr(n*4, '<i4', (n, 4)); BW = arr(n*4, '<f4', (n, 4))
    BP = arr(nb*16, '<f4', (nb, 4, 4))
    names = []
    for _ in range(nn):
        l = struct.unpack_from('<i', b, o)[0]; o += 4; names.append(b[o:o+l].decode()); o += l
    UV = None
    if o + 4 <= len(b) and struct.unpack_from('<i', b, o)[0] == 1:
        o += 4; UV = arr(n*2, '<f4', (n, 2))
    return dict(name=name, V=V, N=N, T=T, BI=BI, BW=BW, BP=BP, bones=names, UV=UV)
def bind_pos(m, suffix):
    for i, nm in enumerate(m['bones']):
        if nm.endswith(suffix): return np.linalg.inv(m['BP'][i])[:3, 3]
    return None
def frame(m):
    spine = [s for s in ('HumanPelvis','HumanSpine1','HumanSpine2','HumanSpine3','HumanRibcage','HumanNeck') if bind_pos(m, s) is not None]
    lo, hi = bind_pos(m, spine[0]), bind_pos(m, spine[-1])
    up = (hi - lo) / np.linalg.norm(hi - lo)
    across = bind_pos(m, 'HumanRCollarbone') - bind_pos(m, 'HumanLCollarbone'); across -= up * across.dot(up); across /= np.linalg.norm(across)
    back = np.cross(across, up); c = m['V'].mean(0) - lo
    if back.dot(c) < 0: back = -back
    right = np.cross(up, back)
    rel = m['V'] - lo
    return lo, right, up, back, np.stack([rel @ right, rel @ up, rel @ back], 1)
def weight_of(m, suffix):
    idx = [i for i, nm in enumerate(m['bones']) if nm.endswith(suffix)]
    if not idx: return np.zeros(len(m['V']))
    return (m['BW'] * (m['BI'] == idx[0])).sum(1)
