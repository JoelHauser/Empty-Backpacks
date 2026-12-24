# Usage: python check_reader.py <bundle folder> <harness --bundles output>
# Compares every number the plugin's bundle reader got with an independent decode (UnityPy's type
# trees and block unpacking, numpy for the vertex layout). Exit code = meshes that differ.
import sys, os, glob, struct
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import unity6, UnityPy, numpy as np
from UnityPy.helpers import ResourceReader
F = {0: ('<f4', 1), 1: ('<f2', 1), 2: ('u1', 255), 10: ('<u4', 1)}
def expected(o):
    t = o.read_typetree(); V = t['m_VertexData']; n = V['m_VertexCount']; S = t['m_StreamData']
    if S['size']:
        r = ResourceReader.get_resource_data(S['path'], o.assets_file, S['offset'], S['size'])
    else: r = bytes(V['m_DataSize'])
    ch = V['m_Channels']; stride = {}
    for c in ch:
        if c['dimension'] & 15: stride[c['stream']] = max(stride.get(c['stream'], 0), c['offset'] + np.dtype(F[c['format']][0]).itemsize * (c['dimension'] & 15))
    start, at = {}, 0
    for s in sorted(stride): at = (at + 15) & ~15; start[s] = at; at += stride[s] * n
    def get(i, width):
        c = ch[i]; d = c['dimension'] & 15
        if not d: return np.zeros(0)
        ty, div = F[c['format']]
        a = np.ndarray((n, d), ty, r, start[c['stream']] + c['offset'], (stride[c['stream']], np.dtype(ty).itemsize)).astype('f8') / div
        return a[:, :width]
    tan = get(2, 4); w = get(12, 4); poses = np.array([[b[f'e{i}{j}'] for i in range(4) for j in range(4)] for b in t['m_BindPose']])
    idx = np.frombuffer(bytes(t['m_IndexBuffer']), '<u2' if t['m_IndexFormat'] == 0 else '<u4')
    size = 2 if t['m_IndexFormat'] == 0 else 4
    tri = [idx[s['firstByte'] // size: s['firstByte'] // size + s['indexCount']] for s in t['m_SubMeshes']]
    return t['m_Name'], n, [get(0, 3), get(1, 3), tan[:, :3] if tan.size else tan, tan[:, 3] if tan.size else tan, get(3, 4), get(4, 2), get(5, 2),
        w, get(13, 4) if w.size else w, poses, np.array([len(x) for x in tri]), np.concatenate(tri)]
bad = total = 0
for f in sorted(glob.glob(os.path.join(sys.argv[1], '**', '*.bundle'), recursive=True)):
    b = open(os.path.join(sys.argv[2], os.path.basename(f) + '.meshes'), 'rb').read(); p = 0
    def i32():
        global p; v = struct.unpack_from('<i', b, p)[0]; p += 4; return v
    want = [expected(o) for o in UnityPy.load(f).objects if o.type.name == 'Mesh']
    if i32() != len(want): print('COUNT', f); bad += 1; continue
    for name, n, arrays in want:
        total += 1; l = i32(); got = b[p:p + l].decode(); p += l; wrong = []
        if got != name or i32() != n: print('ORDER', f, got, name); bad += 1; break
        for k, a in enumerate(arrays):
            c = i32(); g = np.frombuffer(b, '<i4' if k in (8, 10, 11) else '<f4', c, p); p += 4 * c; a = np.asarray(a, 'f8').ravel()
            if len(g) != len(a) or (len(a) and np.abs(g - a).max() > 1e-6 * max(1, np.abs(a).max())): wrong.append(k)
        if wrong: print('DIFFERS', os.path.basename(f), name, wrong); bad += 1
print(total, 'meshes compared,', bad, 'differ')
sys.exit(min(bad, 100))
