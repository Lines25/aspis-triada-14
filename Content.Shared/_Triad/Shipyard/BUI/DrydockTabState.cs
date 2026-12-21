// Triad: drydock tab. New file in the NF namespace because it is part of the shipyard console's
// existing interface state rather than a surface of its own.
using Robust.Shared.Serialization;

namespace Content.Shared._NF.Shipyard.BUI;

/// <summary>Triad: everything the drydock tab shows.</summary>
[Serializable, NetSerializable]
public sealed record DrydockTabState
{
    /// <summary>Whether the drydock tab is shown at all.</summary>
    public bool DrydockEnabled;

    public List<StoredShipInfo> StoredShips;

    /// <summary>The operator's berths and the ships in them.</summary>
    public List<DrydockBerthInfo> Berths;

    /// <summary>Berth price per size class.</summary>
    public Dictionary<string, int> BerthPrices;

    /// <summary>Offers made to the operator, soonest deadline first.</summary>
    public List<DrydockTransferOfferInfo> TransferOffers;

    /// <summary>Captains online now, for the transfer picker.</summary>
    public List<DrydockCaptainInfo> Captains;

    /// <summary>
    /// Owner of the ship on the inserted card's deed. The tab is locked when it isn't the operator.
    /// </summary>
    public Guid? DeedOwnerUserId;

    /// <summary>The ship on the inserted card's deed and the berths it can go into.</summary>
    public DrydockDeedShipInfo? DeedShip;

    /// <summary>Transfer offer length in minutes, for the transfer prompt.</summary>
    public int TransferOfferMinutes;

    /// <summary>Legacy saves on this client the server will accept.</summary>
    public List<DrydockImportShipInfo> ImportableShips = new();

    public bool ImportEnabled;

    /// <summary>The operator's impounded ships.</summary>
    public List<DrydockImpoundedShipInfo> ImpoundedShips = new();

    /// <summary>
    /// Progress of the store or retrieve running here, or null. Lets a console reopened mid-store
    /// show progress.
    /// </summary>
    public int? StoreProgressPercent;

    /// <summary>
    /// Whether the operator is barred from the drydock (voucher roles such as TDF and TFA).
    /// </summary>
    public bool DrydockOperatorBarred;

    /// <summary>
    /// The operator's civilian ships out in the world. Buying or retrieving another is blocked
    /// while any are out.
    /// </summary>
    public List<DrydockReissueShipInfo> ShipsOut = new();

    /// <summary>Whether the inserted card can take a moved deed: an ID card without one.</summary>
    public bool CanReissueToCard;

    /// <summary>What the footer's sell button does with the deed on the inserted card.</summary>
    public ShipyardDeedSale DeedSale;

    /// <summary>Berth classes the operator's character owns, counted by its limits.</summary>
    public List<string> OwnBerthClasses = new();

    /// <summary>Seconds until the operator's account can retrieve again, or null if it can now.</summary>
    public int? RetrieveCooldownSecondsLeft;

    /// <summary>Whether this console is a carrier drydock.</summary>
    public bool CarrierDrydock;

    /// <summary>Largest hull class a carrier drydock stores or retrieves.</summary>
    public string? CarrierMaxClass;

    /// <summary>Smallest ship a carrier drydock works on.</summary>
    public string? CarrierMinHostClass;

    /// <summary>Whether the carrier's own ship is below <see cref="CarrierMinHostClass"/>.</summary>
    public bool CarrierHostTooSmall;

    /// <summary>Stored ships this carrier can retrieve.</summary>
    public List<Guid> CarrierShips = new();

    /// <summary>Whether this carrier can store the ship on the inserted deed.</summary>
    public bool CarrierTakesDeedShip;

    public DrydockTabState(
        bool drydockEnabled,
        List<StoredShipInfo> storedShips,
        List<DrydockBerthInfo> berths,
        Dictionary<string, int> berthPrices,
        List<DrydockTransferOfferInfo> transferOffers,
        List<DrydockCaptainInfo> captains,
        Guid? deedOwnerUserId,
        DrydockDeedShipInfo? deedShip,
        int transferOfferMinutes)
    {
        DrydockEnabled = drydockEnabled;
        StoredShips = storedShips;
        Berths = berths;
        BerthPrices = berthPrices;
        TransferOffers = transferOffers;
        Captains = captains;
        DeedOwnerUserId = deedOwnerUserId;
        DeedShip = deedShip;
        TransferOfferMinutes = transferOfferMinutes;
    }

    /// <summary>The tab before anything has been loaded.</summary>
    public static readonly DrydockTabState Empty = new(
        drydockEnabled: false,
        storedShips: new(),
        berths: new(),
        berthPrices: new(),
        transferOffers: new(),
        captains: new(),
        deedOwnerUserId: null,
        deedShip: null,
        transferOfferMinutes: 0);
}

/// <summary>Triad: what the footer's sell button does with the deed on the inserted card.</summary>
[Serializable, NetSerializable]
public enum ShipyardDeedSale : byte
{
    /// <summary>No deed to a live ship; the button is greyed.</summary>
    None = 0,

    /// <summary>Sells the ship: never loaded, not storable in the drydock, or the drydock is off.</summary>
    Sell = 1,

    /// <summary>A voucher ship: returned for nothing and the voucher is used up.</summary>
    Return = 2,

    /// <summary>A civilian ship with the drydock on: store it, then sell it from the drydock tab.</summary>
    StoreFirst = 3,
}
