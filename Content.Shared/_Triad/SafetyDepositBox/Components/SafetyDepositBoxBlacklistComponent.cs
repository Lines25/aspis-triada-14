using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.SafetyDepositBox.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class SafetyDepositBoxBlacklistComponent : Component
{
    /// <summary>
    /// This item is 'printed out' of the safety deposit whenever a box with this blacklisted item is retrieved.
    /// </summary>
    [DataField]
    public EntProtoId? PrintOut;
}
