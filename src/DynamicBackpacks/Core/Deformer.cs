using System;
using System.Collections.Generic;

namespace DynamicBackpacks.Core
{
    /// <summary>One blend shape frame: how far each vertex, normal and tangent moves at that emptiness.</summary>
    public sealed class ShapeFrame
    {
        /// <summary>Blend shape name suffix for variation shapes; null for the empty shape's frames.</summary>
        public string Name;
        /// <summary>Emptiness this frame shows, 0 (full, vanilla) to 1 (empty). Variation frames: 1.</summary>
        public float Emptiness;
        public V3[] DeltaPositions;
        public V3[] DeltaNormals;
        public V3[] DeltaTangents;
    }

    /// <summary>The "empty" blend shape for one mesh, plus what was measured to make it.</summary>
    public sealed class EmptyShape
    {
        public PackFrame Frame;
        /// <summary>The profile the shape was built with, after any easing off.</summary>
        public DeformProfile Profile;
        public ShapeFrame[] Frames;
        /// <summary>One single-frame shape per <see cref="Variation"/>, in order; empty when variety is off.</summary>
        public ShapeFrame[] Variations = new ShapeFrame[0];
        public int Vertices, MovingVertices, RigidParts;
        /// <summary>How much each vertex belongs to the bag (0 harness, 1 bag).</summary>
        public float[] Flex;
        /// <summary>Per vertex: part of a small rigid part (hardware), moved as a whole.</summary>
        public bool[] Rigid;
        /// <summary>How the bag was told from the harness ("Backpack bone", "torso", "torso, side bag").</summary>
        public string Mode;
        public string Summary;
    }

    /// <summary>A displacement field in mesh space: where a point of the bag goes.</summary>
    internal interface IField
    {
        V3 Apply(V3 p);
    }

    /// <summary>
    /// Builds the "empty" deformation of a worn pack mesh. Pure maths on mesh data, safe to run on
    /// a worker thread.
    /// <para>
    /// The deformation is a smooth field over the bag's own frame. Depth is pulled toward the back
    /// panel along a strictly increasing curve, so no part of the bag can pass through another;
    /// the outer upper part slumps; the outer sides pull in; shallow horizontal folds appear. Each
    /// vertex follows the field in proportion to its weight on the Backpack bone, which keeps the
    /// harness (skinned to the spine) exactly where it is. Small separate parts are hardware and
    /// move rigidly. Normals and tangents follow the field's Jacobian, so seams stay seamless.
    /// </para>
    /// </summary>
    public static class Deformer
    {
        /// <summary>Finite-difference step for the Jacobian, metres.</summary>
        private const float Step = 0.001f;

        /// <summary>Vertices weighted less than this to the Backpack bone do not move at all.</summary>
        private const float MinFlex = 0.02f;

        /// <summary>Frames built by default: half empty and empty. Unity interpolates between them.</summary>
        public static readonly float[] DefaultFrames = { 0.5f, 1f };

        /// <summary>
        /// Triangles smaller than this (m², 5 x 5 mm) cannot be seen turned over: high-poly modded
        /// packs have many such slivers, and easing a whole bag off for them made it look full.
        /// </summary>
        private const float Sliver = 25e-6f;

        /// <summary>
        /// Builds the shape. If any triangle would turn over, rebuilds with gentler folds, then
        /// with less intensity, and gives up (vanilla) rather than ship a damaged mesh. Every step
        /// changes the whole bag evenly: easing off only around a bad triangle leaves a bump.
        /// </summary>
        public static bool TryBuild(MeshInput mesh, DeformProfile profile, float[] emptinessFrames, out EmptyShape shape, out string why) =>
            TryBuild(mesh, profile, emptinessFrames, out shape, out why, null, null, null);

        private static bool TryBuild(MeshInput mesh, DeformProfile profile, float[] emptinessFrames, out EmptyShape shape, out string why,
            PackFrame givenFrame, float[] givenFlex, string givenMode)
        {
            var p = profile.Clone();
            string eased = null;
            shape = null;
            // First the empty shape alone (variety off while searching), then as much variety as
            // it takes without folding anything over: a pack never loses its empty look to variety.
            float variety = p.Variety;
            p.Variety = 0f;
            bool found = false;
            for (int attempt = 0; attempt < 8 && !found; attempt++)
            {
                if (!BuildOnce(mesh, p, emptinessFrames, out shape, out why, givenFrame, givenFlex, givenMode)) return false;
                if (Flipped(mesh, shape.Frames[shape.Frames.Length - 1].DeltaPositions) == 0)
                {
                    found = true;
                    break;
                }
                if (p.FoldDepth > 0.002f)
                {
                    p.FoldDepth *= 0.5f;
                    eased = $"folds {p.FoldDepth * 100f:0.00} cm";
                }
                else
                {
                    p.FoldDepth = 0f;
                    p.Intensity *= 0.8f;
                    eased = $"intensity {p.Intensity:0.00}";
                }
            }
            if (found)
            {
                var plain = shape;
                for (p.Variety = variety; p.Variety > 0.1f; p.Variety *= 0.6f)
                {
                    if (!BuildOnce(mesh, p, emptinessFrames, out var withVariety, out why, givenFrame, givenFlex, givenMode)) break;
                    if (FlippedWithVariety(mesh, withVariety) == 0)
                    {
                        shape = withVariety;
                        if (p.Variety < variety) eased = (eased != null ? eased + ", " : "") + $"variety {p.Variety:0.00}";
                        break;
                    }
                }
                if (shape == plain && variety > 0f) eased = (eased != null ? eased + ", " : "") + "no variety";
                if (eased != null) shape.Summary += $"; eased off ({eased}) to keep every triangle facing the right way";
                why = null;
                return true;
            }
            if (Environment.GetEnvironmentVariable("DB_FLIPS") == "1" && shape != null)
                DescribeFlips(mesh, shape);
            shape = null;
            why = "could not deform without turning triangles over";
            return false;
        }

        private static void DescribeFlips(MeshInput mesh, EmptyShape shape)
        {
            var dp = shape.Frames[shape.Frames.Length - 1].DeltaPositions;
            var tris = mesh.Triangles;
            var pos = mesh.Positions;
            int shown = 0;
            for (int t = 0; t + 2 < tris.Length && shown < 12; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                var before = V3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
                if (before.Length * 0.5f < Sliver) continue;
                var after = V3.Cross(pos[b] + dp[b] - pos[a] - dp[a], pos[c] + dp[c] - pos[a] - dp[a]);
                if (V3.Dot(before, after) > 0f) continue;
                shown++;
                var f = shape.Frame;
                Console.WriteLine($"    flip {t / 3}: area {before.Length * 5e5f:0.00} mm2, uvw {f.ToFrame(pos[a])}, " +
                    $"d {dp[a].Length * 1000:0.0}/{dp[b].Length * 1000:0.0}/{dp[c].Length * 1000:0.0} mm, flex {shape.Flex[a]:0.00}/{shape.Flex[b]:0.00}/{shape.Flex[c]:0.00}, " +
                    $"normal {before.Normalized}");
            }
        }

        /// <summary>
        /// The worst plausible mixes: every variation at full weight together, on top of the empty
        /// shape at full, half and none, and each variation alone at half empty.
        /// </summary>
        private static int FlippedWithVariety(MeshInput mesh, EmptyShape shape)
        {
            int n = mesh.VertexCount;
            var sum = new V3[n];
            foreach (float e in new[] { 0f, 0.5f })
            {
                for (int v = 0; v < n; v++) sum[v] = EmptyDelta(shape, e, v);
                foreach (var variation in shape.Variations)
                    for (int v = 0; v < n; v++) sum[v] += variation.DeltaPositions[v];
                int f = Flipped(mesh, sum);
                if (f > 0) return f;
            }
            foreach (var variation in shape.Variations)
            {
                for (int v = 0; v < n; v++) sum[v] = EmptyDelta(shape, 0.5f, v) + variation.DeltaPositions[v];
                int f = Flipped(mesh, sum);
                if (f > 0) return f;
            }
            return 0;
        }

        /// <summary>The empty shape's displacement of one vertex at an emptiness, as Unity interpolates frames.</summary>
        public static V3 EmptyDelta(EmptyShape shape, float emptiness, int vertex)
        {
            if (emptiness <= 0f) return V3.Zero;
            float lastE = 0f;
            V3 lastD = V3.Zero;
            foreach (var frame in shape.Frames)
            {
                var d = frame.DeltaPositions[vertex];
                if (emptiness <= frame.Emptiness)
                    return lastD + (d - lastD) * ((emptiness - lastE) / (frame.Emptiness - lastE));
                lastE = frame.Emptiness;
                lastD = d;
            }
            return lastD;
        }

        /// <summary>Non-sliver triangles whose facing turns more than 90 degrees.</summary>
        public static int Flipped(MeshInput mesh, V3[] dp)
        {
            var tris = mesh.Triangles;
            var pos = mesh.Positions;
            int flipped = 0;
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                var before = V3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
                if (before.Length * 0.5f < Sliver) continue;
                var after = V3.Cross(pos[b] + dp[b] - pos[a] - dp[a], pos[c] + dp[c] - pos[a] - dp[a]);
                if (V3.Dot(before, after) <= 0f) flipped++;
            }
            return flipped;
        }

        /// <summary>
        /// A dropped (loot) model: no bones, so the frame comes from the worn model
        /// (<see cref="Registration"/>, <see cref="PackFrame.TryForDropped"/>) and every vertex is bag;
        /// anything on the wearer's side of the back panel (straps lying there) still never moves.
        /// </summary>
        public static bool TryBuildDropped(MeshInput mesh, PackFrame frame, DeformProfile profile, float[] emptinessFrames, out EmptyShape shape, out string why)
        {
            var flex = new float[mesh.VertexCount];
            for (int i = 0; i < flex.Length; i++) flex[i] = 1f;
            return TryBuild(mesh, profile, emptinessFrames, out shape, out why, frame, flex, "dropped");
        }

        private static bool BuildOnce(MeshInput mesh, DeformProfile profile, float[] emptinessFrames, out EmptyShape shape, out string why,
            PackFrame givenFrame = null, float[] givenFlex = null, string givenMode = null)
        {
            shape = null;
            PackFrame frame;
            float[] flex;
            string mode;
            if (givenFrame != null)
            {
                frame = givenFrame;
                flex = givenFlex;
                mode = givenMode;
                why = null;
            }
            else if (!PackFrame.TryMeasureAny(mesh, out frame, out flex, out mode, out why)) return false;

            int n = mesh.VertexCount;
            var islands = Islands.Find(mesh.Positions, mesh.Triangles, out int islandCount);
            var rigid = RigidIslands(mesh.Positions, islands, islandCount, profile.RigidPartSize, out int rigidCount);

            var frames = new ShapeFrame[emptinessFrames.Length];
            int moving = 0;
            for (int f = 0; f < frames.Length; f++)
            {
                float e = Clamp01(emptinessFrames[f] * profile.Intensity);
                frames[f] = BuildFrame(mesh, flex, islands, rigid, rigidCount, new Field(frame, profile, e));
                frames[f].Emptiness = emptinessFrames[f];
            }
            foreach (var d in frames[frames.Length - 1].DeltaPositions)
                if (d.SqrLength > 1e-10f) moving++;

            var variations = new ShapeFrame[profile.Variety > 0f ? Variety.Count : 0];
            for (int i = 0; i < variations.Length; i++)
            {
                variations[i] = BuildFrame(mesh, flex, islands, rigid, rigidCount, new VariationField(frame, (Variation)i, profile.Variety));
                variations[i].Emptiness = 1f;
                variations[i].Name = ((Variation)i).ToString();
            }

            shape = new EmptyShape
            {
                Frame = frame,
                Profile = profile.Clone(),
                Flex = flex,
                Mode = mode,
                Rigid = RigidVertices(islands, rigid),
                Frames = frames,
                Variations = variations,
                Vertices = n,
                MovingVertices = moving,
                RigidParts = rigidCount,
                Summary = $"{mesh.Name} [{mode}]: {n} vertices, {moving} move, {rigidCount} rigid parts of {islandCount}; {frame}",
            };
            why = null;
            return true;
        }

        /// <summary>
        /// How far the bag's surface at <paramref name="meshPoint"/> moves when the blend shape
        /// shows <paramref name="emptiness"/>, interpolated between frames exactly as Unity does
        /// (linear from 0 to the first frame, then frame to frame). For use by things fixed to the
        /// bag, such as a gun hung on its side.
        /// </summary>
        public static V3 DeltaAt(EmptyShape shape, float emptiness, float[] variety, V3 meshPoint)
        {
            var d = DeltaAt(shape, emptiness, meshPoint);
            if (variety == null || shape?.Variations == null) return d;
            for (int i = 0; i < shape.Variations.Length && i < variety.Length; i++)
                if (variety[i] > 0.001f)
                    d += (new VariationField(shape.Frame, (Variation)i, shape.Profile.Variety).Apply(meshPoint) - meshPoint) * variety[i];
            return d;
        }

        public static V3 DeltaAt(EmptyShape shape, float emptiness, V3 meshPoint)
        {
            if (emptiness <= 0f || shape?.Frames == null || shape.Frames.Length == 0) return V3.Zero;
            float lastE = 0f;
            V3 lastD = V3.Zero;
            foreach (var frame in shape.Frames)
            {
                var d = new Field(shape.Frame, shape.Profile, Clamp01(frame.Emptiness * shape.Profile.Intensity)).Apply(meshPoint) - meshPoint;
                if (emptiness <= frame.Emptiness)
                {
                    float a = (emptiness - lastE) / (frame.Emptiness - lastE);
                    return lastD + (d - lastD) * a;
                }
                lastE = frame.Emptiness;
                lastD = d;
            }
            return lastD;
        }

        /// <summary>One blend shape frame from a field: flexible vertices follow it, hardware moves rigidly.</summary>
        private static ShapeFrame BuildFrame(MeshInput mesh, float[] flex, int[] islands, bool[] rigid, int rigidCount, IField field)
        {
            int n = mesh.VertexCount;
            var dp = new V3[n];
            var dn = new V3[n];
            var dt = new V3[n];
            for (int v = 0; v < n; v++)
            {
                if (flex[v] < MinFlex || rigid[islands[v]]) continue;
                var p = mesh.Positions[v];
                float k = flex[v];
                dp[v] = Blend(field, p, k) - p;
                var j = Jacobian(field, p, k);
                var nOld = mesh.Normals[v];
                var nNew = j.MulNormal(nOld).Normalized;
                if (nNew.SqrLength > 0.5f) dn[v] = nNew - nOld;
                if (mesh.Tangents != null)
                {
                    var tOld = mesh.Tangents[v];
                    var tNew = j.Mul(tOld).Normalized;
                    if (tNew.SqrLength > 0.5f) dt[v] = tNew - tOld;
                }
            }
            if (rigidCount > 0) MoveRigidParts(mesh, flex, islands, rigid, field, dp, dn, dt);
            return new ShapeFrame { DeltaPositions = dp, DeltaNormals = dn, DeltaTangents = dt };
        }

        private static V3 Blend(IField field, V3 p, float k) => p + (field.Apply(p) - p) * k;

        private static M3 Jacobian(IField field, V3 p, float k)
        {
            var dx = new V3(Step, 0, 0);
            var dy = new V3(0, Step, 0);
            var dz = new V3(0, 0, Step);
            float inv = 0.5f / Step;
            return new M3(
                (Blend(field, p + dx, k) - Blend(field, p - dx, k)) * inv,
                (Blend(field, p + dy, k) - Blend(field, p - dy, k)) * inv,
                (Blend(field, p + dz, k) - Blend(field, p - dz, k)) * inv);
        }

        private static bool[] RigidVertices(int[] islands, bool[] rigidIsland)
        {
            var r = new bool[islands.Length];
            for (int v = 0; v < r.Length; v++) r[v] = rigidIsland[islands[v]];
            return r;
        }

        private static bool[] RigidIslands(V3[] positions, int[] islands, int count, float maxSize, out int rigidCount)
        {
            var min = new V3[count];
            var max = new V3[count];
            var seen = new bool[count];
            for (int v = 0; v < positions.Length; v++)
            {
                int i = islands[v];
                var p = positions[v];
                if (!seen[i])
                {
                    seen[i] = true;
                    min[i] = p;
                    max[i] = p;
                    continue;
                }
                min[i] = new V3(Math.Min(min[i].X, p.X), Math.Min(min[i].Y, p.Y), Math.Min(min[i].Z, p.Z));
                max[i] = new V3(Math.Max(max[i].X, p.X), Math.Max(max[i].Y, p.Y), Math.Max(max[i].Z, p.Z));
            }
            var rigid = new bool[count];
            rigidCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (!seen[i] || (max[i] - min[i]).Length >= maxSize) continue;
                rigid[i] = true;
                rigidCount++;
            }
            return rigid;
        }

        private static void MoveRigidParts(MeshInput mesh, float[] flex, int[] islands, bool[] rigid, IField field,
            V3[] dp, V3[] dn, V3[] dt)
        {
            var members = new Dictionary<int, List<int>>();
            for (int v = 0; v < islands.Length; v++)
            {
                if (!rigid[islands[v]] || flex[v] < MinFlex) continue;
                if (!members.TryGetValue(islands[v], out var list)) members[islands[v]] = list = new List<int>();
                list.Add(v);
            }
            foreach (var list in members.Values)
            {
                var p = new V3[list.Count];
                var q = new V3[list.Count];
                V3 pc = V3.Zero, qc = V3.Zero;
                for (int i = 0; i < list.Count; i++)
                {
                    int v = list[i];
                    p[i] = mesh.Positions[v];
                    q[i] = Blend(field, p[i], flex[v]);
                    pc += p[i];
                    qc += q[i];
                }
                pc /= list.Count;
                qc /= list.Count;
                var r = RigidFit.Rotation(p, q, pc, qc);
                for (int i = 0; i < list.Count; i++)
                {
                    int v = list[i];
                    dp[v] = qc + r.Mul(p[i] - pc) - p[i];
                    dn[v] = r.Mul(mesh.Normals[v]) - mesh.Normals[v];
                    if (mesh.Tangents != null) dt[v] = r.Mul(mesh.Tangents[v]) - mesh.Tangents[v];
                }
            }
        }

        private static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;

        /// <summary>The deformation field at one emptiness, in mesh space.</summary>
        private sealed class Field : IField
        {
            private readonly PackFrame _frame;
            private readonly float _pad, _tail, _e, _keepTop, _keepBase, _sag, _narrow, _fold, _spacing;

            internal Field(PackFrame frame, DeformProfile profile, float emptiness)
            {
                _frame = frame;
                _pad = Math.Max(0.02f, Math.Min(0.5f, profile.Padding));
                _tail = _pad * (1f - (float)Math.Exp(-1f / _pad));
                _e = emptiness;
                // Depth left at the outer face, at the top and at the base. Never less than the
                // padding, or the curve would turn back on itself.
                float floor = _pad + 0.02f;
                _keepTop = Math.Max(floor, profile.MinDepth);
                _keepBase = Math.Max(floor, Math.Min(1f, profile.MinDepth + profile.BaseKeep));
                // Sag and folds grow late: a half-full bag still holds its shape.
                _sag = profile.Sag * emptiness * emptiness;
                _narrow = profile.Narrow * emptiness;
                _fold = profile.FoldDepth * emptiness * emptiness;
                _spacing = Math.Max(0.02f, profile.FoldSpacing);
            }

            /// <summary>
            /// depth(t) = slope*t + (1 - slope)*pad*(1 - e^(-t/pad)), with the slope chosen so the
            /// outer face (t = 1) keeps <paramref name="keepEmpty"/> of its depth when fully empty.
            /// </summary>
            private float Slope(float keepEmpty)
            {
                float keep = 1f + (keepEmpty - 1f) * _e;
                return Math.Max(0.02f, (keep - _tail) / (1f - _tail));
            }

            public V3 Apply(V3 p)
            {
                var c = _frame.ToFrame(p);
                float u = c.X, v = c.Y, w = c.Z;
                float t = (w - _frame.PanelW) / _frame.Depth;
                if (t <= 0f) return p;

                // Depth: strictly increasing in t (derivative slope + (1 - slope)e^(-t/pad) > 0).
                // The base keeps more than the top, eased over the lower half of the bag.
                float h = (v - _frame.BottomV) / _frame.Height;
                float hb = h < 0f ? 0f : h > 0.6f ? 1f : h / 0.6f;
                hb = hb * hb * (3f - 2f * hb);
                float slope = Slope(_keepBase + (_keepTop - _keepBase) * hb);
                float depth = slope * t + (1f - slope) * _pad * (1f - (float)Math.Exp(-t / _pad));
                float tc = t > 1f ? 1f : t;

                // Folds: shallow horizontal creases, stronger toward the outer face. Never outward.
                float wave = (float)(0.5 + 0.5 * Math.Sin(2 * Math.PI * (v / _spacing + 0.18 * Math.Sin(2 * Math.PI * u / (2.6 * _spacing)))));
                float wave2 = (float)(0.5 + 0.5 * Math.Sin(2 * Math.PI * (v / (_spacing * 0.47) + u / (_spacing * 3.1) + 0.3)));
                float crease = _fold * tc * (0.85f * wave + 0.15f * wave2) * Taper(h);
                float wNew = _frame.PanelW + _frame.Depth * depth - crease;

                // Slump: the outer, upper part drops; the bottom stays where it is.
                float above = v - _frame.BottomV;
                if (above < 0f) above = 0f;
                if (above > _frame.Height) above = _frame.Height;
                float vNew = v - _sag * tc * above;

                // Sides: the outer part pulls in toward the centre line.
                float uNew = _frame.CentreU + (u - _frame.CentreU) * (1f - _narrow * tc);

                return _frame.FromFrame(new V3(uNew, vNew, wNew));
            }

            /// <summary>Folds fade out at the very top and bottom, where seams and the base hold the fabric.</summary>
            private static float Taper(float h)
            {
                if (h <= 0f || h >= 1f) return 0f;
                float edge = Math.Min(h, 1f - h) / 0.15f;
                return edge >= 1f ? 1f : edge * edge * (3f - 2f * edge);
            }
        }
    }
}
