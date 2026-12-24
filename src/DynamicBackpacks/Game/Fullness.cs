using System.Collections.Generic;
using DynamicBackpacks.Core;
using EFT.InventoryLogic;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// How full a pack is: occupied cells over all cells, across every grid it has.
    /// <para>
    /// Reads <see cref="Grid.Layout"/>, the occupancy map the game itself keeps for every grid (it
    /// is written on every add and remove, rotation included, for players, bots and bodies alike).
    /// An item counts by its footprint: a pouch inside the pack fills its own cells whatever is
    /// inside it, which is how Tarkov treats it too. Weight plays no part.
    /// </para>
    /// </summary>
    internal static class Fullness
    {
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
            for (int g = 0; g < grids.Length; g++)
            {
                var grid = grids[g];
                // IReadOnlyList<bool> on 1.3.5 too; the object behind it is a List<bool>.
                var layout = grid?.Layout?.TryCast<Il2CppSystem.Collections.Generic.List<bool>>();
                if (layout == null) continue;
                int cells = layout.Count;
                total += cells;
                for (int i = 0; i < cells; i++)
                    if (layout[i]) occupied++;
                int width = grid.GridWidth, height = grid.GridHeight;
                if (items == null || width <= 0 || height <= 0) continue;
                var held = grid.ItemCollection;
                var list = held?.ItemsList;
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    if (item == null || !held.ContainsKey(item)) continue;
                    var at = held.GetLocation(item);
                    if (at == null) continue;
                    var size = item.CalculateRotatedSize(at.r);
                    items.Add(new Footprint
                    {
                        X = (at.x + size.X * 0.5f) / width,
                        Y = (at.y + size.Y * 0.5f) / height,
                        Cells = size.X * size.Y,
                    });
                }
            }
            return total > 0;
        }
    }
}
