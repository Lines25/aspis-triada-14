// Triad: drydock tab. New files in the NF namespace because they are part of the shipyard console's
// existing interface state rather than a surface of their own.
using Robust.Shared.Serialization;

namespace Content.Shared._NF.Shipyard.BUI;

/// <summary>A berth as the drydock tab shows it, and the ship in it.</summary>
[Serializable, NetSerializable]
public sealed class DrydockBerthInfo
{
    public int BerthId;

    /// <summary>The berth's size class as stored.</summary>
    public string MaxSizeClass = string.Empty;

    /// <summary>What selling this berth returns now. Zero for granted berths.</summary>
    public int SellValue;

    /// <summary>Cost to upgrade one class, or null if already the largest.</summary>
    public int? UpgradePrice;

    public string? UpgradeClass;

    public Guid? OccupantShipId;

    public string? OccupantName;

    /// <summary>The ship's stored size class.</summary>
    public string? OccupantSizeClass;

    /// <summary>The ship's state; only a stored ship can be retrieved.</summary>
    public string? OccupantState;

    /// <summary>What selling the ship pays now, or null if it has no appraisal.</summary>
    public int? OccupantSellPrice;

    /// <summary>The appraisal the sell price comes from. Null when the sell price is.</summary>
    public int? OccupantAppraisal;

    public int? OccupantRetrieveTax;

    /// <summary>When the ship is offered to someone: the offer, who it's for and the time left.</summary>
    public long? OccupantTransferId;

    public string? OccupantOfferedTo;

    public int? OccupantOfferSecondsLeft;

    public int? OccupantCharacterIndex;

    /// <summary>Character this berth belongs to, or null for a shared berth.</summary>
    public int? CharacterIndex;

    public bool NeedsTaxed = false;

    public DrydockBerthInfo(int berthId, string maxSizeClass, int sellValue, int? upgradePrice, string? upgradeClass,
        Guid? occupantShipId, string? occupantName, string? occupantSizeClass, string? occupantState, int? occupantSellPrice,
        long? occupantTransferId, string? occupantOfferedTo, int? occupantOfferSecondsLeft, int? occupantAppraisal = null,
        int? occupantTax = null, int? occupantCharacterIndex = null, bool needsTaxed = false)
    {
        OccupantAppraisal = occupantAppraisal;
        OccupantRetrieveTax = occupantTax;
        BerthId = berthId;
        MaxSizeClass = maxSizeClass;
        SellValue = sellValue;
        UpgradePrice = upgradePrice;
        UpgradeClass = upgradeClass;
        OccupantShipId = occupantShipId;
        OccupantName = occupantName;
        OccupantSizeClass = occupantSizeClass;
        OccupantState = occupantState;
        OccupantSellPrice = occupantSellPrice;
        OccupantTransferId = occupantTransferId;
        OccupantOfferedTo = occupantOfferedTo;
        OccupantOfferSecondsLeft = occupantOfferSecondsLeft;
        OccupantCharacterIndex = occupantCharacterIndex;
        NeedsTaxed = needsTaxed;
    }
}

/// <summary>
/// The ship on the inserted card's deed and where it can go. Null when the card has no deed.
/// </summary>
[Serializable, NetSerializable]
public sealed class DrydockDeedShipInfo(string name, string? sizeClass, int? minutesOut,
    int? defaultBerthId, List<int> fittingBerthIds, bool docked, int tooLargeTiles = 0,
    int maxTiles = 0, bool gridHasConsole = false)
{
    public string Name = name;

    public string? SizeClass = sizeClass;

    /// <summary>Minutes since the ship was retrieved, or null if it has never been stored.</summary>
    public int? MinutesOut = minutesOut;

    /// <summary>
    /// Berth a plain Store uses: the ship's last berth if free and it fits, otherwise the smallest
    /// that fits. Null disables Store.
    /// </summary>
    public int? DefaultBerthId = defaultBerthId;

    /// <summary>Every free berth the ship fits, for the Store dropdown.</summary>
    public List<int> FittingBerthIds = fittingBerthIds;

    /// <summary>Whether the ship is docked to this console's station. Store needs it.</summary>
    public bool Docked = docked;

    /// <summary>Built tiles over the store cap, or 0 when the ship is within it. Store needs 0.</summary>
    public int TooLargeTiles = tooLargeTiles;

    public int MaxTiles = maxTiles;

    /// <summary>If this ship is the grid that the carrier console is on.</summary>
    public bool GridHasConsole = gridHasConsole;
}

/// <summary>
/// A ship of the operator's that is out in the world, so its deed can be moved onto the inserted
/// card.
/// </summary>
[Serializable, NetSerializable]
public sealed class DrydockReissueShipInfo
{
    public NetEntity Ship;
    public string Name = string.Empty;
    public string? SizeClass;

    public DrydockReissueShipInfo(NetEntity ship, string name, string? sizeClass)
    {
        Ship = ship;
        Name = name;
        SizeClass = sizeClass;
    }
}

/// <summary>A transfer offer to the operator, shown as an alert on their tab.</summary>
[Serializable, NetSerializable]
public sealed class DrydockTransferOfferInfo
{
    public long TransferId;
    public Guid ShipId;
    public string ShipName = string.Empty;
    public string? SizeClass;
    public string OfferedBy = string.Empty;
    public Guid OfferedByUserId;

    /// <summary>Berth the ship lands in if accepted now, or null if none fits.</summary>
    public int? LandsInBerthId;

    /// <summary>Seconds left on the offer, the same on every console.</summary>
    public int SecondsLeft;

    public DrydockTransferOfferInfo(long transferId, Guid shipId, string shipName, string? sizeClass, string offeredBy, Guid offeredByUserId, int? landsInBerthId, int secondsLeft)
    {
        TransferId = transferId;
        ShipId = shipId;
        ShipName = shipName;
        SizeClass = sizeClass;
        OfferedBy = offeredBy;
        OfferedByUserId = offeredByUserId;
        LandsInBerthId = landsInBerthId;
        SecondsLeft = secondsLeft;
    }
}

/// <summary>
/// An online captain for the transfer picker, with their free berth classes to grey out ones with
/// no room.
/// </summary>
[Serializable, NetSerializable]
public sealed class DrydockCaptainInfo
{
    public Guid UserId;
    public string Name = string.Empty;
    public List<string> FreeBerthClasses = new();

    public DrydockCaptainInfo(Guid userId, string name, List<string> freeBerthClasses)
    {
        UserId = userId;
        Name = name;
        FreeBerthClasses = freeBerthClasses;
    }
}
