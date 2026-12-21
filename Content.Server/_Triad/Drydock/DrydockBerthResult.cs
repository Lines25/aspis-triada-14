using Content.Server.Database;

namespace Content.Server._Triad.Drydock;

/// <summary>Result of any berth operation. Each refusal has its own error message.</summary>
public enum DrydockBerthResult : byte
{
    Success,

    /// <summary>No free berth. Buy one.</summary>
    NoBerth,

    /// <summary>No free berth is big enough. Upgrade or buy a bigger one.</summary>
    BerthTooSmall,

    /// <summary>The berth already holds a ship.</summary>
    BerthOccupied,

    /// <summary>The berth or ship doesn't exist or isn't yours.</summary>
    NotFound,

    /// <summary>The ship isn't in a state this operation accepts.</summary>
    WrongState,

    /// <summary>Another write took the same berth first. Nothing changed; safe to retry.</summary>
    Conflict,

    /// <summary>The character is at its berth limit.</summary>
    BerthLimit,

    /// <summary>The character is at its limit for this berth class.</summary>
    BerthClassLimit,
}

/// <summary>Result of filing a revision: outcome, revision number and berth.</summary>
public sealed record DrydockFileResult(DrydockBerthResult Outcome, int Revision, int? BerthId);

/// <summary>A berth and the ship in it, if any.</summary>
public sealed record DrydockBerthSlot(DrydockBerth Berth, DrydockShip? Occupant);
