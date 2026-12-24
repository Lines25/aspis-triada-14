using Content.Client._Triad.Shipyard.UI;
using Content.Shared._NF.Shipyard.BUI;
using System.Linq;

namespace Content.Client._NF.Shipyard.UI;

public sealed partial class ShipyardConsoleMenu
{
    /// <summary>Seconds of retrieve cooldown left as of the last state</summary>
    private int? _retrieveCooldownSeconds;

    private int? RetrieveCooldownLeft()
    {
        var left = _retrieveCooldownSeconds - (int)_sinceState;
        return left > 0 ? left : null;
    }

    private void DrawRetrieveButton()
    {
        var cooldown = RetrieveCooldownLeft();
        if (cooldown == null)
            _retrieveCooldownSeconds = null;

        RetrieveButton.Disabled = _retrieve.Active || _operationRunning || cooldown != null || _reachesMaxShips;
        RetrieveButton.Text = cooldown is { } left
            ? Loc.GetString("shipyard-console-retrieve-cooldown-button", ("time", DrydockText.Left(left)))
            : Loc.GetString("shipyard-console-retrieve-button");
        RetrieveButton.ToolTip = cooldown != null ? Loc.GetString("shipyard-console-retrieve-cooldown-tooltip") : null;

        if (_reachesMaxShips)
            RetrieveButton.ToolTip = Loc.GetString("shipyard-console-purchase-ship-out");
    }

    /// <summary>Carrier drydock state from the last update.</summary>
    private bool _carrier;
    private string? _carrierMaxClass;
    private string? _carrierMinHostClass;
    private bool _carrierHostTooSmall;
    private HashSet<Guid> _carrierShips = new();
    private bool _carrierTakesDeedShip;

    private void ApplyCarrier(DrydockTabState drydock)
    {
        _carrier = drydock.CarrierDrydock;
        _carrierMaxClass = drydock.CarrierMaxClass;
        _carrierMinHostClass = drydock.CarrierMinHostClass;
        _carrierHostTooSmall = drydock.CarrierHostTooSmall;
        _carrierShips = drydock.CarrierShips.ToHashSet();
        _carrierTakesDeedShip = drydock.CarrierTakesDeedShip;

        CarrierBanner.Visible = _carrier;
        if (_carrier)
        {
            CarrierBanner.Text = _carrierHostTooSmall
                ? Loc.GetString("shipyard-console-carrier-host-note", ("min", DrydockText.Class(_carrierMinHostClass)))
                : Loc.GetString("shipyard-console-carrier-banner", ("max", DrydockText.Class(_carrierMaxClass)));
            Tabs.SetTabTitle(1, Loc.GetString("shipyard-console-tab-carrier"));
        }

        BuyBerthButton.Visible = !_carrier;
        Impounds.Visible = !_carrier;
        Offers.Visible = !_carrier;
    }

    /// <summary>Whether this carrier can retrieve the ship.</summary>
    private bool CarrierRetrieves(Guid? shipId)
    {
        return !_carrier || shipId is { } id && _carrierShips.Contains(id);
    }

    /// <summary>Why the deed's ship can't be stored at this carrier, or null.</summary>
    private string? CarrierStoreNote(DrydockDeedShipInfo ship)
    {
        if (!_carrier || _carrierTakesDeedShip)
            return null;

        return _carrierHostTooSmall
            ? Loc.GetString("shipyard-console-carrier-host-note", ("min", DrydockText.Class(_carrierMinHostClass)))
            : Loc.GetString("shipyard-console-carrier-too-large-note", ("max", DrydockText.Class(_carrierMaxClass)));
    }
}
