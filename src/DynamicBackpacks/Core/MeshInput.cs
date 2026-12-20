using System;

namespace DynamicBackpacks.Core
{
    /// <summary>
    /// The parts of a worn pack mesh the deformer reads, in the mesh's own space. In game they come
    /// from the Unity mesh; offline, from a file exported out of the bundle by tools/export_mesh.py.
    /// </summary>
    public sealed class MeshInput
    {
        public string Name;
        public V3[] Positions;
        public V3[] Normals;
        /// <summary>Tangent xyz per vertex (w, the handedness, never changes so it is not needed).</summary>
        public V3[] Tangents;
        public int[] Triangles;
        /// <summary>Four bone indices per vertex.</summary>
        public int[] BoneIndices;
        /// <summary>Four bone weights per vertex, matching <see cref="BoneIndices"/>.</summary>
        public float[] BoneWeights;
        /// <summary>Bind poses, 16 floats each, row-major (m00 m01 m02 m03 m10 ...).</summary>
        public float[] Bindposes;
        /// <summary>
        /// The name of each bone the mesh is skinned to (only the last path part, e.g.
        /// "Base HumanBackpack"). In game these come from the live renderer's bones.
        /// </summary>
        public string[] BoneNames;

        /// <summary>First UV set, two floats per vertex; null if unknown. Used to line a dropped model up with its worn one.</summary>
        public float[] Uv;

        public int VertexCount => Positions.Length;

        /// <summary>The bind position of a bone in mesh space: the inverse bind pose applied to the origin.</summary>
        public V3 BindPosition(int bone)
        {
            var m = new float[16];
            Array.Copy(Bindposes, bone * 16, m, 0, 16);
            // Inverse of an affine matrix [A t; 0 1] is [A^-1, -A^-1 t].
            var a = new M3(new V3(m[0], m[4], m[8]), new V3(m[1], m[5], m[9]), new V3(m[2], m[6], m[10]));
            var t = new V3(m[3], m[7], m[11]);
            float det = a.Det;
            if (Math.Abs(det) < 1e-12f) return V3.Zero;
            // A^-1 rows are the cofactor columns divided by det.
            var c = a.Cofactor;
            var inv = new V3(V3.Dot(c.C0, t), V3.Dot(c.C1, t), V3.Dot(c.C2, t)) / det;
            return -inv;
        }

        /// <summary>Index of the first bone whose name ends with <paramref name="suffix"/>, or -1.</summary>
        public int FindBone(string suffix)
        {
            if (BoneNames == null) return -1;
            for (int i = 0; i < BoneNames.Length; i++)
                if (BoneNames[i] != null && BoneNames[i].EndsWith(suffix, StringComparison.Ordinal)) return i;
            return -1;
        }

        /// <summary>Per vertex, the weight it takes from the given bone (0 to 1).</summary>
        public float[] WeightOf(int bone)
        {
            int n = VertexCount;
            var result = new float[n];
            if (bone < 0) return result;
            for (int v = 0; v < n; v++)
                for (int k = 0; k < 4; k++)
                    if (BoneIndices[v * 4 + k] == bone) result[v] += BoneWeights[v * 4 + k];
            return result;
        }
    }
}
