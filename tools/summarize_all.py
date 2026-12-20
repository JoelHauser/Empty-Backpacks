# Usage: python -I summarize_all.py <equipment dir> <out csv>
# One line per worn LOD0 pack mesh: vertices, share skinned mainly to the Backpack bone,
# bag depth (mesh +Y, away from the wearer), height, and whether a Backpack bone exists at all.
import sys, os, ast, csv, UnityPy, numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler
base, outcsv = sys.argv[1], sys.argv[2]
rows = []
for d in sorted(os.listdir(base)):
    if not d.startswith('backpack_'): continue
    for b in sorted(os.listdir(os.path.join(base, d))):
        try:
            env = UnityPy.load(os.path.join(base, d, b)); objs = {o.path_id: o for o in env.objects}
            for o in env.objects:
                if o.type.name != 'MonoBehaviour': continue
                t = o.read_typetree()
                if '_bonePaths' not in t: continue
                smr = objs[t['_skinnedMeshRenderer']['m_PathID']].read(); m = smr.m_Mesh.read()
                if 'lod0' not in m.m_Name.lower(): continue
                paths = t['_bonePaths'] if isinstance(t['_bonePaths'], list) else ast.literal_eval(t['_bonePaths'])
                bones = [p.split('/')[-1].replace('Base Human', '') for p in paths]
                h = MeshHandler(m); h.process()
                V = np.array(h.m_Vertices, np.float32).reshape(-1, 3); W = np.array(h.m_BoneWeights); I = np.array(h.m_BoneIndices)
                dom = I[np.arange(len(I)), W.argmax(1)]
                bi = bones.index('Backpack') if 'Backpack' in bones else -1
                sel = dom == bi
                bag = V[sel] if sel.any() else V
                rows.append(dict(bundle=b.replace('item_equipment_backpack_', '').replace('.bundle', ''), mesh=m.m_Name, verts=len(V),
                    bagShare=round(sel.mean(), 2), depthMin=round(float(bag[:,1].min()),3), depthMax=round(float(bag[:,1].max()),3),
                    zMin=round(float(bag[:,2].min()),3), zMax=round(float(bag[:,2].max()),3), width=round(float(np.ptp(bag[:,0])),3),
                    readable=m.m_IsReadable, bones=' '.join(bones)))
                print(rows[-1]['bundle'], rows[-1]['verts'], rows[-1]['bagShare'], rows[-1]['depthMin'], rows[-1]['depthMax'], flush=True)
        except Exception as e:
            print('FAIL', b, e, flush=True)
with open(outcsv, 'w', newline='') as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0].keys())); w.writeheader(); w.writerows(rows)
