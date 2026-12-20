# Usage: python -I export_drop.py <bundle> <out dir>
# Writes the dropped (loot) render meshes of a pack bundle as .pmsh with no bones, named
# <bundle>__<mesh>.pmsh, plus "SHADOW" in the name for shadow-only renderers.
import sys, os, struct, UnityPy, numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler
bundle, out = sys.argv[1], sys.argv[2]; os.makedirs(out, exist_ok=True)
env = UnityPy.load(bundle); objs = {o.path_id: o for o in env.objects}
tag = os.path.basename(bundle).replace('.bundle', '')
for o in env.objects:
    if o.type.name != 'MeshFilter': continue
    mf = o.read(); go = mf.m_GameObject.read()
    if not mf.m_Mesh.path_id or 'collider' in go.m_Name.lower(): continue
    m = mf.m_Mesh.read(); h = MeshHandler(m); h.process()
    V = np.array(h.m_Vertices, '<f4').reshape(-1, 3); n = len(V)
    N = np.ascontiguousarray(np.array(h.m_Normals, '<f4').reshape(n, -1)[:, :3]) if h.m_Normals else np.zeros((n, 3), '<f4')
    Tg = np.array(h.m_Tangents, '<f4').reshape(-1, 4) if h.m_Tangents else np.tile(np.array([1, 0, 0, 1], '<f4'), (n, 1))
    I = np.array(h.m_IndexBuffer, '<i4')
    BI = np.zeros((n, 4), '<i4'); BW = np.zeros((n, 4), '<f4')
    name = (tag + '__' + m.m_Name).encode()
    with open(os.path.join(out, tag + '__' + m.m_Name + '.pmsh'), 'wb') as f:
        f.write(b'PMSH'); f.write(struct.pack('<iiiii', len(name), n, len(I), 0, 0)); f.write(name)
        for a in (V, N, Tg, I, BI, BW): f.write(np.ascontiguousarray(a).tobytes())
        UV = np.ascontiguousarray(np.array(h.m_UV0, '<f4').reshape(n, -1)[:, :2]) if h.m_UV0 else np.zeros((n, 2), '<f4')
        f.write(struct.pack('<i', 1)); f.write(UV.tobytes())
    print(tag, m.m_Name, n)
