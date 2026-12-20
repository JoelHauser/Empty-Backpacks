using System.Collections.Generic;
using DynamicBackpacks.Core;
using EFT.InventoryLogic;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// How full a pack is: occupied cells over all cells, across every grid it has.
    /// <para>
    /// Reads <see cref="Grid.Layout"/>, the occupancy map the game itself keeps for every grid (it
    /// is set in Grid.SetLayout on every add and remove, rotation included, for players, bots and
    /// bodies alike). An item counts by its footprint: a pouch inside the pack fills its own cells
    /// whatever is inside it, which is how Tarkov treats it too. Weight plays no part.
    /// </para>
    /// </summary>
    internal static class Fullness
    {
        internal static bool Measure(CompoundItem pack, out int occupied, out int total) => Measure(pack, null, out occupied, out total);

        /// <summary>
        /// Also lists where each item sits (<paramref name="items"/>, cleared first), in each grid's
        /// own 0..1 coordinates: <see cref="Variety"/> shapes the bag from it.
        /// </summary>
        internal static bool Measure(CompoundItem pack, List<Footprint> items, out int occupied, out int total)
        {
            items?.Clear();
            occupied = 0;
            total = 0;
            var grids = pack?.Grids;
            if (grids == null) return false;
            foreach (var grid in grids)
            {
                var layout = grid?.Layout;
                if (layout == null) continue;
                total += layout.Count;
                for (int i = 0; i < layout.Count; i++)
                    if (layout[i]) occupied++;
                if (items == null || grid.GridWidth <= 0 || grid.GridHeight <= 0) continue;
                foreach (var pair in grid.ItemCollection)
                {
                    var at = pair.Value;
                    if (pair.Key == null || at == null) continue;
                    var size = pair.Key.CalculateRotatedSize(at.r);
                    items.Add(new Footprint
                    {
                        X = (at.x + size.X * 0.5f) / grid.GridWidth,
                        Y = (at.y + size.Y * 0.5f) / grid.GridHeight,
                        Cells = size.X * size.Y,
                    });
                }
            }
            return total > 0;
        }
    }
}
