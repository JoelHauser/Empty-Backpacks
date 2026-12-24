# Usage: python survey_readable.py <equipment folder>   which pack meshes ship without a CPU copy
import sys, os, glob
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import unity6, UnityPy
for f in sorted(glob.glob(os.path.join(sys.argv[1], 'backpack_*', '*.bundle'))):
    name = os.path.basename(f)
    try:
        yes, no = [], []
        for o in UnityPy.load(f).objects:
            if o.type.name != 'Mesh': continue
            t = o.read_typetree()
            (yes if t['m_IsReadable'] else no).append((t['m_Name'], t['m_VertexData']['m_VertexCount']))
        print(f'{name}: readable {len(yes)}, NOT readable {len(no)} {no[:3]}')
    except Exception as e: print(name, 'ERR', repr(e)[:160])
