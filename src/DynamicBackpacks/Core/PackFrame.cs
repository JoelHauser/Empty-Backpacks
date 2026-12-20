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
        public static bool TryMeasure(MeshInput mesh, float[] flex, out PackFrame frame, out string why)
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
            if (left >= 0 && rightBone >= 0)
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

        private static float Percentile(float[] sorted, float p)
        {
            int i = (int)Math.Round(p * (sorted.Length - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, i))];
        }

        public override string ToString() =>
            $"up {Up}, back {Back}, depth {Depth:0.000} m, height {Height:0.000} m, width {Width:0.000} m";
    }
}
