using System.Linq;
using Content.Server._NF.Shipyard.Components;
using Content.Server._NF.ShuttleRecords.Components;
using Content.Server._Triad.Drydock;
using Content.Server.Access.Systems;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.ShuttleRecords;
using Content.Shared._NF.ShuttleRecords.Components;
using Content.Shared._Triad.Shipyard.Save;
using Content.Shared.Access.Components;

namespace Content.Server._NF.ShuttleRecords;

public sealed partial class ShuttleRecordsSystem
{
    [Dependency] private AccessSystem _cardAccess = default!;

    private void UpdateActive(SectorShuttleRecordsComponent records)
    {
        foreach (var record in records.ShuttleRecords.Values)
            record.Active = TryGetEntity(record.EntityUid, out var ship) && !TerminatingOrDeleted(ship.Value);
    }

    /// <summary>Why this deed can't go on this card, or null if it can.</summary>
    private string? DeedRefusal(NetEntity shipNet, EntityUid card)
    {
        if (!HasComp<IdCardComponent>(card) || HasComp<ShipyardVoucherComponent>(card))
            return "shuttle-records-no-idcard";

        if (!TryGetEntity(shipNet, out var ship) || TerminatingOrDeleted(ship.Value))
            return "shuttle-records-ship-gone";

        if (HasComp<DrydockInProgressComponent>(ship))
            return "shuttle-records-ship-storing";

        // A deed to a ship that no longer exists is overwritten.
        if (TryComp<ShuttleDeedComponent>(card, out var cardDeed) && Exists(cardDeed.ShuttleUid))
            return "shuttle-records-card-has-deed";

        return null;
    }

    private void FinishDeed(ShuttleRecordsConsoleComponent component, ShuttleRecord record, EntityUid card)
    {
        if (!TryGetEntity(record.EntityUid, out var ship)
            || !TryComp<ShuttleDeedComponent>(ship, out var shipDeed)
            || !TryComp<ShuttleDeedComponent>(card, out var cardDeed))
        {
            return;
        }

        cardDeed.LoadedFromSave = shipDeed.LoadedFromSave;
        cardDeed.PurchaseVoucherUid = null;
        cardDeed.DeedHolder = card;
        Dirty(card, cardDeed);

        if (TryComp<AccessComponent>(card, out var access))
            _cardAccess.TrySetTags(card, access.Tags.Union(component.NewAccessLevels).ToList(), access);
    }
}
