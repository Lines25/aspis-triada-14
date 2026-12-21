using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared._Triad.ShipSize;
using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.Drydock;

/// <summary>
/// The berth half of a vessel's shipyard price, read the same way on both sides so the listing's
/// total and the purchase's charge come from one lookup.
/// </summary>
public static class DrydockVesselBerths
{
    /// <summary>The vessel's berth class from the table, false when it has no row.</summary>
    public static bool TryGetClass(IPrototypeManager prototypes, ProtoId<VesselPrototype> vesselId, out ShipSizeClass sizeClass)
    {
        if (prototypes.TryIndex(vesselId, out var vessel))
        {
            sizeClass = vessel.Category;
            return true;
        }

        sizeClass = default;
        return false;
    }

    /// <summary>The price of a berth of a class, from the <c>drydockBerthClass</c> ladder. Zero when the ladder has no entry.</summary>
    public static int BerthPrice(IPrototypeManager prototypes, ShipSizeClass sizeClass)
    {
        return prototypes.TryIndex<DrydockBerthClassPrototype>(sizeClass.ToString(), out var proto) ? proto.Price : 0;
    }

    /// <summary>The berth price for a vessel from its table row, false when the vessel has no row.</summary>
    public static bool TryGetBerthPrice(IPrototypeManager prototypes, ProtoId<VesselPrototype> vesselId, out int price)
    {
        if (TryGetClass(prototypes, vesselId, out var sizeClass))
        {
            price = BerthPrice(prototypes, sizeClass);
            return true;
        }

        price = 0;
        return false;
    }
}
