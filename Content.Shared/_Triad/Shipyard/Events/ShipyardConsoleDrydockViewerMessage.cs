using Content.Shared._NF.Shipyard.BUI;
using Robust.Shared.Serialization;

namespace Content.Shared._NF.Shipyard.Events;

[Serializable, NetSerializable]
public sealed class ShipyardConsoleDrydockViewerMessage(DrydockTabState drydock, int balance) : BoundUserInterfaceMessage
{
    public readonly DrydockTabState Drydock = drydock;

    public readonly int Balance = balance;
}
