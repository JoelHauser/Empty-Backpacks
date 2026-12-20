# Prototype: line a dropped mesh up with its worn mesh by matching texture (UV) coordinates.
import sys, UnityPy, numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler
def meshes(path):
    env = UnityPy.load(path); out = {}
    for o in env.objects:
        if o.type.name == 'Mesh':
            m = o.read(); h = MeshHandler(m); h.process()
            V = np.array(h.m_Vertices, 'f4').reshape(-1, 3); n = len(V)
            uv = np.array(h.m_UV0, 'f4').reshape(n, -1)[:, :2] if h.m_UV0 else None
            out[m.m_Name] = (V, uv)
    return out
def fit(P, Q):
    pc, qc = P.mean(0), Q.mean(0); U, S, Vt = np.linalg.svd((P - pc).T @ (Q - qc))
    D = np.diag([1, 1, np.sign(np.linalg.det(Vt.T @ U.T))]); R = Vt.T @ D @ U.T; return R, qc - pc @ R.T
def match(worn, drop):
    (Vw, Uw), (Vd, Ud) = worn, drop
    # UV grid hash of worn vertices
    key = lambda uv: np.round(uv * 2048).astype(np.int64)
    kw = key(Uw); table = {}
    for i, k in enumerate(map(tuple, kw)): table.setdefault(k, []).append(i)
    pairs = [(j, table[k][0]) for j, k in enumerate(map(tuple, key(Ud))) if k in table]
    if len(pairs) < 20: return None
    J = np.array([p[0] for p in pairs]); I = np.array([p[1] for p in pairs])
    P, Q = Vd[J], Vw[I]
    keep = np.ones(len(P), bool)
    for _ in range(6):   # trimmed fit: drop the worst 30% (re-posed straps)
        R, t = fit(P[keep], Q[keep]); err = np.linalg.norm(P @ R.T + t - Q, axis=1)
        keep = err <= np.percentile(err, 70)
    return R, t, len(pairs), np.median(err[keep]), np.percentile(err, 50)
B = 'H:/SPT4.1.X/EscapeFromTarkov_Data/StreamingAssets/Windows/assets/content/items/equipment/'
C = 'H:/SPT4.1.X/SPT_Runtime/user/mods/WTT-CAG/bundles/Bodywear/backpacks/'
cases = [(B+'backpack_pilgrim/item_equipment_backpack_pilgrim.bundle', 'BP_Piligrimm_Body_lod0', 'BP_Piligrimm_Drop_lod0'),
         (B+'backpack_trizip/item_equipment_backpack_trizip.bundle', 'BP_CamelBak_Tri_Zip_Body_lod0', 'BP_CamelBak_Tri_Zip_Drop_lod0'),
         (B+'backpack_mech/item_equipment_backpack_mech.bundle', 'BP_Oakley_Mechanism_Body_lod0', 'BP_Oakley_Mechanism_Drop_lod0'),
         (B+'backpack_6sh118/item_equipment_backpack_6sh118.bundle', 'BP_6SH118_Body_lod0', 'BP_6SH118_Drop_lod0'),
         (B+'backpack_sso/item_equipment_backpack_sso.bundle', 'BP_SSO_Body_lod0', 'BP_SSO_Drop_lod0'),
         (B+'backpack_vkbo/item_equipment_backpack_vkbo.bundle', 'BP_Baul_VKBO_Body_lod0', 'BP_Baul_VKBO_Drop_lod00'),
         (C+'arcteryx_leaf30/bag_arcteryx_assault_30l_mc.bundle', 'Backpack_Arcteryx_LEAF_base', 'Backpack_Arcteryx_LEAF_LOOT'),
         (C+'Bergan/backpack_f2_bergan.bundle', 'F2Bergan_Body_lod0', 'F2Bergan_LOOT')]
for path, w, d in cases:
    ms = meshes(path); r = match(ms[w], ms[d])
    if r is None: print(f'{w:30s} too few UV matches'); continue
    R, t, n, med, raw = r
    print(f'{w:30s} {n:5d} UV pairs, fit error median {med*1000:5.1f} mm (all {raw*1000:5.1f} mm)  R~{np.round(R,2).tolist()}')
