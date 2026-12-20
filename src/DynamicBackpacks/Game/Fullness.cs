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
        internal static bool Measure(CompoundItem pack, out int occupied, out int total)
        {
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
            }
            return total > 0;
        }
    }
}
