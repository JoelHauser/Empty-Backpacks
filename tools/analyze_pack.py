# Usage: python -I analyze_pack.py <bundle> [outdir]
# For the worn LOD0 skin: bone paths, variant meshes, and per-bone vertex regions. With outdir,
# writes <mesh>.npz (vertices, normals, triangles, weights, indices, bone names) for prototyping.
import sys, os, ast, UnityPy, numpy as np
from collections import Counter
from UnityPy.helpers.MeshHelper import MeshHandler
env = UnityPy.load(sys.argv[1]); out = sys.argv[2] if len(sys.argv) > 2 else None
objs = {o.path_id: o for o in env.objects}
def mesh_arrays(m):
    h = MeshHandler(m); h.process()
    V = np.array(h.m_Vertices, dtype=np.float32).reshape(-1, 3)
    N = np.array(h.m_Normals, dtype=np.float32).reshape(-1, 3) if h.m_Normals else None
    T = np.array(h.m_IndexBuffer, dtype=np.int32).reshape(-1, 3)
    W = np.array(h.m_BoneWeights, dtype=np.float32) if h.m_BoneWeights else None
    I = np.array(h.m_BoneIndices, dtype=np.int32) if h.m_BoneIndices else None
    return V, N, T, W, I
for o in env.objects:
    if o.type.name != 'MonoBehaviour': continue
    t = o.read_typetree()
    if '_bonePaths' not in t: continue
    smr = objs[t['_skinnedMeshRenderer']['m_PathID']].read()
    paths = t['_bonePaths'] if isinstance(t['_bonePaths'], list) else ast.literal_eval(t['_bonePaths'])
    bones = [p.split('/')[-1].replace('Base Human', '') for p in paths]
    m = smr.m_Mesh.read()
    print(f'== {m.m_Name}  root={t["_rootBonePath"].split("/")[-1]}  bones={bones}')
    V, N, T, W, I = mesh_arrays(m)
    print(f'   v={len(V)} tris={len(T)} bounds min={V.min(0).round(3)} max={V.max(0).round(3)}')
    dom = I[np.arange(len(I)), W.argmax(1)]
    for bi, b in enumerate(bones):
        sel = dom == bi
        if sel.any(): print(f'   {b:12s} {sel.sum():5d}  min={V[sel].min(0).round(3)} max={V[sel].max(0).round(3)}')
    if out:
        os.makedirs(out, exist_ok=True)
        np.savez(os.path.join(out, m.m_Name + '.npz'), V=V, N=N, T=T, W=W, I=I, bones=np.array(bones))
# variant meshes
for o in env.objects:
    if o.type.name != 'MonoBehaviour': continue
    t = o.read_typetree()
    if 'Data' in t and isinstance(t['Data'], dict) and 'ArmorVest' in t['Data']:
        names = {k: objs[v['m_PathID']].read().m_Name for k, v in t['Data'].items() if v['m_PathID'] in objs}
        print('   variants:', names)
