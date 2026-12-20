# Usage: python -I inspect_packs.py <equipment dir> [name filter...]
# Prints, per backpack bundle: every renderer, its mesh (vertices, sub-meshes, blend shapes,
# readable), the bones it is skinned to with their share of the vertex weight, and materials.
import sys, os, UnityPy
from collections import defaultdict
base = sys.argv[1]; filt = sys.argv[2:]
for d in sorted(os.listdir(base)):
    if not d.startswith('backpack_') or (filt and not any(f in d for f in filt)): continue
    for b in sorted(os.listdir(os.path.join(base, d))):
        env = UnityPy.load(os.path.join(base, d, b))
        print(f'=== {b}')
        for obj in env.objects:
            t = obj.type.name
            if t not in ('SkinnedMeshRenderer', 'MeshRenderer', 'MeshFilter'): continue
            r = obj.read()
            go = r.m_GameObject.read()
            if t == 'MeshFilter':
                m = r.m_Mesh.read() if r.m_Mesh.path_id else None
                if m: print(f'  [MeshFilter] go={go.m_Name} mesh={m.m_Name} v={m.m_VertexData.m_VertexCount} sub={len(m.m_SubMeshes)} bs={len(m.m_Shapes.shapes) if m.m_Shapes else 0} readable={m.m_IsReadable}')
                continue
            mats = []
            for mp in r.m_Materials:
                try:
                    mm = mp.read(); sh = mm.m_Shader.read() if mm.m_Shader.path_id else None
                    mats.append(f'{mm.m_Name}<{sh.m_ParsedForm.m_Name if sh and hasattr(sh,"m_ParsedForm") else "?"}>')
                except Exception as e: mats.append("?")
            if t == 'MeshRenderer':
                print(f'  [MeshRenderer] go={go.m_Name} mats={mats}'); continue
            m = r.m_Mesh.read()
            bones = []
            for bp in r.m_Bones:
                try: bones.append(bp.read().m_GameObject.read().m_Name)
                except Exception: bones.append('<external>')
            share = defaultdict(float)
            try:
                for w in m.m_Skin:
                    for i in range(4): share[w.boneIndex[i]] += w.weight[i]
            except Exception as e: pass
            tot = sum(share.values()) or 1
            top = sorted(share.items(), key=lambda kv: -kv[1])[:6]
            nbs = len(m.m_Shapes.shapes) if m.m_Shapes else 0
            print(f'  [SMR] go={go.m_Name} mesh={m.m_Name} v={m.m_VertexData.m_VertexCount} sub={len(m.m_SubMeshes)} blendshapes={nbs} readable={m.m_IsReadable} bones={len(bones)} skin={len(m.m_Skin) if m.m_Skin else 0}')
            print('     weight: ' + ', '.join(f'{bones[i] if i < len(bones) else i}={v/tot:.0%}' for i, v in top))
            print(f'     mats={mats}')
