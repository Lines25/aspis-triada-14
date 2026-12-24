// Triad: drydock tab. The berth, transfer, sale, rename, move, impound and deed messages, beside
// the store and retrieve ones. Buying a berth names only a size class. Every other message names
// what it acts on by something the server sent (a ship, berth or transfer id, or the ship entity
// for a deed reissue), and the server checks the sending account may act on it before anything
// else; a message that fails that check is refused and written to the timeline.
using Robust.Shared.Serialization;

namespace Content.Shared._NF.Shipyard.Events;

/// <summary>Buys a berth of this size class for the operator's character.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleBuyBerthMessage : BoundUserInterfaceMessage
{
    public readonly string SizeClass;

    public ShipyardConsoleBuyBerthMessage(string sizeClass)
    {
        SizeClass = sizeClass;
    }
}

/// <summary>Sells one of the operator's empty berths.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleSellBerthMessage : BoundUserInterfaceMessage
{
    public readonly int BerthId;

    public ShipyardConsoleSellBerthMessage(int berthId)
    {
        BerthId = berthId;
    }
}

/// <summary>Upgrades a berth to the next class, paying the difference.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleUpgradeBerthMessage : BoundUserInterfaceMessage
{
    public readonly int BerthId;

    public ShipyardConsoleUpgradeBerthMessage(int berthId)
    {
        BerthId = berthId;
    }
}

/// <summary>
/// Offers a stored ship to another player. They must be online and have a free berth that fits. The
/// ship is held until they answer or the offer expires.
/// </summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleOfferTransferMessage : BoundUserInterfaceMessage
{
    public readonly Guid ShipId;
    public readonly Guid RecipientUserId;

    public ShipyardConsoleOfferTransferMessage(Guid shipId, Guid recipientUserId)
    {
        ShipId = shipId;
        RecipientUserId = recipientUserId;
    }
}

/// <summary>Withdraws a pending offer.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleCancelTransferMessage : BoundUserInterfaceMessage
{
    public readonly long TransferId;

    public ShipyardConsoleCancelTransferMessage(long transferId)
    {
        TransferId = transferId;
    }
}

/// <summary>Accepts an offer into a free berth that fits.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleAcceptTransferMessage : BoundUserInterfaceMessage
{
    public readonly long TransferId;

    public ShipyardConsoleAcceptTransferMessage(long transferId)
    {
        TransferId = transferId;
    }
}

/// <summary>Declines an offer.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleDeclineTransferMessage : BoundUserInterfaceMessage
{
    public readonly long TransferId;

    public ShipyardConsoleDeclineTransferMessage(long transferId)
    {
        TransferId = transferId;
    }
}

/// <summary>Sells a stored ship.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleSellStoredShipMessage : BoundUserInterfaceMessage
{
    public readonly Guid ShipId;

    public ShipyardConsoleSellStoredShipMessage(Guid shipId)
    {
        ShipId = shipId;
    }
}

/// <summary>Renames a stored ship. Applies to hull and deed on the next retrieve.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleRenameStoredShipMessage : BoundUserInterfaceMessage
{
    public readonly Guid ShipId;
    public readonly string NewName;

    public ShipyardConsoleRenameStoredShipMessage(Guid shipId, string newName)
    {
        ShipId = shipId;
        NewName = newName;
    }
}

/// <summary>Moves a stored ship to another empty berth of the operator's that fits.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleMoveStoredShipMessage : BoundUserInterfaceMessage
{
    public readonly Guid ShipId;
    public readonly int BerthId;

    public ShipyardConsoleMoveStoredShipMessage(Guid shipId, int berthId)
    {
        ShipId = shipId;
        BerthId = berthId;
    }
}

/// <summary>Pays the impound fee and takes the ship back into one of the owner's berths.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleRedeemImpoundMessage : BoundUserInterfaceMessage
{
    public readonly Guid ShipId;
    public readonly int BerthId;

    public ShipyardConsoleRedeemImpoundMessage(Guid shipId, int berthId)
    {
        ShipId = shipId;
        BerthId = berthId;
    }
}

/// <summary>Gives up an impounded ship instead of paying.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleAbandonShipMessage : BoundUserInterfaceMessage
{
    public readonly Guid ShipId;

    public ShipyardConsoleAbandonShipMessage(Guid shipId)
    {
        ShipId = shipId;
    }
}

/// <summary>Moves a ship's deed onto the ID card in the slot and removes it from every other card.</summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleReissueDeedMessage : BoundUserInterfaceMessage
{
    public readonly NetEntity Ship;

    public ShipyardConsoleReissueDeedMessage(NetEntity ship)
    {
        Ship = ship;
    }
}
