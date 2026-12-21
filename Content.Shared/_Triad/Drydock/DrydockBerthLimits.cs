using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared._Triad.ShipSize;
using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.Drydock;

public enum DrydockBerthLimitHit : byte
{
    None,
    Total,
    Class,
}

/// <summary>A character's berth limits: a total (0 or less means none) and one per class.</summary>
public sealed record DrydockBerthCaps(int Total, Func<ShipSizeClass, int?> PerClass);

/// <summary>
/// Berth limit checks shared by the console UI and the server. Only increases are refused, so a
/// character already over a limit keeps its berths.
/// </summary>
public static class DrydockBerthLimits
{
    public static int? ClassLimit(IPrototypeManager prototypes, ShipSizeClass sizeClass)
    {
        return prototypes.TryIndex<DrydockBerthClassPrototype>(sizeClass.ToString(), out var proto) ? proto.MaxPerCharacter : null;
    }

    public static DrydockBerthCaps Caps(IPrototypeManager prototypes, int total)
    {
        return new DrydockBerthCaps(total, c => ClassLimit(prototypes, c));
    }

    /// <param name="ownedClasses">The max class of every berth the character owns, shared berths excluded.</param>
    /// <param name="adding">The class the change adds.</param>
    /// <param name="removing">The class the change takes away, for an upgrade.</param>
    public static DrydockBerthLimitHit Check(
        DrydockBerthCaps caps,
        IReadOnlyCollection<string> ownedClasses,
        ShipSizeClass adding,
        ShipSizeClass? removing = null)
    {
        var total = ownedClasses.Count;
        var newTotal = total + 1 - (removing != null ? 1 : 0);
        if (caps.Total > 0 && newTotal > caps.Total && newTotal > total)
            return DrydockBerthLimitHit.Total;

        if (caps.PerClass(adding) is { } classLimit && removing != adding)
        {
            var count = ownedClasses.Count(c => ShipSizeRules.TryParseClass(c, out var owned) && owned == adding);
            if (count + 1 > classLimit)
                return DrydockBerthLimitHit.Class;
        }

        return DrydockBerthLimitHit.None;
    }
}
