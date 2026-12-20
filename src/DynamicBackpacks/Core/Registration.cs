using System;
using System.Collections.Generic;

namespace DynamicBackpacks.Core
{
    /// <summary>
    /// Lines a pack's dropped (loot) model up with its worn model. Both are textured from the same
    /// texture, so a spot on the bag has the same UV in both: matching UVs gives point pairs, and a
    /// trimmed best fit over them gives the rigid motion (dropped models are posed differently in
    /// places, straps above all, so the worst-fitting pairs are dropped each round).
    /// <para>
    /// Shape alone is not enough: tried first, it could not tell a pack's back from its front on
    /// half the packs (dropped models are modelled stuffed and boxy).
    /// </para>
    /// </summary>
    public static class Registration
    {
        /// <summary>UV cells per unit: pairs must match to about a texel of a 2K texture.</summary>
        private const float Grid = 2048f;

        /// <summary>Fewer pairs than this and the fit is not trusted.</summary>
        public const int MinPairs = 50;

        /// <summary>
        /// worn ≈ R * dropped + T. False when the UVs do not line up (different texture layouts).
        /// </summary>
        public static bool TryByUv(MeshInput worn, MeshInput dropped, out M3 r, out V3 t, out int pairs, out float error)
        {
            r = M3.Identity;
            t = V3.Zero;
            pairs = 0;
            error = float.MaxValue;
            if (worn.Uv == null || dropped.Uv == null) return false;

            var table = new Dictionary<long, int>(worn.VertexCount);
            for (int i = 0; i < worn.VertexCount; i++)
            {
                long k = Key(worn.Uv[i * 2], worn.Uv[i * 2 + 1]);
                if (!table.ContainsKey(k)) table[k] = i;
            }
            var p = new List<V3>();
            var q = new List<V3>();
            for (int j = 0; j < dropped.VertexCount; j++)
                if (table.TryGetValue(Key(dropped.Uv[j * 2], dropped.Uv[j * 2 + 1]), out int i))
                {
                    p.Add(dropped.Positions[j]);
                    q.Add(worn.Positions[i]);
                }
            pairs = p.Count;
            if (pairs < MinPairs) return false;

            var keep = new bool[pairs];
            for (int i = 0; i < pairs; i++) keep[i] = true;
            var err = new float[pairs];
            for (int round = 0; round < 6; round++)
            {
                Fit(p, q, keep, out r, out t);
                for (int i = 0; i < pairs; i++) err[i] = (r.Mul(p[i]) + t - q[i]).Length;
                var sorted = (float[])err.Clone();
                Array.Sort(sorted);
                float cut = sorted[(int)(pairs * 0.7f)];
                for (int i = 0; i < pairs; i++) keep[i] = err[i] <= cut;
                error = sorted[pairs / 2];
            }
            return true;
        }

        private static void Fit(List<V3> p, List<V3> q, bool[] keep, out M3 r, out V3 t)
        {
            var ps = new List<V3>();
            var qs = new List<V3>();
            V3 pc = V3.Zero, qc = V3.Zero;
            for (int i = 0; i < p.Count; i++)
            {
                if (!keep[i]) continue;
                ps.Add(p[i]);
                qs.Add(q[i]);
                pc += p[i];
                qc += q[i];
            }
            pc /= ps.Count;
            qc /= qs.Count;
            r = RigidFit.Rotation(ps.ToArray(), qs.ToArray(), pc, qc);
            t = qc - r.Mul(pc);
        }

        private static long Key(float u, float v) =>
            ((long)Math.Round(u * Grid) & 0xFFFFFFF) << 28 | ((long)Math.Round(v * Grid) & 0xFFFFFFF);
    }
}
