using System;
using System.Collections.Generic;

namespace DynamicBackpacks.Core
{
    /// <summary>
    /// The bag's own axes and size, measured in mesh space from the skeleton the mesh is bound to,
    /// so meshes authored in any orientation measure the same way.
    /// <list type="bullet">
    /// <item>Up runs along the wearer's spine (lowest to highest spine bone in the bind pose).</item>
    /// <item>Back points from the spine to the bag, away from the wearer.</item>
    /// <item>Right completes the frame.</item>
    /// </list>
    /// Coordinates: u along Right, v along Up, w along Back, all from <see cref="Origin"/>.
    /// </summary>
    public sealed class PackFrame
    {
        public V3 Origin, Right, Up, Back;

        /// <summary>w of the back panel (the bag's side against the wearer).</summary>
        public float PanelW;
        /// <summary>Full depth of the bag, back panel to outer face.</summary>
        public float Depth;
        /// <summary>v of the bag's bottom.</summary>
        public float BottomV;
        /// <summary>Height of the bag.</summary>
        public float Height;
        /// <summary>u of the bag's centre line.</summary>
        public float CentreU;
        /// <summary>Width of the bag.</summary>
        public float Width;

        public V3 ToFrame(V3 p)
        {
            var d = p - Origin;
            return new V3(V3.Dot(d, Right), V3.Dot(d, Up), V3.Dot(d, Back));
        }

        public V3 FromFrame(V3 uvw) => Origin + Right * uvw.X + Up * uvw.Y + Back * uvw.Z;

        public V3 VectorToFrame(V3 d) => new V3(V3.Dot(d, Right), V3.Dot(d, Up), V3.Dot(d, Back));

        public V3 VectorFromFrame(V3 d) => Right * d.X + Up * d.Y + Back * d.Z;

        /// <summary>Spine bones from low to high. The first and last found set the up axis.</summary>
        private static readonly string[] Spine =
            { "HumanPelvis", "HumanSpine1", "HumanSpine2", "HumanSpine3", "HumanRibcage", "HumanNeck" };

        /// <summary>Vertices with at least this much weight on the Backpack bone count as the bag when measuring.</summary>
        public const float BagWeight = 0.5f;

        /// <summary>
        /// Measures the frame. False, with the reason, when the mesh has no usable spine or bag;
        /// the caller then leaves the pack vanilla.
        /// </summary>
        public static bool TryMeasure(MeshInput mesh, float[] flex, out PackFrame frame, out string why) =>
            TryMeasure(mesh, flex, null, out frame, out why);

        /// <summary>Torso bones: a pack without a Backpack bone hangs its bag from these.</summary>
        private static readonly string[] Torso = { "HumanPelvis", "HumanSpine1", "HumanSpine2", "HumanSpine3", "HumanRibcage", "HumanBackpack" };

        /// <summary>Where the wearer's back is, behind the spine line (vanilla back panels sit at 5-7 cm).</summary>
        public const float BackSurface = 0.04f;

        /// <summary>Where the wearer's side is, from the spine line, for bags hung at the side.</summary>
        public const float SideSurface = 0.12f;

        /// <summary>Where the wearer's front (belly) is, from the spine line, for bags worn in front (belt bag).</summary>
        public const float FrontSurface = 0.13f;

        /// <summary>
        /// The wearer's forward direction in mesh space: the pelvis bone's +Y. Measured on every
        /// back-worn pack (vanilla and WTT-CAG): the bag direction lies along pelvis -Y (dot -0.98..-1.00).
        /// </summary>
        private static bool Forward(MeshInput mesh, V3 up, out V3 forward)
        {
            forward = V3.Zero;
            int pelvis = mesh.FindBone("HumanPelvis");
            if (pelvis < 0 || mesh.Bindposes == null || mesh.Bindposes.Length < (pelvis + 1) * 16) return false;
            // The bone's Y axis in mesh space is the second column of the inverse bind pose; with a
            // rigid bind pose that is the second row of the bind pose's rotation.
            int o = pelvis * 16;
            var y = new V3(mesh.Bindposes[o + 4], mesh.Bindposes[o + 5], mesh.Bindposes[o + 6]);
            y = (y - up * V3.Dot(y, up)).Normalized;
            if (y.SqrLength < 0.5f) return false;
            forward = y;
            return true;
        }

        /// <summary>
        /// Measures any worn pack and says which of its vertices are bag (<paramref name="flex"/>,
        /// 0 to 1).
        /// <list type="bullet">
        /// <item>Vanilla packs carry the bag on a Backpack bone and the harness on the spine:
        /// flex is the Backpack bone weight.</item>
        /// <item>Many modded packs (WTT-CAG and others) skin everything to the spine. Then the bag
        /// is what lies behind the wearer's back: flex is the torso weight, and the field never
        /// moves anything in front of the back panel, so straps stay put by construction. A bag
        /// hung at the side (sling) is squeezed toward the body instead of toward the back.</item>
        /// </list>
        /// </summary>
        public static bool TryMeasureAny(MeshInput mesh, out PackFrame frame, out float[] flex, out string mode, out string why)
        {
            frame = null;
            mode = null;
            int bagBone = mesh.FindBone("HumanBackpack");
            flex = mesh.WeightOf(bagBone);
            int onBag = 0;
            foreach (var f in flex) if (f >= BagWeight) onBag++;
            if (onBag >= 50 && onBag >= mesh.VertexCount / 20)
            {
                mode = "Backpack bone";
                return TryMeasure(mesh, flex, null, out frame, out why);
            }

            // Geometric: torso weight, and the bag is what lies behind the back.
            var torso = new float[mesh.VertexCount];
            foreach (var name in Torso)
            {
                var w = mesh.WeightOf(mesh.FindBone(name));
                for (int v = 0; v < torso.Length; v++) torso[v] += w[v];
            }
            if (!TryMeasure(mesh, torso, null, out var rough, out why)) return false;
            var mask = new float[torso.Length];
            var centre = V3.Zero;
            int n = 0;
            for (int v = 0; v < torso.Length; v++)
            {
                if (torso[v] < BagWeight || rough.ToFrame(mesh.Positions[v]).Z <= BackSurface) continue;
                centre += mesh.Positions[v];
                n++;
            }
            if (n < 50)
            {
                why = "nothing behind the wearer's back";
                return false;
            }
            centre /= n;
            // A sling or side bag: its centre is well off the back direction. Squeeze toward the body.
            var off = centre - rough.Origin;
            var toBag = (off - rough.Up * V3.Dot(off, rough.Up)).Normalized;
            bool side = V3.Dot(toBag, rough.Back) < (float)Math.Cos(35.0 * Math.PI / 180.0);
            var back = side ? toBag : rough.Back;
            bool front = !side && Forward(mesh, rough.Up, out var forward) && V3.Dot(back, forward) > 0.5f;
            float surface = side ? SideSurface : front ? FrontSurface : BackSurface;
            var axes = new PackFrame { Origin = rough.Origin, Up = rough.Up, Back = back, Right = V3.Cross(rough.Up, back).Normalized };
            for (int v = 0; v < torso.Length; v++)
                mask[v] = torso[v] >= BagWeight && axes.ToFrame(mesh.Positions[v]).Z > surface ? 1f : 0f;
            mode = side ? "torso, side bag" : front ? "torso, front bag" : "torso";
            flex = torso;
            for (int v = 0; v < flex.Length; v++) if (flex[v] > 1f) flex[v] = 1f;
            return TryMeasure(mesh, mask, back, out frame, out why);
        }

        private static bool TryMeasure(MeshInput mesh, float[] flex, V3? forcedBack, out PackFrame frame, out string why)
        {
            frame = null;
            int low = -1, high = -1;
            foreach (var name in Spine)
            {
                int b = mesh.FindBone(name);
                if (b < 0) continue;
                if (low < 0) low = b;
                high = b;
            }
            if (low < 0 || high == low)
            {
                why = "fewer than two spine bones";
                return false;
            }

            var lowPos = mesh.BindPosition(low);
            var up = (mesh.BindPosition(high) - lowPos).Normalized;
            if (up.SqrLength < 0.5f)
            {
                why = "spine bones at one point";
                return false;
            }

            var bag = new List<int>();
            var centre = V3.Zero;
            for (int v = 0; v < mesh.VertexCount; v++)
            {
                if (flex[v] < BagWeight) continue;
                bag.Add(v);
                centre += mesh.Positions[v];
            }
            if (bag.Count < 50)
            {
                why = $"only {bag.Count} vertices on the Backpack bone";
                return false;
            }
            centre /= bag.Count;

            // Back is perpendicular to the shoulder line when the collarbones are there: a side
            // pocket would otherwise pull the bag centre, and the axis with it, off to one side.
            var off = centre - lowPos;
            var toBag = (off - up * V3.Dot(off, up)).Normalized;
            if (toBag.SqrLength < 0.5f)
            {
                why = "bag centred on the spine";
                return false;
            }
            V3 back = toBag;
            int left = mesh.FindBone("HumanLCollarbone"), rightBone = mesh.FindBone("HumanRCollarbone");
            if (forcedBack.HasValue) back = forcedBack.Value;
            else if (left >= 0 && rightBone >= 0)
            {
                var across = mesh.BindPosition(rightBone) - mesh.BindPosition(left);
                across = (across - up * V3.Dot(across, up)).Normalized;
                if (across.SqrLength > 0.5f)
                {
                    var b = V3.Cross(across, up).Normalized;
                    back = V3.Dot(b, toBag) >= 0f ? b : -b;
                }
            }
            var right = V3.Cross(up, back).Normalized;

            var f = new PackFrame { Origin = lowPos, Right = right, Up = up, Back = back };
            var us = new float[bag.Count];
            var vs = new float[bag.Count];
            var ws = new float[bag.Count];
            for (int i = 0; i < bag.Count; i++)
            {
                var c = f.ToFrame(mesh.Positions[bag[i]]);
                us[i] = c.X;
                vs[i] = c.Y;
                ws[i] = c.Z;
            }
            Array.Sort(us);
            Array.Sort(vs);
            Array.Sort(ws);
            // Percentiles, not extremes, so one stray vertex does not set the size.
            f.PanelW = Percentile(ws, 0.03f);
            f.Depth = Percentile(ws, 0.99f) - f.PanelW;
            f.BottomV = Percentile(vs, 0.01f);
            f.Height = Percentile(vs, 0.99f) - f.BottomV;
            float uLow = Percentile(us, 0.02f), uHigh = Percentile(us, 0.98f);
            f.CentreU = (uLow + uHigh) * 0.5f;
            f.Width = uHigh - uLow;

            if (f.Depth < 0.04f || f.Height < 0.10f || f.Width < 0.08f)
            {
                why = $"bag too small to measure (depth {f.Depth:0.000}, height {f.Height:0.000}, width {f.Width:0.000})";
                return false;
            }
            frame = f;
            why = null;
            return true;
        }

        /// <summary>
        /// The frame of a dropped model, from its worn model's frame and the rigid motion that maps
        /// dropped-model points onto the worn model (worn = R * dropped + T). The axes and the back
        /// panel carry over; size is measured again, because dropped models are modelled stuffed.
        /// </summary>
        public static bool TryForDropped(PackFrame worn, M3 r, V3 t, V3[] dropped, out PackFrame frame, out string why)
        {
            frame = null;
            // Inverse of a rotation is its transpose: dropped = R^T (worn - T).
            V3 Back(V3 v) => new V3(V3.Dot(r.C0, v), V3.Dot(r.C1, v), V3.Dot(r.C2, v));
            var f = new PackFrame
            {
                Origin = Back(worn.Origin - t),
                Right = Back(worn.Right),
                Up = Back(worn.Up),
                Back = Back(worn.Back),
                PanelW = worn.PanelW,
            };
            var us = new List<float>();
            var vs = new List<float>();
            var ws = new List<float>();
            foreach (var p in dropped)
            {
                var c = f.ToFrame(p);
                if (c.Z <= f.PanelW) continue;
                us.Add(c.X);
                vs.Add(c.Y);
                ws.Add(c.Z);
            }
            if (ws.Count < 50)
            {
                why = "dropped model has nothing behind the back panel";
                return false;
            }
            var su = us.ToArray(); var sv = vs.ToArray(); var sw = ws.ToArray();
            Array.Sort(su); Array.Sort(sv); Array.Sort(sw);
            f.Depth = Percentile(sw, 0.99f) - f.PanelW;
            f.BottomV = Percentile(sv, 0.01f);
            f.Height = Percentile(sv, 0.99f) - f.BottomV;
            float uLow = Percentile(su, 0.02f), uHigh = Percentile(su, 0.98f);
            f.CentreU = (uLow + uHigh) * 0.5f;
            f.Width = uHigh - uLow;
            if (f.Depth < 0.04f || f.Height < 0.10f || f.Width < 0.08f)
            {
                why = $"dropped model too small to measure (depth {f.Depth:0.000}, height {f.Height:0.000})";
                return false;
            }
            frame = f;
            why = null;
            return true;
        }

        private static float Percentile(float[] sorted, float p)
        {
            int i = (int)Math.Round(p * (sorted.Length - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, i))];
        }

        public override string ToString() =>
            $"up {Up}, back {Back}, depth {Depth:0.000} m, height {Height:0.000} m, width {Width:0.000} m";
    }
}
