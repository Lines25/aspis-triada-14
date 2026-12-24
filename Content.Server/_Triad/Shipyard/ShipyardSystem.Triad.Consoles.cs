using System.Linq;
using Content.Server._NF.Shipyard.Components;
using Content.Server._Triad.ContrabandPermit;
using Content.Server._Triad.Shipyard;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared._Triad.Drydock;
using Content.Shared.Access.Components;
using Content.Shared.Database;
using Content.Shared.Whitelist;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private ContrabandPermitSystem _contrabandPermit = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private ShuttleConsoleSystem _shuttleConsole = default!;
    [Dependency] private TriadTamperPolicyService _tamperPolicy = default!;

    [SubscribeLocalEvent]
    public void OnRenameMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleRenameMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId)
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-idcard"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed) || deed.ShuttleUid == null)
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-deed"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (RefuseDeedNotOwned(uid, component, player, deed, "rename"))
            return;

        var newName = args.NewName.Trim();
        if (!DrydockNameRules.IsValidStoredShipName(newName))
        {
            DenyWithReason(player,
                uid,
                component,
                DrydockError(DrydockConsoleVerb.Rename, "drydock-error-rename-invalid", ("max", ShuttleDeedComponent.MaxNameLength)));
            return;
        }

        // Get the old name
        var oldName = GetFullName(deed);

        var (_, suffix) = DrydockNameRules.SplitShuttleName(oldName);
        var fullName = suffix == null ? newName : $"{newName} {suffix}";

        // Preserve the original sell value from the current UI state
        var originalSellValue = 0;
        if (_ui.TryGetUiState<ShipyardConsoleInterfaceState>(uid,
                (ShipyardConsoleUiKey)args.UiKey,
                out var currentState))
        {
            originalSellValue = currentState.ShipSellValue;
        }

        // Rename the ship using the existing method
        if (TryRenameShuttle(targetId, deed, newName, deed.ShuttleNameSuffix))
        {
            PlayConfirmSound(player, uid, component);

            // Get the player's balance or use 0 if they don't have a bank account
            var balance = 0;
            if (TryComp<BankAccountComponent>(player, out var bank))
                balance = bank.Balance;

            // Update the UI
            RefreshState(uid,
                balance,
                true,
                fullName,
                originalSellValue,
                targetId,
                (ShipyardConsoleUiKey)args.UiKey,
                false);
            KickDrydockRefresh(uid, component, player, (ShipyardConsoleUiKey)args.UiKey);

            _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low, $"{ToPrettyString(player):actor} renamed ship from '{oldName}' to '{GetFullName(deed)}' via {ToPrettyString(uid)}");
        }
        else
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-error-rename-failed"));
            PlayDenySound(player, uid, component);
        }
    }

    private void AddCompanyInformation(EntityUid idCard, EntityUid shuttleUid)
    {
        // Add company information to the shuttle from the ID card or voucher
        string? companyName = null;

        // First try to get company from ID card
        if (TryComp<IdCardComponent>(idCard, out var idCardCompany) &&
            !string.IsNullOrEmpty(idCardCompany.CompanyName))
        {
            companyName = idCardCompany.CompanyName;
        }
        // If no ID card company, try to get from voucher
        else if (TryComp<ShipyardVoucherComponent>(idCard, out var voucherCompany) &&
                !string.IsNullOrEmpty(voucherCompany.CompanyName))
        {
            companyName = voucherCompany.CompanyName;
        }

        // Apply company to ship if we found one
        if (!string.IsNullOrEmpty(companyName))
        {
            var shipCompany = EnsureComp<CompanyComponent>(shuttleUid);
            shipCompany.CompanyName = companyName;
            Dirty(shuttleUid, shipCompany);
        }
    }

    /// <summary>
    /// Adds the <see cref="FTLLockComponent"/> to a shuttle grid and sets it to enabled
    /// </summary>
    private void SetFtlLockEnabled(EntityUid shuttleUid)
    {
        // Add FTLLockComponent to the shuttle with Enabled set to true
        // We need to use the ShuttleConsoleSystem to properly set the Enabled property
        EnsureComp<FTLLockComponent>(shuttleUid);

        var dockedEntities = new List<NetEntity>();
        _shuttleConsole.ToggleFTLLock(shuttleUid, dockedEntities, true);
    }

    /// <summary>
    /// Adds new access levels to a shuttle deed from a <see cref="ShipyardConsoleComponent"/>
    /// </summary>
    private void AddNewShuttleDeedAccessLevels(EntityUid targetId, ShipyardConsoleComponent console)
    {
        if (!TryComp<AccessComponent>(targetId, out var newCap))
            return;

        var newAccess = newCap.Tags.ToList();
        newAccess.AddRange(console.NewAccessLevels);
        _accessSystem.TrySetTags(targetId, newAccess, newCap);
    }

    /// <summary>
    /// Checks if a player is valid for saving a ship based on the entity whitelist and blacklist of the shipyard console.
    /// </summary>
    private bool IsShipSaveWhitelistValid(EntityUid user, ShipyardConsoleComponent console)
    {
        return _whitelist.CheckBoth(user, console.ShipSaveBlacklist, console.ShipSaveWhitelist);
    }
}
