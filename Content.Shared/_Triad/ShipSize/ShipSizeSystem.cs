// SPDX-FileCopyrightText: 2026 Triad Sector
//
// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Map.Components;

namespace Content.Shared._Triad.ShipSize;

/// <summary>
/// Classifies ship hulls into a <see cref="ShipSizeClass"/> based on their built (non-empty) tile count.
/// </summary>
public sealed partial class ShipSizeSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;

    /// <summary>List of ship class size</summary>
    public static readonly IReadOnlyList<(ShipSizeClass Class, int MaxTiles)> ClassMaxTiles = new[]
    {
        (ShipSizeClass.Cutter, 96),
        (ShipSizeClass.Corvette, 192),
        (ShipSizeClass.Frigate, 384),
        (ShipSizeClass.Cruiser, 768),
        (ShipSizeClass.Capital, 1536),
    };

    /// <summary>
    /// Maps a built tile count to its <see cref="ShipSizeClass"/>.
    /// Breakpoints are inclusive on the upper bound; 0 tiles maps to <see cref="ShipSizeClass.Cutter"/>.
    /// </summary>
    public static ShipSizeClass ClassFromTileCount(int tiles)
    {
        foreach (var (sizeClass, maxTiles) in ClassMaxTiles)
        {
            if (tiles <= maxTiles)
                return sizeClass;
        }

        return ShipSizeClass.Supercapital;
    }

    /// <summary>
    /// Counts the built (non-empty) tiles on a grid.
    /// </summary>
    public int GetBuiltTileCount(Entity<MapGridComponent> grid)
    {
        return _map.GetFilledTileCount(grid);
    }

    /// <summary>
    /// Determines the <see cref="ShipSizeClass"/> of a grid from its built tile count.
    /// </summary>
    public ShipSizeClass GetSizeClass(Entity<MapGridComponent> grid)
    {
        return ClassFromTileCount(GetBuiltTileCount(grid));
    }
}
