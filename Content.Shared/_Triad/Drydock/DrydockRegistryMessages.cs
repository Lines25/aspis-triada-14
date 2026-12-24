using System;
using System.Collections.Generic;
using Robust.Shared.Serialization;

namespace Content.Shared._Triad.Drydock;

/// <summary>Where a filed ship is, as shown to players.</summary>
[Serializable, NetSerializable]
public enum DrydockRegistryStatus : byte
{
    Stored,
    Impounded,
}

/// <summary>One character on the shuttle records console's drydock list. Never names an account.</summary>
[Serializable, NetSerializable]
public sealed record DrydockRegistryCharacter(
    string Name,
    List<DrydockRegistryActiveShip> ActiveShips,
    List<DrydockRegistryBerth> Berths,
    List<DrydockRegistryImpound> Impounds);

[Serializable, NetSerializable]
public sealed record DrydockRegistryActiveShip(string Name, string SizeClass, bool Storing);

[Serializable, NetSerializable]
public sealed record DrydockRegistryBerth(
    int BerthId,
    string MaxSizeClass,
    // Null while the berth is empty.
    string? ShipName,
    string? ShipClass,
    bool TransferPending);

[Serializable, NetSerializable]
public sealed record DrydockRegistryImpound(string ShipName, int Fee, string? Reason);

[Serializable, NetSerializable]
public sealed class DrydockRegistryRequestMessage : BoundUserInterfaceMessage;

/// <summary>The list, sent only to the viewer who asked for it.</summary>
[Serializable, NetSerializable]
public sealed class DrydockRegistryListMessage : BoundUserInterfaceMessage
{
    public readonly List<DrydockRegistryCharacter> Characters;

    /// <summary>Ships a player can have out at once. 0 means unlimited.</summary>
    public readonly int MaxShipsOut;

    public DrydockRegistryListMessage(List<DrydockRegistryCharacter> characters, int maxShipsOut)
    {
        Characters = characters;
        MaxShipsOut = maxShipsOut;
    }
}
