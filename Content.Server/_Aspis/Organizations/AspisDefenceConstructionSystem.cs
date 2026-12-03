using System;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.Server._Aspis.Organizations;

/// <summary>Only the authored fortress grid has this restriction. Other maps remain untouched.</summary>
public sealed class AspisDefenceConstructionSystem : EntitySystem
{
    public bool Blocks(EntityCoordinates coordinates, string prototype)
    {
        if (TerminatingOrDeleted(coordinates.EntityId)) return false;
        var entity = coordinates.EntityId;
        var grid = HasComp<AspisDefenceFortressComponent>(entity) ? entity : Transform(entity).GridUid;
        if (grid is not { } fortress || !HasComp<AspisDefenceFortressComponent>(fortress)) return false;
        return IsForbidden(prototype);
    }

    // Explicitly allow wall-mounted equipment; only wall/window construction is restricted.
    public static bool IsForbidden(string prototype) =>
        (prototype.StartsWith("Wall", StringComparison.OrdinalIgnoreCase) &&
         !prototype.StartsWith("Wallmount", StringComparison.OrdinalIgnoreCase) &&
         !prototype.StartsWith("WallLight", StringComparison.OrdinalIgnoreCase)) ||
        prototype.Contains("Window", StringComparison.OrdinalIgnoreCase);
}
