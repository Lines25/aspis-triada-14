using Content.Shared._Triad.Drydock;
using Robust.Shared.Serialization;

namespace Content.Shared._Triad.CartridgeLoader.Cartridges;

[Serializable, NetSerializable]
public sealed class ShuttleStatisticsUiState : BoundUserInterfaceState
{
    public readonly List<ShuttleStatisticsActiveShip> ActiveShips;
    public readonly List<ShuttleStatisticsStoredShip> StoredShips;

    /// <summary>How many ships can be out at once; 0 is no limit.</summary>
    public readonly int MaxShipsOut;

    /// <summary>Largest ship, in tiles, that can be stored; 0 is no limit.</summary>
    public readonly int MaxShipTiles;

    public readonly int BerthsFilled;
    public readonly int BerthsOwned;
    public readonly bool DrydockEnabled;

    public ShuttleStatisticsUiState(
        List<ShuttleStatisticsActiveShip> activeShips,
        List<ShuttleStatisticsStoredShip> storedShips,
        int maxShipsOut,
        int maxShipTiles,
        int berthsFilled,
        int berthsOwned,
        bool drydockEnabled)
    {
        ActiveShips = activeShips;
        StoredShips = storedShips;
        MaxShipsOut = maxShipsOut;
        MaxShipTiles = maxShipTiles;
        BerthsFilled = berthsFilled;
        BerthsOwned = berthsOwned;
        DrydockEnabled = drydockEnabled;
    }
}

/// <summary>A ship the player has out in space.</summary>
[Serializable, NetSerializable]
public sealed record ShuttleStatisticsActiveShip(
    string Name,
    string SizeClass,
    int Tiles,
    int Width,
    int Height,
    // Null if the ship has never been stored.
    int? MinutesOut,
    bool Storing,
    bool OnIdCard);

/// <summary>A ship the character has in the drydock.</summary>
[Serializable, NetSerializable]
public sealed record ShuttleStatisticsStoredShip(
    string Name,
    string? SizeClass,
    DrydockRegistryStatus Status,
    bool TransferPending,
    int? BerthId);
