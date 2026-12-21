using Content.Client._NF.Shipyard.UI;
using Content.Shared.Containers.ItemSlots;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Shipyard.Events;
using static Robust.Client.UserInterface.Controls.BaseButton;
using Robust.Client.UserInterface;
using Content.Client._Triad.ShipPreview.UI; // Triad
using Content.Client._Triad.Shipyard.Save; // Triad
using Content.Shared._NF.Shipyard.Components; // Triad
using Robust.Client.UserInterface.Controls;
using Robust.Client.Player;
using Content.Client._Triad.Shipyard.UI; // Triad

namespace Content.Client._NF.Shipyard.BUI;

public sealed partial class ShipyardConsoleBoundUserInterface : BoundUserInterface
{
    [Dependency] private IPlayerManager _player = default!; // Triad
    [Dependency] private ShipFileManagementSystem _shipFileManagementSystem = default!;

    private ISawmill _sawmill = default!;

    private ShipyardConsoleMenu? _menu;
    private ShipyardRulesPopup? _rulesWindow;
    private ShipPreviewWindow? _previewWindow; // Triad

    public int Balance { get; private set; }

    public int? ShipSellValue { get; private set; }

    public ShipyardConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
        _sawmill = Logger.GetSawmill("shipyard_console_bui"); // Triad
    }

    protected override void Open()
    {
        base.Open();
        _menu = this.CreateWindow<ShipyardConsoleMenu>();
        // Disable the NFSD popup for now.
        // var rules = new FormattedMessage();
        // _rulesWindow = new ShipyardRulesPopup(this);
        _menu.OpenCentered();
        // if (ShipyardConsoleUiKey.Security == (ShipyardConsoleUiKey) UiKey)
        // {
        //     rules.AddText(Loc.GetString($"shipyard-rules-default1"));
        //     rules.PushNewline();
        //     rules.AddText(Loc.GetString($"shipyard-rules-default2"));
        //     _rulesWindow.ShipRules.SetMessage(rules);
        //     _rulesWindow.OpenCentered();
        // }
        _menu.OnClose += Close;
        _menu.OnOrderApproved += ApproveOrder;
        _menu.OnPreviewShip += PreviewShip; // Triad
        _menu.OnSellShip += SellShip;
        // _menu.OnUnassignDeed += UnassignDeed; // Triad: removed with the Unassign button
        // _menu.OnRenameShip += RenameShip; // Triad: removed with the footer Rename
        // Triad: drydock tab
        _menu.LocalUserId = _player.LocalSession?.UserId.UserId;
        _menu.OnStore += (berthId, clean) => SendMessage(new ShipyardConsoleStoreMessage(berthId, clean));
        _menu.OnRetrieve += shipId => SendMessage(new ShipyardConsoleRetrieveMessage(shipId));
        _menu.OnImport += ImportLegacyShip; // Triad: legacy import

        // Triad: drydock
        _menu.OnBuyBerth += sizeClass => SendMessage(new ShipyardConsoleBuyBerthMessage(sizeClass));
        _menu.OnSellBerth += berthId => SendMessage(new ShipyardConsoleSellBerthMessage(berthId));
        _menu.OnUpgradeBerth += berthId => SendMessage(new ShipyardConsoleUpgradeBerthMessage(berthId));
        _menu.OnOfferTransfer += (shipId, recipient) => SendMessage(new ShipyardConsoleOfferTransferMessage(shipId, recipient));
        _menu.OnCancelTransfer += transferId => SendMessage(new ShipyardConsoleCancelTransferMessage(transferId));
        _menu.OnAcceptTransfer += transferId => SendMessage(new ShipyardConsoleAcceptTransferMessage(transferId));
        _menu.OnDeclineTransfer += transferId => SendMessage(new ShipyardConsoleDeclineTransferMessage(transferId));
        _menu.OnSellStoredShip += shipId => SendMessage(new ShipyardConsoleSellStoredShipMessage(shipId));
        _menu.OnRenameStoredShip += (shipId, name) => SendMessage(new ShipyardConsoleRenameStoredShipMessage(shipId, name));
        _menu.OnMoveStoredShip += (shipId, berthId) => SendMessage(new ShipyardConsoleMoveStoredShipMessage(shipId, berthId));
        _menu.OnRedeemImpound += (shipId, berthId) => SendMessage(new ShipyardConsoleRedeemImpoundMessage(shipId, berthId));
        _menu.OnAbandonShip += shipId => SendMessage(new ShipyardConsoleAbandonShipMessage(shipId));
        _menu.OnReissueDeed += ship => SendMessage(new ShipyardConsoleReissueDeedMessage(ship)); // Triad: deed reissue
        var targetIdButton = _menu.FindControl<Button>("TargetIdButton");
        if (targetIdButton != null)
            targetIdButton.OnPressed += _ => SendMessage(new ItemSlotButtonPressedEvent("ShipyardConsole-targetId"));

    }

    /// <summary>Triad: asks for confirmation, then sends the legacy ship file to import.</summary>
    private void ImportLegacyShip(string fileId, string shipName)
    {
        var prompt = new DrydockConfirmPrompt(
            Loc.GetString("shipyard-console-import-prompt-title", ("ship", shipName)),
            Loc.GetString("shipyard-console-import-prompt-body", ("ship", shipName)),
            Loc.GetString("shipyard-console-import-button"),
            () =>
            {
                var yaml = _shipFileManagementSystem.ReadShipFile(fileId);
                if (yaml == null)
                {
                    _sawmill.Error($"Could not read '{fileId}' to import it.");
                    return;
                }

                // The server only retires a file the client vouched for, the same gate the old load
                // path used.
                ShipFileManagementSystem.MarkShipPathAsDeletable(fileId);

                // Lock the rows here rather than on the press: up to this point the prompt could
                // still be cancelled, and nothing had been sent to lock the console for.
                _menu?.BeginImportFeedback(fileId);
                SendMessage(new ShipyardConsoleImportMessage(fileId, yaml));
            });

        prompt.OpenCentered();
    }

    private void Populate(List<string> availablePrototypes, List<string> unavailablePrototypes, bool freeListings, bool validId)
    {
        if (_menu == null)
            return;

        _menu.PopulateProducts(availablePrototypes, unavailablePrototypes, freeListings, validId);
        _menu.PopulateCategories(availablePrototypes, unavailablePrototypes);
        _menu.PopulateClasses(availablePrototypes, unavailablePrototypes);
        _menu.PopulateEngines(availablePrototypes, unavailablePrototypes);
    }

    private ShipyardConsoleInterfaceState? _sharedState;
    private ShipyardConsoleDrydockViewerMessage? _viewerState;

    /// <summary>Triad: progress updates for a store or retrieve, and this player's drydock tab.</summary>
    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        switch (message)
        {
            case ShipyardConsoleImportManifestRequestMessage:
                SendMessage(new ShipyardConsoleImportManifestMessage(_shipFileManagementSystem.BuildImportManifest()));
                break;
            case ShipyardConsoleDrydockProgressMessage progress:
                _menu?.SetDrydockProgress(progress.Kind, progress.Percent);
                break;
            case ShipyardConsoleDrydockViewerMessage viewer:
                _viewerState = viewer;
                if (_sharedState != null)
                    ApplyState(_sharedState);
                break;
        }
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (state is not ShipyardConsoleInterfaceState cState)
            return;

        _sharedState = cState; // Triad
        Populate(cState.ShipyardPrototypes.available, cState.ShipyardPrototypes.unavailable, cState.FreeListings, cState.IsTargetIdPresent);
        ApplyState(cState); // Triad
    }

    private void ApplyState(ShipyardConsoleInterfaceState shared)
    {
        var state = shared;
        if (_viewerState is { } viewer)
        {
            state = new ShipyardConsoleInterfaceState(
                viewer.Balance,
                shared.AccessGranted,
                shared.ShipDeedTitle,
                shared.ShipSellValue,
                shared.IsTargetIdPresent,
                shared.UiKey,
                shared.ShipyardPrototypes,
                shared.ShipyardName,
                shared.FreeListings,
                shared.SellRate)
            {
                Drydock = viewer.Drydock,
            };
        }

        Balance = state.Balance;
        ShipSellValue = state.ShipSellValue;
        _menu?.UpdateState(state);
    }

    private void ApproveOrder(ButtonEventArgs args)
    {
        if (args.Button.Parent?.Parent is not VesselRow row || row.Vessel == null)
        {
            return;
        }

        var vesselId = row.Vessel.ID;
        SendMessage(new ShipyardConsolePurchaseMessage(vesselId));
    }

    // Triad - start
    private void PreviewShip(ButtonEventArgs args)
    {
        if (args.Button.Parent?.Parent is not VesselRow { Vessel: { } vessel })
            return;

        if (_previewWindow is not { IsOpen: true })
        {
            _previewWindow = ShipPreviewWindow.OpenFor(vessel);
            return;
        }

        _previewWindow.ShowVessel(vessel);
        _previewWindow.MoveToFront();
    }
    // Triad - end

    private void SellShip(ButtonEventArgs args)
    {
        //reserved for a sanity check, but im not sure what since we check all the important stuffs on server already
        SendMessage(new ShipyardConsoleSellMessage());
    }

    // Triad: removed with the Unassign button
    // private void UnassignDeed(ButtonEventArgs args)
    // {
    //     SendMessage(new ShipyardConsoleUnassignDeedMessage());
    // }

    // Triad: removed with the footer Rename
    // private void RenameShip(string newName)
    // {
    //     SendMessage(new ShipyardConsoleRenameMessage(newName));
    // }

}
