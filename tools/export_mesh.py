# Usage: python -I export_mesh.py <bundle> <out dir> [lod0|all]
# Writes every worn pack mesh variant (Body/Armor/Vest/ArmorVest) of the bundle as <mesh>.pmsh,
# the raw Unity mesh data the deformer sees in game: positions, normals, tangents, triangles,
# 4 bone indices + weights per vertex, bind poses (row-major) and bone names (from the Skin's
# _bonePaths, since the bundle leaves the renderer's bones empty until the game binds them).
import sys, os, ast, struct
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # -I leaves it out
import unity6, UnityPy, numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler
bundle, out = sys.argv[1], sys.argv[2]; lods = sys.argv[3] if len(sys.argv) > 3 else 'lod0'
env = UnityPy.load(bundle); objs = {o.path_id: o for o in env.objects}
os.makedirs(out, exist_ok=True)
def write(m, bones):
    h = MeshHandler(m); h.process()
    V = np.array(h.m_Vertices, '<f4').reshape(-1, 3); n = len(V)
    N = np.array(h.m_Normals, '<f4').reshape(-1, 3)
    Tg = np.array(h.m_Tangents, '<f4').reshape(-1, 4) if h.m_Tangents else np.tile(np.array([1,0,0,1],'<f4'), (n,1))
    I = np.array(h.m_IndexBuffer, '<i4')
    BI = np.array(h.m_BoneIndices, '<i4').reshape(n, 4); BW = np.array(h.m_BoneWeights, '<f4').reshape(n, 4)
    BP = []
    for bp in m.m_BindPose:
        BP.append([getattr(bp, f'e{r}{c}') for r in range(4) for c in range(4)])
    BP = np.array(BP, '<f4')
    path = os.path.join(out, m.m_Name + '.pmsh')
    with open(path, 'wb') as f:
        name = m.m_Name.encode()
        f.write(b'PMSH'); f.write(struct.pack('<iiiii', len(name), n, len(I), len(BP), len(bones))); f.write(name)
        for a in (V, N, Tg, I, BI, BW, BP): f.write(np.ascontiguousarray(a).tobytes())
        for b in bones: e = b.encode(); f.write(struct.pack('<i', len(e))); f.write(e)
        UV = np.ascontiguousarray(np.array(h.m_UV0, '<f4').reshape(n, -1)[:, :2]) if h.m_UV0 else np.zeros((n, 2), '<f4')
        f.write(struct.pack('<i', 1)); f.write(UV.tobytes())
    print(path, n, len(I)//3, len(BP))
seen = set()
for o in env.objects:
    if o.type.name != 'MonoBehaviour': continue
    t = o.read_typetree()
    if '_bonePaths' not in t: continue
    paths = t['_bonePaths'] if isinstance(t['_bonePaths'], list) else ast.literal_eval(t['_bonePaths'])
    bones = [p.split('/')[-1] for p in paths]
    if t['_skinnedMeshRenderer']['m_PathID'] not in objs: continue
    smr = objs[t['_skinnedMeshRenderer']['m_PathID']].read()
    # The BackpackSkin on the same GameObject holds the four variants. Some renderers (Drawbridge) are empty until worn.
    variants = [smr.m_Mesh.path_id]
    for o2 in env.objects:
        if o2.type.name != 'MonoBehaviour': continue
        t2 = o2.read_typetree()
        if isinstance(t2.get('Data'), dict) and 'ArmorVest' in t2['Data'] and t2['Skin']['m_PathID'] == o.path_id:
            variants = [t2['Data'][k]['m_PathID'] for k in ('Body', 'Armor', 'Vest', 'ArmorVest')]
    variants = [v for v in variants if v in objs]
    if not variants or (lods == 'lod0' and 'lod0' not in objs[variants[0]].read().m_Name.lower()): continue
    for pid in variants:
        if pid in seen: continue
        seen.add(pid); write(objs[pid].read(), bones)
