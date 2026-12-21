using Content.Client._NF.ShuttleRecords.UI;
using Content.Shared._NF.ShuttleRecords;
using Content.Shared._NF.ShuttleRecords.Components;
using Content.Shared._NF.ShuttleRecords.Events;
using Content.Shared._Triad.Drydock; // Triad
using Content.Shared.Containers.ItemSlots;
using Robust.Client.UserInterface;

namespace Content.Client._NF.ShuttleRecords.BUI;

public sealed class ShuttleRecordsConsoleBoundUserInterface(
    EntityUid owner,
    Enum uiKey
) : BoundUserInterface(owner, uiKey)
{
    private ShuttleRecordsWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<ShuttleRecordsWindow>();
        _window.OnCopyDeed += CopyDeed;
        _window.OnDrydockRequested += () => SendMessage(new DrydockRegistryRequestMessage()); // Triad
        _window.TargetIdButton.OnPressed += _ => SendMessage(new ItemSlotButtonPressedEvent(ShuttleRecordsConsoleComponent.TargetIdCardSlotId));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (_window == null || state is not ShuttleRecordsConsoleInterfaceState shuttleRecordsConsoleInterfaceState)
            return;

        _window?.UpdateState(shuttleRecordsConsoleInterfaceState);
    }

    // Triad start
    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is DrydockRegistryListMessage list)
            _window?.Drydock.ShowList(list);
    }
    // Triad end

    private void CopyDeed(ShuttleRecord shuttleRecord)
    {
        SendMessage(new CopyDeedMessage(shuttleRecord.EntityUid));
    }

}
