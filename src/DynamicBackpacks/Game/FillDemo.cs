using System;
using System.Collections.Generic;
using DynamicBackpacks.Core;
using EFT.InventoryLogic;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Debug: your pack fills up and empties again in a loop, so the look (and how differently bags
    /// fill) can be watched without moving items. Every cycle invents a new load: random item sizes
    /// dropped at random spots of an imaginary grid, put in one by one as it fills. Only what is
    /// drawn changes; the pack's real contents are never touched.
    /// </summary>
    internal sealed class FillDemo
    {
        private const int GridWidth = 5, GridHeight = 7;
        private static readonly (int w, int h)[] Sizes = { (1, 1), (1, 1), (1, 2), (2, 1), (2, 2), (2, 2), (1, 3), (3, 2), (2, 3), (4, 2), (5, 2) };

        private readonly List<Footprint> _load = new List<Footprint>();
        private readonly List<Footprint> _shown = new List<Footprint>();
        private int _cycle = -1;
        private float _started;

        internal CompoundItem Pack;
        internal bool Active => Pack != null;
        internal float Fullness { get; private set; }
        internal float[] Variety { get; private set; } = new float[Core.Variety.Count];

        internal void Start(CompoundItem pack, float now)
        {
            Pack = pack;
            _started = now;
            _cycle = -1;
        }

        internal void Stop() => Pack = null;

        /// <summary>Advances the demo: a triangle wave, empty to full and back, one new load per cycle.</summary>
        internal void Tick(float now, float cycleSeconds, float minimum, float strength)
        {
            if (!Active) return;
            float period = Math.Max(1f, cycleSeconds);
            float t = (now - _started) / period;
            int cycle = (int)Math.Floor(t);
            if (cycle != _cycle)
            {
                _cycle = cycle;
                NewLoad(cycle);
            }
            float phase = t - cycle;
            Fullness = phase < 0.5f ? phase * 2f : (1f - phase) * 2f;

            // Put items in until their cells reach this fullness.
            _shown.Clear();
            int cells = 0, want = (int)Math.Round(Fullness * GridWidth * GridHeight);
            foreach (var item in _load)
            {
                if (cells >= want) break;
                _shown.Add(item);
                cells += item.Cells;
            }
            float shown = minimum + (1f - minimum) * Fullness;
            Variety = Core.Variety.Weights(shown, _shown, (Pack?.Id ?? "") + "#" + cycle, strength);
        }

        private void NewLoad(int cycle)
        {
            _load.Clear();
            var rng = new Random(unchecked(cycle * 7919 + 17));
            var used = new bool[GridWidth, GridHeight];
            for (int tries = 0; tries < 400; tries++)
            {
                var (w, h) = Sizes[rng.Next(Sizes.Length)];
                int x = rng.Next(GridWidth - w + 1), y = rng.Next(GridHeight - h + 1);
                bool free = true;
                for (int i = x; i < x + w && free; i++)
                    for (int j = y; j < y + h; j++)
                        if (used[i, j]) { free = false; break; }
                if (!free) continue;
                for (int i = x; i < x + w; i++)
                    for (int j = y; j < y + h; j++) used[i, j] = true;
                _load.Add(new Footprint { X = (x + w * 0.5f) / GridWidth, Y = (y + h * 0.5f) / GridHeight, Cells = w * h });
            }
            // Fill whatever is left with single cells, so a full cycle reaches 100%.
            for (int i = 0; i < GridWidth; i++)
                for (int j = 0; j < GridHeight; j++)
                    if (!used[i, j]) _load.Add(new Footprint { X = (i + 0.5f) / GridWidth, Y = (j + 0.5f) / GridHeight, Cells = 1 });
            // The order they go in: shuffled, so each cycle fills differently.
            for (int i = _load.Count - 1; i > 0; i--)
            {
                int k = rng.Next(i + 1);
                var tmp = _load[i]; _load[i] = _load[k]; _load[k] = tmp;
            }
        }
    }
}
