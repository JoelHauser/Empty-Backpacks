using System;

namespace DynamicBackpacks.Core
{
    /// <summary>
    /// A minimal 3D vector. The core has no Unity dependency so it can run, and be tested, outside
    /// the game on mesh data exported from the bundles.
    /// </summary>
    public struct V3
    {
        public float X, Y, Z;

        public V3(float x, float y, float z) { X = x; Y = y; Z = z; }

        public static readonly V3 Zero = new V3(0f, 0f, 0f);

        public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V3 operator -(V3 a) => new V3(-a.X, -a.Y, -a.Z);
        public static V3 operator *(V3 a, float s) => new V3(a.X * s, a.Y * s, a.Z * s);
        public static V3 operator *(float s, V3 a) => new V3(a.X * s, a.Y * s, a.Z * s);
        public static V3 operator /(V3 a, float s) => new V3(a.X / s, a.Y / s, a.Z / s);

        public static float Dot(V3 a, V3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static V3 Cross(V3 a, V3 b) =>
            new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public float Length => (float)Math.Sqrt(X * X + Y * Y + Z * Z);

        public float SqrLength => X * X + Y * Y + Z * Z;

        public V3 Normalized
        {
            get
            {
                float l = Length;
                return l > 1e-12f ? this / l : Zero;
            }
        }

        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
    }

    /// <summary>A 3x3 matrix stored as three columns, enough for Jacobians and rotations.</summary>
    public struct M3
    {
        public V3 C0, C1, C2;

        public M3(V3 c0, V3 c1, V3 c2) { C0 = c0; C1 = c1; C2 = c2; }

        public static readonly M3 Identity = new M3(new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1));

        public V3 Mul(V3 v) => C0 * v.X + C1 * v.Y + C2 * v.Z;

        public float Det => V3.Dot(C0, V3.Cross(C1, C2));

        /// <summary>
        /// The cofactor matrix (det * inverse-transpose): it carries normals through a deformation
        /// without dividing by the determinant, and keeps their side when det is positive.
        /// </summary>
        public M3 Cofactor => new M3(V3.Cross(C1, C2), V3.Cross(C2, C0), V3.Cross(C0, C1));

        /// <summary>Transforms a normal by this deformation: cofactor columns are the rows of det * M^-T.</summary>
        public V3 MulNormal(V3 n)
        {
            var c = Cofactor;
            return c.C0 * n.X + c.C1 * n.Y + c.C2 * n.Z;
        }
    }
}
