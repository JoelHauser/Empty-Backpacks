# Usage: python -I inspect_bundle_packs.py <bundle>...
# For modded pack bundles: every worn skin (BackpackSkin variants or plain Skin), its mesh
# readability, vertex count, bone names and share on the Backpack bone.
import sys, os, ast, UnityPy, numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler
for path in sys.argv[1:]:
    env = UnityPy.load(path); objs = {o.path_id: o for o in env.objects}
    print('==', os.path.basename(path))
    for o in env.objects:
        if o.type.name != 'MonoBehaviour': continue
        try: t = o.read_typetree()
        except Exception as e: continue
        if '_bonePaths' not in t: continue
        paths = t['_bonePaths'] if isinstance(t['_bonePaths'], list) else ast.literal_eval(t['_bonePaths'])
        bones = [p.split('/')[-1].replace('Base Human', '') for p in paths]
        smr = objs[t['_skinnedMeshRenderer']['m_PathID']].read(); m = smr.m_Mesh.read()
        line = f'  {m.m_Name}: readable={m.m_IsReadable} bones={bones}'
        try:
            h = MeshHandler(m); h.process()
            W = np.array(h.m_BoneWeights).reshape(-1, 4); I = np.array(h.m_BoneIndices).reshape(-1, 4)
            dom = I[np.arange(len(I)), W.argmax(1)]
            bi = bones.index('Backpack') if 'Backpack' in bones else -1
            line += f' v={len(W)} bag={np.mean(dom == bi):.2f}'
        except Exception as e:
            line += f' (no CPU data: {str(e)[:60]})'
        print(line)
    for o in env.objects:
        if o.type.name != 'MonoBehaviour': continue
        try: t = o.read_typetree()
        except Exception: continue
        if isinstance(t.get('Data'), dict) and 'ArmorVest' in t['Data']:
            print('   BackpackSkin variants:', {k: objs[v['m_PathID']].read().m_Name if v['m_PathID'] in objs else '-' for k, v in t['Data'].items()})
