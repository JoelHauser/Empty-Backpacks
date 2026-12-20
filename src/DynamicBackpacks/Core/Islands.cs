using System;
using System.Collections.Generic;

namespace DynamicBackpacks.Core
{
    /// <summary>
    /// Splits a mesh into its separately modelled parts. Vertices at the same position are joined
    /// first, because a UV or normal seam splits one surface point into several vertices.
    /// </summary>
    public static class Islands
    {
        /// <summary>Positions closer than this are the same point, in metres.</summary>
        private const float Weld = 0.0002f;

        /// <summary>Island id per vertex, numbered 0..count-1.</summary>
        public static int[] Find(V3[] positions, int[] triangles, out int count)
        {
            int n = positions.Length;
            var parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;

            var cells = new Dictionary<long, int>(n);
            for (int v = 0; v < n; v++)
            {
                long key = Key(positions[v]);
                if (cells.TryGetValue(key, out int other)) Union(parent, v, other);
                else cells[key] = v;
            }
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Union(parent, triangles[t], triangles[t + 1]);
                Union(parent, triangles[t], triangles[t + 2]);
            }

            var ids = new int[n];
            var map = new Dictionary<int, int>();
            for (int v = 0; v < n; v++)
            {
                int root = Root(parent, v);
                if (!map.TryGetValue(root, out int id))
                {
                    id = map.Count;
                    map[root] = id;
                }
                ids[v] = id;
            }
            count = map.Count;
            return ids;
        }

        private static long Key(V3 p)
        {
            long x = (long)Math.Round(p.X / Weld) & 0x1FFFFF;
            long y = (long)Math.Round(p.Y / Weld) & 0x1FFFFF;
            long z = (long)Math.Round(p.Z / Weld) & 0x1FFFFF;
            return (x << 42) | (y << 21) | z;
        }

        private static int Root(int[] parent, int v)
        {
            while (parent[v] != v)
            {
                parent[v] = parent[parent[v]];
                v = parent[v];
            }
            return v;
        }

        private static void Union(int[] parent, int a, int b)
        {
            int ra = Root(parent, a), rb = Root(parent, b);
            if (ra != rb) parent[ra] = rb;
        }
    }

    /// <summary>
    /// The rotation that best maps one point set onto another (Horn's quaternion method), so a
    /// buckle can follow the bag's surface without being squashed.
    /// </summary>
    public static class RigidFit
    {
        /// <summary>
        /// Best rotation R (about the centroids) with R(p - pc) ≈ q - qc, for each i.
        /// </summary>
        public static M3 Rotation(V3[] p, V3[] q, V3 pc, V3 qc)
        {
            // Cross-covariance S = sum (p - pc)(q - qc)^T.
            double sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0;
            for (int i = 0; i < p.Length; i++)
            {
                var a = p[i] - pc;
                var b = q[i] - qc;
                sxx += a.X * b.X; sxy += a.X * b.Y; sxz += a.X * b.Z;
                syx += a.Y * b.X; syy += a.Y * b.Y; syz += a.Y * b.Z;
                szx += a.Z * b.X; szy += a.Z * b.Y; szz += a.Z * b.Z;
            }
            // Horn's symmetric 4x4 matrix; its largest eigenvector is the rotation quaternion.
            var n = new double[4, 4]
            {
                { sxx + syy + szz, syz - szy,        szx - sxz,        sxy - syx },
                { syz - szy,       sxx - syy - szz,  sxy + syx,        szx + sxz },
                { szx - sxz,       sxy + syx,       -sxx + syy - szz,  syz + szy },
                { sxy - syx,       szx + sxz,        syz + szy,       -sxx - syy + szz },
            };
            // Power iteration on N + shift*I (shift makes every eigenvalue positive).
            double shift = 0;
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++) shift += Math.Abs(n[r, c]);
            if (shift < 1e-18) return M3.Identity;
            var x = new double[] { 1, 0, 0, 0 };
            var y = new double[4];
            for (int it = 0; it < 64; it++)
            {
                for (int r = 0; r < 4; r++)
                {
                    double s = shift * x[r];
                    for (int c = 0; c < 4; c++) s += n[r, c] * x[c];
                    y[r] = s;
                }
                double len = Math.Sqrt(y[0] * y[0] + y[1] * y[1] + y[2] * y[2] + y[3] * y[3]);
                if (len < 1e-30) return M3.Identity;
                for (int r = 0; r < 4; r++) x[r] = y[r] / len;
            }
            float w = (float)x[0], qx = (float)x[1], qy = (float)x[2], qz = (float)x[3];
            // Quaternion to rotation matrix, columns.
            return new M3(
                new V3(1 - 2 * (qy * qy + qz * qz), 2 * (qx * qy + w * qz), 2 * (qx * qz - w * qy)),
                new V3(2 * (qx * qy - w * qz), 1 - 2 * (qx * qx + qz * qz), 2 * (qy * qz + w * qx)),
                new V3(2 * (qx * qz + w * qy), 2 * (qy * qz - w * qx), 1 - 2 * (qx * qx + qy * qy)));
        }
    }
}
