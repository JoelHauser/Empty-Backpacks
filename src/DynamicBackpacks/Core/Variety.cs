using System;
using System.Collections.Generic;

namespace DynamicBackpacks.Core
{
    /// <summary>The variation shapes every mesh carries besides "empty", in blend shape order.</summary>
    public enum Variation
    {
        /// <summary>The left part (negative u) slackens: contents sit to the right.</summary>
        SlackLeft,
        /// <summary>The right part slackens: contents sit to the left.</summary>
        SlackRight,
        /// <summary>The upper part slackens: contents settled to the bottom.</summary>
        SlackTop,
        /// <summary>The lower outer face bulges a little: heavy or big things at the bottom.</summary>
        BulgeLow,
        /// <summary>Uneven outer face, one pattern.</summary>
        LumpsA,
        /// <summary>Uneven outer face, another pattern.</summary>
        LumpsB,
    }

    /// <summary>One item's footprint in a pack grid, in that grid's 0..1 coordinates.</summary>
    public struct Footprint
    {
        /// <summary>Centre across the grid, 0 left column to 1 right column.</summary>
        public float X;
        /// <summary>Centre down the grid, 0 top row to 1 bottom row.</summary>
        public float Y;
        /// <summary>Cells covered.</summary>
        public int Cells;
    }

    /// <summary>
    /// How a pack's contents shape it, beyond how full it is. Everything comes from data every
    /// client already has (the pack's item id, which items sit where in its grids) and nothing is
    /// random, so with Fika every player sees the same bag the same way.
    /// </summary>
    public static class Variety
    {
        public static readonly int Count = Enum.GetValues(typeof(Variation)).Length;

        /// <summary>
        /// Blend weights (0..1, in <see cref="Variation"/> order) for a pack this full with these
        /// items. Variety is strongest half full: a full pack keeps its vanilla silhouette and an
        /// empty one is simply flat.
        /// </summary>
        public static float[] Weights(float fullness, IList<Footprint> items, string packId, float strength)
        {
            var weights = new float[Count];
            if (strength <= 0f || items == null || items.Count == 0 || fullness <= 0f) return weights;

            float f = Clamp01(fullness);
            float amp = Clamp01(4f * f * (1f - f) * 1.3f) * strength;
            Seeds(packId, out float s1, out float s2, out float s3, out float s4);

            int occupied = 0, big = 0;
            float side = 0f, low = 0f;
            foreach (var item in items)
            {
                occupied += item.Cells;
                side += item.Cells * (item.X - 0.5f) * 2f;
                low += item.Cells * (item.Y - 0.5f) * 2f;
                if (item.Cells >= 4) big += item.Cells;
            }
            if (occupied == 0) return weights;
            side /= occupied;   // + : contents to the right
            low /= occupied;    // + : contents in the lower rows
            float bigShare = (float)big / occupied;

            float lean = Clamp(0.65f * side + 0.35f * s1, -1f, 1f);
            weights[(int)Variation.SlackLeft] = amp * Clamp01(lean);
            weights[(int)Variation.SlackRight] = amp * Clamp01(-lean);
            weights[(int)Variation.SlackTop] = amp * Clamp01(0.45f + 0.4f * low + 0.25f * s2);
            weights[(int)Variation.BulgeLow] = amp * Clamp01(0.25f + 0.5f * bigShare + 0.2f * s3);
            // Big hard things (cases, guns, armour) make a lumpy bag; many small things a smooth one.
            float lumps = Clamp01(0.15f + 1.1f * bigShare) * (0.35f + 0.65f * Clamp01(4f * f * (1f - f))) * strength;
            weights[(int)Variation.LumpsA] = lumps * (0.5f + 0.5f * s4);
            weights[(int)Variation.LumpsB] = lumps * (0.5f - 0.5f * s4);
            return weights;
        }

        /// <summary>Four stable values in -1..1 from the pack's id (FNV-1a: the same on every machine).</summary>
        private static void Seeds(string id, out float a, out float b, out float c, out float d)
        {
            uint h = 2166136261;
            foreach (char ch in id ?? "")
            {
                h ^= ch;
                h *= 16777619;
            }
            float Next()
            {
                h ^= h << 13;
                h ^= h >> 17;
                h ^= h << 5;
                return (h & 0xFFFF) / 32767.5f - 1f;
            }
            a = Next();
            b = Next();
            c = Next();
            d = Next();
        }

        private static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;
        private static float Clamp(float x, float lo, float hi) => x < lo ? lo : x > hi ? hi : x;
    }

    /// <summary>The displacement of one variation shape at full weight, in mesh space.</summary>
    internal sealed class VariationField : IField
    {
        private readonly PackFrame _frame;
        private readonly Variation _kind;
        private readonly float _amount;

        internal VariationField(PackFrame frame, Variation kind, float variety)
        {
            _frame = frame;
            _kind = kind;
            switch (kind)
            {
                case Variation.SlackLeft:
                case Variation.SlackRight: _amount = 0.22f * variety; break;
                case Variation.SlackTop: _amount = 0.20f * variety; break;
                case Variation.BulgeLow: _amount = 0.06f * variety; break;
                default: _amount = 0.07f * variety; break;
            }
        }

        public V3 Apply(V3 p)
        {
            var c = _frame.ToFrame(p);
            float t = (c.Z - _frame.PanelW) / _frame.Depth;
            if (t <= 0f) return p;
            float tc = t > 1f ? 1f : t;
            float h = (c.Y - _frame.BottomV) / _frame.Height;
            float s = (c.X - _frame.CentreU) / (_frame.Width * 0.5f);
            s = s < -1f ? -1f : s > 1f ? 1f : s;
            float edge = Edge(h);
            float dw;
            switch (_kind)
            {
                case Variation.SlackLeft: dw = -_amount * Smooth(-s) * edge * t; break;
                case Variation.SlackRight: dw = -_amount * Smooth(s) * edge * t; break;
                case Variation.SlackTop: dw = -_amount * Smooth((h - 0.35f) / 0.65f) * t; break;
                case Variation.BulgeLow: dw = _amount * (float)Math.Exp(-Math.Pow((h - 0.25f) / 0.2f, 2)) * tc; break;
                case Variation.LumpsA: dw = _amount * Noise(c.X, c.Y, 0f) * edge * tc; break;
                default: dw = _amount * Noise(c.X, c.Y, 1.7f) * edge * tc; break;
            }
            return p + _frame.Back * (dw * _frame.Depth);
        }

        private static float Smooth(float x)
        {
            if (x <= 0f) return 0f;
            if (x >= 1f) return 1f;
            return x * x * (3f - 2f * x);
        }

        /// <summary>Fades out at the very top and bottom, where the seams hold the fabric.</summary>
        private static float Edge(float h)
        {
            if (h <= 0f || h >= 1f) return 0f;
            float e = Math.Min(h, 1f - h) / 0.12f;
            return e >= 1f ? 1f : e * e * (3f - 2f * e);
        }

        /// <summary>Smooth, roughly -1..1, about 12-20 cm between bumps; <paramref name="phase"/> picks the pattern.</summary>
        private static float Noise(float u, float v, float phase)
        {
            double a = Math.Sin(u * 31.0 + phase * 2.3) * Math.Sin(v * 23.0 + phase);
            double b = Math.Sin(u * 17.0 - v * 13.0 + phase * 4.1);
            double c = Math.Sin(u * 47.0 + v * 41.0 + phase * 1.3) * 0.35;
            return (float)((a * 0.55 + b * 0.45 + c) / 1.35);
        }
    }
}
