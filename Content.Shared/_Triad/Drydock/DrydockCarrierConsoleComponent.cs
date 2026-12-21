using Content.Shared._Triad.ShipSize;
using Robust.Shared.GameStates;

namespace Content.Shared._Triad.Drydock;

/// <summary>Shipyard console that only stores and retrieves small ships; consoles on ships get this anyway.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class DrydockCarrierConsoleComponent : Component
{
    /// <summary>Largest hull this console stores or retrieves.</summary>
    [DataField]
    public ShipSizeClass MaxShipClass = ShipSizeClass.Cutter;

    /// <summary>Smallest ship this console works on.</summary>
    [DataField]
    public ShipSizeClass MinHostClass = ShipSizeClass.Cruiser;
}
