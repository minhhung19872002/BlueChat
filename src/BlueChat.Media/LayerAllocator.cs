namespace BlueChat.Media;

/// <summary>
/// One visible tile of a receiver for allocation: whether it is a shared screen or the person speaking, the layer its size
/// asks for, and what each layer of its source costs now (bps by layer; 0 = that layer is not flowing).
/// </summary>
public sealed record TileDemand(bool IsScreen, bool IsSpeaker, int RequestedLayer, IReadOnlyList<long> LayerRates);

/// <summary>
/// Shares a receiver's downstream estimate between their tiles (spec §6.5 "phân bổ băng thông cho các ô video theo mức ưu
/// tiên"): shared screen first, then the person speaking, then the others in tile order. Every tile first gets its
/// smallest flowing layer while the budget lasts (a tile that does not fit is paused: −1) — except the first, which keeps
/// its smallest layer even over budget: a call never loses its only or main picture to a guess or a dip in the estimate
/// (the estimator's floor is set for it); what is left then lifts tiles,
/// in the same order, up to the layer they asked for. A layer is only taken with 10 % to spare, so a small change in the
/// estimate does not switch layers back and forth.
/// </summary>
public static class LayerAllocator
{
    public const double Headroom = 1.1;

    /// <summary>The layer for each tile (−1: paused), and what the tiles would cost at the layers they asked for.</summary>
    public static (int[] Layers, long Desired) Allocate(IReadOnlyList<TileDemand> tiles, long budget)
    {
        var layers = new int[tiles.Count];
        Array.Fill(layers, -1);
        var order = Enumerable.Range(0, tiles.Count)
            .OrderByDescending(i => tiles[i].IsScreen).ThenByDescending(i => tiles[i].IsSpeaker).ThenBy(i => i).ToList();
        long desired = 0;
        foreach (var i in order)
        {
            desired += Cost(tiles[i], Best(tiles[i], tiles[i].RequestedLayer));
        }

        var remaining = (double)budget;
        foreach (var i in order)
        {
            var lowest = Lowest(tiles[i]);
            if (lowest >= 0 && (i == order[0] || Cost(tiles[i], lowest) * Headroom <= remaining))
            {
                layers[i] = lowest;
                remaining -= Cost(tiles[i], lowest);
            }
        }

        foreach (var i in order)
        {
            if (layers[i] < 0)
            {
                continue;
            }

            for (var layer = Best(tiles[i], tiles[i].RequestedLayer); layer > layers[i]; layer--)
            {
                var extra = Cost(tiles[i], layer) - Cost(tiles[i], layers[i]);
                if (tiles[i].LayerRates[layer] > 0 && extra * Headroom <= remaining)
                {
                    remaining -= extra;
                    layers[i] = layer;
                    break;
                }
            }
        }

        return (layers, desired);
    }

    /// <summary>The smallest layer's cost of the tile that comes first (screen, then speaker, then the first tile); 0 without tiles.</summary>
    public static long FirstTileFloor(IReadOnlyList<TileDemand> tiles)
    {
        var first = tiles.Select((t, i) => (t, i)).OrderByDescending(x => x.t.IsScreen).ThenByDescending(x => x.t.IsSpeaker)
            .ThenBy(x => x.i).Select(x => x.t).FirstOrDefault();
        return first is null ? 0 : Cost(first, Lowest(first));
    }

    private static long Cost(TileDemand tile, int layer) => layer >= 0 && layer < tile.LayerRates.Count ? tile.LayerRates[layer] : 0;

    /// <summary>The smallest flowing layer (0 when nothing has been measured yet: the tile is free until it is).</summary>
    private static int Lowest(TileDemand tile)
    {
        for (var layer = 0; layer < tile.LayerRates.Count; layer++)
        {
            if (tile.LayerRates[layer] > 0)
            {
                return layer;
            }
        }

        return 0;
    }

    /// <summary>The highest flowing layer at or below <paramref name="wanted"/>.</summary>
    private static int Best(TileDemand tile, int wanted)
    {
        for (var layer = Math.Min(wanted, tile.LayerRates.Count - 1); layer >= 0; layer--)
        {
            if (tile.LayerRates[layer] > 0)
            {
                return layer;
            }
        }

        return Lowest(tile);
    }
}
