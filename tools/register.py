# Prototype: find the rotation that lines a dropped mesh up with its worn bag (24 axis-aligned
# rotations, centroids matched, scored by mean nearest-point distance, then refined by ICP).
import sys, os, numpy as np, itertools, glob
sys.path.insert(0, os.path.dirname(__file__)); import pmsh
def rotations():
    out = []
    for perm in itertools.permutations(range(3)):
        for signs in itertools.product((1, -1), repeat=3):
            R = np.zeros((3, 3))
            for i in range(3): R[i, perm[i]] = signs[i]
            if np.linalg.det(R) > 0: out.append(R)
    return out
def nn(a, b):
    d = ((a[:, None, :] - b[None, :, :]) ** 2).sum(-1)
    return np.sqrt(d.min(1))
def register(worn_bag, drop):
    rng = np.random.default_rng(1)
    A = worn_bag[rng.choice(len(worn_bag), min(600, len(worn_bag)), replace=False)]
    B = drop[rng.choice(len(drop), min(600, len(drop)), replace=False)]
    ca, cb = A.mean(0), B.mean(0)
    scored = []
    for R in rotations():
        Bt = (B - cb) @ R.T + ca
        s = (nn(Bt, A).mean() + nn(A, Bt).mean()) / 2
        scored.append((s, R))
    scored.sort(key=lambda x: x[0])
    s0, R = scored[0]; t = ca - cb @ R.T
    for _ in range(15):  # ICP refine (Kabsch)
        Bt = B @ R.T + t
        d = ((Bt[:, None] - A[None]) ** 2).sum(-1); j = d.argmin(1)
        P, Q = B, A[j]; pc, qc = P.mean(0), Q.mean(0)
        U, S, Vt = np.linalg.svd((P - pc).T @ (Q - qc)); D = np.diag([1, 1, np.sign(np.linalg.det(Vt.T @ U.T))])
        R = Vt.T @ D @ U.T; t = qc - pc @ R.T
    Bt = B @ R.T + t; s = (nn(Bt, A).mean() + nn(A, Bt).mean()) / 2
    return R, t, s0, scored[1][0], s
pairs = [('BP_Piligrimm_Body_lod0', 'pmsh', 'item_equipment_backpack_pilgrim__BP_Piligrimm_Drop_lod0'),
         ('BP_CamelBak_Tri_Zip_Body_lod0', 'pmsh', 'item_equipment_backpack_trizip__BP_CamelBak_Tri_Zip_Drop_lod0'),
         ('BP_Oakley_Mechanism_Body_lod0', 'pmsh', 'item_equipment_backpack_mech__BP_Oakley_Mechanism_Drop_lod0'),
         ('BP_6SH118_Body_lod0', 'pmsh', 'item_equipment_backpack_6sh118__BP_6SH118_Drop_lod0'),
         ('BP_SSO_Body_lod0', 'pmsh', 'item_equipment_backpack_sso__BP_SSO_Drop_lod0'),
         ('BP_Baul_VKBO_Body_lod0', 'pmsh', 'item_equipment_backpack_vkbo__BP_Baul_VKBO_Drop_lod00'),
         ('Backpack_Arcteryx_LEAF_base', 'pmsh-cag', 'bag_arcteryx_assault_30l_mc__Backpack_Arcteryx_LEAF_LOOT'),
         ('F2Bergan_Body_lod0', 'pmsh-cag', 'backpack_f2_bergan__F2Bergan_LOOT')]
for worn, d, drop in pairs:
    w = pmsh.read(f'../.work/{d}/{worn}.pmsh'); g = pmsh.read(f'../.work/pmsh-drop/{drop}.pmsh')
    lo, r, u, b, F = pmsh.frame(w)
    flex = pmsh.weight_of(w, 'HumanBackpack')
    bag = w['V'][flex > 0.5] if (flex > 0.5).sum() > 50 else w['V'][F[:, 2] > 0.04]
    R, t, best, second, final = register(bag, g['V'])
    print(f'{worn:32s} best {best*100:5.1f} cm  2nd {second*100:5.1f} cm  after ICP {final*100:5.1f} cm  det {np.linalg.det(R):+.0f}  R~{np.round(R).astype(int).tolist()}')

print('--- top candidates: where the worn frame axes land (drop mesh axes) ---')
def top(worn_bag, drop, k=4):
    rng = np.random.default_rng(1)
    A = worn_bag[rng.choice(len(worn_bag), min(600, len(worn_bag)), replace=False)]
    B = drop[rng.choice(len(drop), min(600, len(drop)), replace=False)]
    ca, cb = A.mean(0), B.mean(0); res = []
    for R in rotations():
        Bt = (B - cb) @ R.T + ca; res.append(((nn(Bt, A).mean() + nn(A, Bt).mean()) / 2, R))
    res.sort(key=lambda x: x[0]); return res[:k]
names = 'xyz'
def axis(v): i = int(np.argmax(np.abs(v))); return ('+' if v[i] > 0 else '-') + names[i]
for worn, d, drop in pairs:
    w = pmsh.read(f'../.work/{d}/{worn}.pmsh'); g = pmsh.read(f'../.work/pmsh-drop/{drop}.pmsh')
    lo, r, u, b, F = pmsh.frame(w); flex = pmsh.weight_of(w, 'HumanBackpack')
    bag = w['V'][flex > 0.5] if (flex > 0.5).sum() > 50 else w['V'][F[:, 2] > 0.04]
    ext = np.ptp(g['V'], 0)
    s = []
    for sc, R in top(bag, g['V']):
        # drop->worn is R; worn axis a in drop space = R.T @ a
        s.append(f'{sc*100:4.1f}cm up{axis(R.T @ u)} back{axis(R.T @ b)}')
    print(f'{worn[:26]:26s} drop extent {np.round(ext,2)} | ' + ' | '.join(s))
