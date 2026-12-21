using System.Linq;
using System.Threading.Tasks;
using Content.Server._NF.Shipyard.Components;
using Content.Server._Triad.Drydock;
using Content.Server._Triad.Market;
using Content.Server.Construction.Components;
using Content.Server.Database;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Bank;
using Content.Shared._NF.Bank.BUI;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared._NF.ShuttleRecords;
using Content.Shared._Triad.CCVar;
using Content.Shared._Triad.Drydock;
using Content.Shared._Triad.Shipyard.Save;
using Content.Shared._Triad.ShipSize;
using Content.Shared.Access.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Database;
using Content.Shared.Forensics.Components;
using Content.Shared.Preferences;
using Content.Shared.Shuttles.Components;
using Content.Shared.StationRecords;
using Content.Server.StationEvents.Components;
using Content.Server.StationRecords;
using Content.Shared.Chat;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Materials;
using Content.Shared.Materials.OreSilo;
using Content.Shared.Radio;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Content.Shared.Stacks;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private DrydockSystem _drydock = default!;
    [Dependency] private DrydockStore _drydockStore = default!;
    [Dependency] private ShipSizeSystem _drydockSizes = default!;
    [Dependency] private SharedSolutionContainerSystem _solutionContainer = default!;

    [Dependency] private EntityQuery<DrydockTaxedComponent> _drydockTaxedQuery = default!;
    [Dependency] private EntityQuery<MaterialStorageComponent> _materialStorageQuery = default!;
    [Dependency] private EntityQuery<StackComponent> _stackQuery = default!;

    private readonly Dictionary<Guid, int> _lastTaxedShips = new(); // Remember ships that were already taxed in the same round

    /// <summary>Retrieve cooldown ends per account</summary>
    private readonly Dictionary<Guid, (DateTime Time, int RoundId)> _retrieveCooldownEnds = new();

    /// <summary>The round id for audit rows, or null before the first round.</summary>
    private int? DrydockRoundId => _gameTicker.RoundIdOrNull;

    private static readonly List<(ProtoId<MaterialPrototype> Material, int MinAmount, int FlatFee, DrydockTaxType TaxType)> DrydockMaterialStorageTaxAmounts = new()
    {
        ("Plutonium", MinAmount: 10, FlatFee: 45000, DrydockTaxType.HazardousMaterial),
        ("UraniumFissile", MinAmount: 15, FlatFee: 35000, DrydockTaxType.HazardousMaterial),
        ("Pyrogel", MinAmount: 20, FlatFee: 15000, DrydockTaxType.HazardousMaterial),
    };

    // ---------------------------------------------------------------- Pricing

    /// <summary>Berth price for a ship class. 0 if the class has no price, which makes it free.</summary>
    public int DrydockBerthPrice(ShipSizeClass sizeClass)
    {
        return DrydockVesselBerths.BerthPrice(_prototypeManager, sizeClass);
    }

    public bool TryGetPurchaseBerthClass(string? vesselId, EntityUid grid, out ShipSizeClass sizeClass)
    {
        if (!string.IsNullOrEmpty(vesselId) && DrydockVesselBerths.TryGetClass(_prototypeManager, vesselId, out sizeClass))
            return true;

        if (TryComp<MapGridComponent>(grid, out var map))
        {
            sizeClass = _drydockSizes.GetSizeClass((grid, map));
            return true;
        }

        sizeClass = default;
        return false;
    }

    /// <summary>
    /// Berth price added to a ship purchase. 0 with the drydock off or for ships that can't be
    /// saved.
    /// </summary>
    internal int DrydockPurchaseBerthPrice(VesselPrototype vessel, EntityUid grid)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled))
            return 0;

        if (vessel.AddComponents.ContainsKey(Factory.GetComponentName<ShipSavingBlacklistComponent>()))
            return 0;

        return TryGetPurchaseBerthClass(vessel.ID, grid, out var sizeClass) ? DrydockBerthPrice(sizeClass) : 0;
    }

    internal bool RefuseFullBerthClass(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, VesselPrototype vessel, EntityUid grid)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled)
            || vessel.AddComponents.ContainsKey(Factory.GetComponentName<ShipSavingBlacklistComponent>())
            || !TryGetPurchaseBerthClass(vessel.ID, grid, out var sizeClass)
            || !TryGetOperatorAccount(player, out var account)
            || !component.DrydockViewers.TryGetValue(player, out var viewer)
            || viewer.For != (account, _drydock.CharacterOf(player)))
        {
            return false;
        }

        var hit = DrydockBerthLimits.Check(DrydockCaps(), viewer.Tab.OwnBerthClasses, sizeClass);
        if (hit != DrydockBerthLimitHit.Class)
            return false;

        return true;
    }

    /// <summary>Splits the tax evenly between the given sector accounts.</summary>
    public void RouteDrydockTaxToAccountsEvenly(IEnumerable<SectorBankAccount> accounts, int taxed)
    {
        var count = accounts.Count();
        if (count <= 0)
            return;

        var amount = taxed / accounts.Count();
        foreach (var account in accounts)
        {
            if (amount > 0)
                _bank.TrySectorDeposit(account, amount, LedgerEntryType.ShipyardTax);
            else
                _bank.TrySectorWithdraw(account, amount, LedgerEntryType.StationWithdrawalWorkOrder);
        }
    }

    public void RouteDrydockTaxToAccount(int tax, SectorBankAccount account = SectorBankAccount.Frontier)
    {
        if (tax > 0)
            _bank.TrySectorDeposit(account, tax, LedgerEntryType.ShipyardTax);
        else
            _bank.TrySectorWithdraw(account, tax, LedgerEntryType.StationWithdrawalWorkOrder);
    }

    private Dictionary<string, int> DrydockBerthPrices()
    {
        var prices = new Dictionary<string, int>();
        foreach (var sizeClass in Enum.GetValues<ShipSizeClass>())
            prices[sizeClass.ToString()] = DrydockBerthPrice(sizeClass);
        return prices;
    }

    // ---------------------------------------------------------------- Bundled berth on purchase

    /// <summary>
    /// Gives every purchased ship a berth of its class, charged on top of the ship price. If
    /// payment fails here (a race), the berth is still granted and the shortfall logged.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnShuttlePurchased(ShipyardShuttlePurchaseEvent ev)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled))
            return;

        if (!ev.ShouldBuyBerth)
            return;

        RunDrydockVerb(ev.Purchaser, ev.Purchaser, DrydockConsoleVerb.BuyBerth,
            "give berth on shuttle purchase", () => TryGrantBerthOnShuttlePurchase(ev));
    }

    private async Task<bool> TryGrantBerthOnShuttlePurchase(ShipyardShuttlePurchaseEvent ev)
    {
        if (!TryComp<ShipOwnershipComponent>(ev.Shuttle, out var ownership))
            return false;

        if (TryComp<ShuttleDeedComponent>(ev.Shuttle, out var deed) && deed.PurchasedWithVoucher
            || HasComp<ShipSavingBlacklistComponent>(ev.Shuttle))
        {
            return false;
        }

        var ownerNetId = ownership.OwnerUserId;
        if (!_prefManager.TryGetCachedPreferences(ownerNetId, out var preferences))
            return false;

        // The class the listing quoted and the purchase handler required: the vessel's table row,
        // falling back to the grid only for a vessel with none. The purchase stamps the vessel id
        // before raising this event.
        var vesselId = TryComp<VesselComponent>(ev.Shuttle, out var vessel) ? vessel.VesselId.Id : null;
        if (!TryGetPurchaseBerthClass(vesselId, ev.Shuttle, out var sizeClass))
            return false;

        var slots = await _drydockStore.GetBerths(ownerNetId.UserId);

        // Check if a free berth of a valid size already exists
        foreach (var slot in slots)
        {
            if (slot.Occupant != null)
                continue;

            if (slot.Berth.CharacterIndex != null && slot.Berth.CharacterIndex != preferences.SelectedCharacterIndex)
                continue;

            if (ShipSizeRules.Fits(sizeClass.ToString(), slot.Berth.MaxSizeClass))
                return false;
        }

        var owner = ownership.OwnerUserId.UserId;
        var price = DrydockBerthPrice(sizeClass);

        var paid = 0;
        var kind = DrydockBerthKind.Granted;
        if (price > 0)
        {
            if (_bank.TryBankWithdraw(ev.Purchaser,
                    price,
                    new MarketRecord { Kind = MarketTransactionKind.DrydockBerth }))
            {
                paid = price;
                kind = DrydockBerthKind.Purchased;
                RouteDrydockTaxToAccount(paid);
            }
            else
            {
                Log.Warning(
                    $"Drydock: {ToPrettyString(ev.Purchaser)} bought {ToPrettyString(ev.Shuttle)} but could not pay the {price} berth fee after the vessel; berth granted free.");
            }
        }

        _ = GrantPurchasedBerthAsync(owner, _drydock.CharacterOf(ev.Purchaser), sizeClass, kind, paid, ev.Purchaser);
        return true;
    }

    private async Task GrantPurchasedBerthAsync(Guid owner, int? character, ShipSizeClass sizeClass, DrydockBerthKind kind, int paid, EntityUid purchaser)
    {
        try
        {
            // The purchase refused a full class from the console's cache already; this is the
            // backstop for a stale cache. The hull stays sold, it just has no berth to file into.
            var (outcome, _) = await _drydockStore.TryAddBerth(owner, character, sizeClass, kind, paid, owner, DrydockRoundId, DrydockCaps());
            if (outcome != DrydockBerthResult.Success)
            {
                // At a limit the ship simply comes without a berth; the fee goes back without a word.
                if (paid > 0)
                {
                    RouteDrydockTaxToAccount(-paid);
                    if (!TerminatingOrDeleted(purchaser))
                        _bank.TryBankDeposit(purchaser, paid, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth });
                }
            }
            else if (!TerminatingOrDeleted(purchaser))
            {
                var sizeText = sizeClass.ToString();
                var info = paid > 0
                    ? Loc.GetString("drydock-purchase-berth-added-paid",
                        ("price", BankSystemExtensions.ToSpesoString(paid)), ("size", sizeText))
                    : Loc.GetString("drydock-purchase-berth-added", ("size", sizeText));

                ReportConsoleInfo(purchaser, info);
            }
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: berth for a purchased {sizeClass} could not be created for {owner}: {e.Message}");
            if (!TerminatingOrDeleted(purchaser))
            {
                if (paid > 0)
                {
                    _bank.TryBankDeposit(purchaser, paid, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth });
                }

                ReportConsoleError(purchaser, DrydockError(DrydockConsoleVerb.BerthGrant, "drydock-error-berth-grant-failed"));
            }
        }

        // The purchase handler refreshes the tab in the same tick it raises the purchase, which is
        // before this write lands, so that read never sees the new berth. Refresh again now it has.
        KickDrydockRefreshForAccount(owner);
    }

    // ---------------------------------------------------------------- Message handlers

    // Every handler fires its verb through RunDrydockVerb: fire-and-forget, which is what a BUI
    // message subscription needs, with the exception logged there rather than escaping to the
    // synchronization context. A database fault is a logged refusal, never an unhandled throw, and
    // the pressing player reads a one-line failure in chat.
    [SubscribeLocalEvent]
    private void OnStoreMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleStoreMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        var uiKey = (ShipyardConsoleUiKey)args.UiKey;
        RunDrydockVerb(uid, player, DrydockConsoleVerb.Store, "store from console", () => TryDrydockStore(uid, component, player, uiKey, args.BerthId, args.Clean), onFailure: () =>
        {
            // Before the refresh, not after: the refresh is what publishes the cached percentage,
            // and a throw from anywhere the pipeline's own finally does not cover would leave the
            // console reporting a store that is no longer running.
            ClearDrydockProgress(uid, component);
            return RefreshAfterRefusal(uid, component, player, uiKey);
        });
    }

    [SubscribeLocalEvent]
    private void OnRetrieveMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleRetrieveMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        var uiKey = (ShipyardConsoleUiKey)args.UiKey;
        RunDrydockVerb(uid, player, DrydockConsoleVerb.Retrieve, $"retrieve of {args.ShipId} from console", () => TryDrydockRetrieve(uid, component, player, args.ShipId, uiKey), onFailure: () =>
        {
            ClearDrydockProgress(uid, component); // Same reason as the store handler's.
            return RefreshAfterRefusal(uid, component, player, uiKey);
        });
    }

    [SubscribeLocalEvent]
    private void OnBuyBerthMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleBuyBerthMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.BuyBerth, "berth purchase at", () => TryBuyBerth(uid, component, player, args.SizeClass, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnSellBerthMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleSellBerthMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.SellBerth, "berth sale at", () => TrySellBerth(uid, component, player, args.BerthId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnUpgradeBerthMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleUpgradeBerthMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.UpgradeBerth, "berth upgrade at", () => TryUpgradeBerth(uid, component, player, args.BerthId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnOfferTransferMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleOfferTransferMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.OfferTransfer, "transfer offer at", () => TryOfferTransfer(uid, component, player, args.ShipId, args.RecipientUserId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnCancelTransferMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleCancelTransferMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.CancelTransfer, "transfer cancel at", () => TryCancelTransfer(uid, component, player, args.TransferId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnDeclineTransferMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleDeclineTransferMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.DeclineTransfer, "transfer decline at", () => TryDeclineTransfer(uid, component, player, args.TransferId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnSellStoredShipMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleSellStoredShipMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.Sell, $"sale of {args.ShipId} at", () => TrySellStoredShip(uid, component, player, args.ShipId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnRenameStoredShipMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleRenameStoredShipMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.Rename, $"rename of {args.ShipId} at", () => TryRenameStoredShip(uid, component, player, args.ShipId, args.NewName, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnMoveStoredShipMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleMoveStoredShipMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.Move, $"move of {args.ShipId} at", () => TryMoveStoredShip(uid, component, player, args.ShipId, args.BerthId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnAcceptTransferMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleAcceptTransferMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.AcceptTransfer, "transfer accept at", () => TryAcceptTransfer(uid, component, player, args.TransferId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnRedeemImpoundMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleRedeemImpoundMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.Reclaim, $"reclaim of {args.ShipId} at", () => TryRedeemImpound(uid, component, player, args.ShipId, args.BerthId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnAbandonShipMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleAbandonShipMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.Abandon, $"abandon of {args.ShipId} at", () => TryAbandonShip(uid, component, player, args.ShipId, (ShipyardConsoleUiKey)args.UiKey));
    }

    [SubscribeLocalEvent]
    private void OnReissueDeedMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleReissueDeedMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        RunDrydockVerb(uid, player, DrydockConsoleVerb.ReissueDeed, $"deed reissue of {args.Ship} at", () => TryReissueDeed(uid, component, player, args.Ship, (ShipyardConsoleUiKey)args.UiKey));
    }

    /// <summary>
    /// Runs a drydock verb without blocking the UI handler. Exceptions are logged and the player
    /// gets a generic failure line.
    /// </summary>
    private async void RunDrydockVerb(EntityUid uid, EntityUid player, DrydockConsoleVerb chatVerb, string label, Func<Task> verb, Func<Task>? onFailure = null)
    {
        try
        {
            await verb();
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: {label} {ToPrettyString(uid)} by {ToPrettyString(player)} threw: {e}");
            if (!TerminatingOrDeleted(player))
                ReportConsoleError(player, DrydockError(chatVerb, "drydock-error-exception"));

            if (onFailure != null)
                await onFailure();
        }
    }

    // ---------------------------------------------------------------- State

    /// <summary>
    /// Loads the drydock data for the current operator from the database, then republishes the
    /// console state.
    /// </summary>
    internal async Task RefreshDrydockState(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey)
    {
        var viewer = DrydockViewerOf(component, player);
        var generation = ++viewer.Generation;

        // NO ID CARD?!
        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId
            || !TryComp<ActorComponent>(player, out var actor))
        {
            viewer.Tab = viewer.Tab with
            {
                StoredShips = new(),
                Berths = new(),
                DeedShip = null,
                TransferOffers = new(),
                Captains = new(),
                ImpoundedShips = new(),
                OwnBerthClasses = new(),
                CarrierShips = new(),
            };
            viewer.For = null;
            CacheDrydockAccess(component, viewer, player, null);
            RefreshDrydockUi(uid, component, player, uiKey);
            return;
        }

        var owner = actor.PlayerSession.UserId.UserId;

        var rowsTask = _drydockStore.GetShipsByOwner(owner);
        var slotsTask = _drydockStore.GetBerths(owner);
        var offersOutTask = _drydockStore.GetPendingOffersFrom(owner);
        var offersInTask = _drydockStore.GetPendingOffersFor(owner);
        var appraisalsTask = _drydockStore.GetCurrentAppraisals(owner);
        var taxesTask = _drydockStore.GetCurrentRetrieveTaxes(owner);
        await Task.WhenAll(rowsTask, slotsTask, offersOutTask, offersInTask, appraisalsTask, taxesTask);
        var rows = await rowsTask;
        var slots = await slotsTask;
        var offersOut = await offersOutTask;
        var offersIn = await offersInTask;
        var appraisals = await appraisalsTask;
        var taxes = await taxesTask;

        // Get online players for the transfer picker
        var canOffer = rows.Any(r => r.State == DrydockShipState.Stored);
        var online = canOffer ? _player.Sessions.Where(s => s.UserId.UserId != owner).ToList() : new List<ICommonSession>();

        // Independent of each other too: one draws on the online list above, the other on the two
        // offer sets, neither on both.
        var freeClassesTask = _drydockStore.GetFreeBerthClasses(online.ToDictionary(s => s.UserId.UserId, s => SelectedCharacter(s.UserId)));
        var namesTask = _drydockStore.GetPlayerNames(offersOut.Values.Select(t => t.ToUserId).Concat(offersIn.Select(o => o.Transfer.FromUserId)));
        await Task.WhenAll(freeClassesTask, namesTask);
        var freeClasses = await freeClassesTask;
        var names = await namesTask;

        // The console or the operator may have gone during the reads, or a newer refresh started.
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player) || !IsCurrentDrydockRefresh(component, player, viewer, generation))
            return;

        // Every hull the account has, including the ones that are out: the tab warns when an
        // action would leave a ship with nowhere to dock.

        if (!_prefManager.TryGetCachedPreferences(actor.PlayerSession.UserId, out var preferences))
            return;

        // The character's own berths and the shared ones; every other character's are not its to see.
        var character = preferences.SelectedCharacterIndex;
        slots = slots.Where(s => s.Berth.CharacterIndex == null || s.Berth.CharacterIndex == character).ToList();

        // Only show ships that belong to the character
        var storedShips = rows
            .Where(r => r.CharacterIndex == preferences.SelectedCharacterIndex || r.CharacterIndex == null)
            .Select(r => new StoredShipInfo(r.ShipGuid, r.ShipName, r.SizeClass, r.State.ToString(), r.BerthId))
            .ToList();

        var berthInfos = new List<DrydockBerthInfo>();
        var offerInfos = new List<DrydockTransferOfferInfo>();
        var captainInfos = new List<DrydockCaptainInfo>();

        var now = DateTime.UtcNow;
        var refund = _configManager.GetCVar(TriadCCVars.DrydockBerthRefund);
        foreach (var slot in slots)
        {
            int? upgradePrice = null;
            string? upgradeClass = null;
            if (ShipSizeRules.TryParseClass(slot.Berth.MaxSizeClass, out var current) && ShipSizeRules.NextSizeClass(current) is { } next)
            {
                upgradePrice = Math.Max(0, DrydockBerthPrice(next) - DrydockBerthPrice(current));
                upgradeClass = next.ToString();
            }

            DrydockTransfer? escrow = null;
            int? sellPrice = null;
            int? sellBasis = null;
            int? taxAmount = null;
            var needsTaxed = false;
            if (slot.Occupant != null)
            {
                offersOut.TryGetValue(slot.Occupant.ShipGuid, out escrow);
                if (appraisals.TryGetValue(slot.Occupant.ShipGuid, out var appraisal) && appraisal is { } priceVal)
                {
                    sellPrice = DrydockSalePrice((uid, component), priceVal).Net;
                    sellBasis = priceVal;
                }

                if (taxes.TryGetValue(slot.Occupant.ShipGuid, out var tax) && tax is { } taxVal)
                    taxAmount = taxVal;

                if (!_lastTaxedShips.TryGetValue(slot.Occupant.ShipGuid, out var lastTaxedRound)
                    || lastTaxedRound != DrydockRoundId)
                {
                    needsTaxed = taxAmount != 0;
                }

                // Hide vessels that do not belong to that character
                if (slot.Occupant.CharacterIndex != null && slot.Occupant.CharacterIndex != preferences.SelectedCharacterIndex)
                    continue;
            }

            berthInfos.Add(new DrydockBerthInfo(
                slot.Berth.BerthId,
                slot.Berth.MaxSizeClass,
                (int)(slot.Berth.PricePaid * refund),
                upgradePrice,
                upgradeClass,
                slot.Occupant?.ShipGuid,
                slot.Occupant?.ShipName,
                slot.Occupant?.SizeClass,
                slot.Occupant?.State.ToString(),
                sellPrice,
                escrow?.Id,
                escrow != null ? CaptainName(escrow.ToUserId, names) : null,
                escrow != null ? SecondsLeft(escrow.ExpiresAt, now) : null,
                sellBasis,
                taxAmount,
                needsTaxed: needsTaxed)
            {
                CharacterIndex = slot.Berth.CharacterIndex,
            });
        }

        // The alerts: every offer addressed to this account, with where the ship would land if
        // accepted right now. The berth is chosen again at accept, so this is a preview.
        foreach (var (transfer, ship) in offersIn)
        {
            int? lands = ShipSizeRules.PreferredBerth(FittingFreeBerths(slots, ship.SizeClass), null);

            offerInfos.Add(new DrydockTransferOfferInfo(
                transfer.Id,
                ship.ShipGuid,
                ship.ShipName,
                ship.SizeClass,
                CaptainName(transfer.FromUserId, names),
                transfer.FromUserId,
                lands,
                SecondsLeft(transfer.ExpiresAt, now)));
        }

        foreach (var session in online)
        {
            var id = session.UserId.UserId;
            captainInfos.Add(new DrydockCaptainInfo(id, SessionDisplayName(session), freeClasses.GetValueOrDefault(id) ?? new List<string>()));
        }

        // The impound lot: every hull of the account's the lot holds, with what it costs to get
        // back and which berths it could go into, read off the same slots the rows draw with the
        // store's own preference. The fee is the row's, frozen at impound; the appraisal beside it
        // is what that fee was cut from, so the card can say what share of the hull it is.
        var impoundedInfos = new List<DrydockImpoundedShipInfo>();
        foreach (var row in rows)
        {
            if (row.State != DrydockShipState.Impounded)
                continue;

            // Hide impounded vessels that do not belong to that character
            if (row.CharacterIndex != null && row.CharacterIndex != preferences.SelectedCharacterIndex)
                continue;

            var fitting = FittingFreeBerths(slots, row.SizeClass);
            appraisals.TryGetValue(row.ShipGuid, out var basis);

            impoundedInfos.Add(new DrydockImpoundedShipInfo(
                row.ShipGuid,
                row.ShipName,
                row.SizeClass,
                row.ImpoundFee,
                basis,
                row.ImpoundRedeemable,
                row.ImpoundReason,
                ShipSizeRules.PreferredBerth(fitting, row.LastBerthId),
                fitting));
        }

        // Everything is read; swap the whole set in at once. Nothing above this line has touched
        // what the console is currently showing.
        viewer.Tab = viewer.Tab with
        {
            StoredShips = storedShips,
            Berths = berthInfos,
            TransferOffers = offerInfos,
            Captains = captainInfos,
            ImpoundedShips = impoundedInfos,
            DeedShip = BuildDeedShip(uid, targetId, rows, slots),
            OwnBerthClasses = OwnBerthClasses(slots, character),
            CarrierShips = CarrierRulesFor(uid) is { } carrierRules
                ? rows.Where(r => CarrierTakes(carrierRules, CarrierStoredClass(r.SizeClass, r.VesselProto))).Select(r => r.ShipGuid).ToList()
                : new(),
        };

        viewer.For = (owner, character);
        CacheDrydockAccess(component, viewer, player, targetId);
        RefreshDrydockUi(uid, component, player, uiKey);
    }

    /// <summary>The player's drydock cache at this console, made if it has none.</summary>
    internal DrydockViewer DrydockViewerOf(ShipyardConsoleComponent component, EntityUid player)
    {
        if (!component.DrydockViewers.TryGetValue(player, out var viewer))
        {
            viewer = new DrydockViewer();
            component.DrydockViewers[player] = viewer;
        }

        return viewer;
    }

    /// <summary>The player's drydock tab at this console, or an empty one.</summary>
    internal DrydockTabState ViewerDrydock(ShipyardConsoleComponent component, EntityUid player)
    {
        return component.DrydockViewers.TryGetValue(player, out var viewer) ? viewer.Tab : DrydockTabState.Empty;
    }

    private static bool IsCurrentDrydockRefresh(ShipyardConsoleComponent component, EntityUid player, DrydockViewer viewer, int generation)
    {
        return component.DrydockViewers.TryGetValue(player, out var current) && current == viewer && current.Generation == generation;
    }

    [SubscribeLocalEvent]
    private void OnConsoleUIClosed(EntityUid uid, ShipyardConsoleComponent component, BoundUIClosedEvent args)
    {
        component.DrydockViewers.Remove(args.Actor);
    }

    /// <summary>
    /// Caches the operator's access: barred or not, ships out, and whether the inserted card can
    /// take a deed.
    /// </summary>
    private void CacheDrydockAccess(ShipyardConsoleComponent component, DrydockViewer viewer, EntityUid player, EntityUid? targetId)
    {
        viewer.Tab = viewer.Tab with
        {
            DrydockOperatorBarred = DrydockBarsOperator(player, component),
            ShipsOut = TryGetOperatorAccount(player, out var account)
                ? CivilianShipsOut(account)
                    .Select(grid => new DrydockReissueShipInfo(
                        GetNetEntity(grid),
                        TryComp<ShuttleDeedComponent>(grid, out var deed) ? GetFullName(deed) : Name(grid),
                        TryComp<MapGridComponent>(grid, out var map) ? _drydockSizes.GetSizeClass((grid, map)).ToString() : null))
                    .ToList()
                : new(),
            CanReissueToCard = CanReissueDeedTo(targetId),
        };
    }

    /// <summary>Whether a card can take a reissued deed: an ID card, not a voucher, without a deed.</summary>
    private bool CanReissueDeedTo(EntityUid? card)
    {
        return card is { } id
            && HasComp<IdCardComponent>(id)
            && !HasComp<ShipyardVoucherComponent>(id)
            && !HasComp<ShuttleDeedComponent>(id);
    }

    /// <summary>
    /// The account's civilian ships out in the world, including ones mid-store on a paused map.
    /// Voucher and faction ships don't count.
    /// </summary>
    internal List<EntityUid> CivilianShipsOut(Guid account)
    {
        var ships = new List<EntityUid>();
        var query = AllEntityQuery<ShipOwnershipComponent>();
        while (query.MoveNext(out var grid, out var ownership))
        {
            if (ownership.OwnerUserId.UserId != account || TerminatingOrDeleted(grid))
                continue;

            if (HasComp<ShipSavingBlacklistComponent>(grid)
                || TryComp<ShuttleDeedComponent>(grid, out var deed) && deed.PurchasedWithVoucher)
            {
                continue;
            }

            ships.Add(grid);
        }

        return ships;
    }

    /// <summary>Accounts with a retrieve in progress, so two consoles can't both bring a ship out.</summary>
    private readonly HashSet<Guid> _retrievesInFlight = new();

    /// <summary>
    /// Whether the account reaches the maximum number of ships out or has a retrieve running. Uses the maximum ships out cvar.
    /// </summary>
    internal bool HasShipOut(Guid account)
    {
        var maxShips = _configManager.GetCVar(TriadCCVars.DrydockMaximumShipsOut);
        return _retrievesInFlight.Contains(account) || maxShips > 0 && CivilianShipsOut(account).Count >= maxShips;
    }

    /// <summary>Refuses a purchase while the account has a ship out. Voucher purchases are exempt.</summary>
    internal bool RefuseShipAlreadyOut(EntityUid uid, ShipyardConsoleComponent component, EntityUid player)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled))
            return false;

        if (!TryGetOperatorAccount(player, out var account) || !HasShipOut(account))
            return false;

        DenyWithReason(player, uid, component, DrydockError(DrydockConsoleVerb.Purchase, "drydock-error-purchase-ship-out"));
        return true;
    }

    /// <summary>
    /// Refuses selling a deed unless the account behind the press owns the ship. A card alone isn't
    /// proof of ownership.
    /// </summary>
    internal bool RefuseDeedNotOwned(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShuttleDeedComponent deed, string verb)
    {
        if (deed.PurchasedWithVoucher
            || deed.ShuttleUid is not { Valid: true } shuttle
            || !TryComp<ShipOwnershipComponent>(shuttle, out var ownership))
        {
            return false;
        }

        var chatVerb = verb switch
        {
            "sell" => DrydockConsoleVerb.Sell,
            // A new upstream caller: still refused and still reported, under a neutral label.
            _ => DrydockConsoleVerb.DeedAction,
        };

        if (!TryGetOperatorAccount(player, out var account))
        {
            DenyWithReason(player, uid, component, DrydockError(chatVerb, "drydock-error-no-account"));
            return true;
        }

        if (ownership.OwnerUserId.UserId == account)
            return false;

        RefuseAccess(uid, component, player, account, TryGetDrydockShipId(shuttle), Name(shuttle), ownership.OwnerUserId.UserId, null, verb,
            DrydockError(chatVerb, "drydock-error-not-owner"));
        return true;
    }

    /// <summary>
    /// Records the character at the console as the ship's captain, for display. Failures only log.
    /// </summary>
    private void RecordCaptain(Guid shipId, EntityUid player)
    {
        var name = Name(player).Trim();
        if (name.Length == 0)
            return;

        _ = RecordCaptainAsync(shipId, name);
    }

    private async Task RecordCaptainAsync(Guid shipId, string name)
    {
        try
        {
            await _drydockStore.SetCaptainName(shipId, name);
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: recording {name} as captain of {shipId} threw: {e.Message}");
        }
    }

    internal readonly record struct CarrierRules(ShipSizeClass MaxShip, ShipSizeClass MinHost, bool HostTooSmall);

    /// <summary>Carrier rules for a console on a ship or a carrier console; null at a station.</summary>
    internal CarrierRules? CarrierRulesFor(EntityUid console)
    {
        var carrier = CompOrNull<DrydockCarrierConsoleComponent>(console);
        var host = Transform(console).GridUid;
        if (carrier == null && (host == null || !IsShipGrid(host.Value)))
            return null;

        var maxShip = carrier?.MaxShipClass ?? ShipSizeClass.Cutter;
        var minHost = carrier?.MinHostClass ?? ShipSizeClass.Cruiser;

        // A host is a Cruiser by its tiles or by its catalogue entry.
        var tooSmall = host is not { } grid
            || CarrierHullClass(grid) is not { } hostClass
            || hostClass < minHost;

        return new CarrierRules(maxShip, minHost, tooSmall);
    }

    /// <summary>A live hull's class: the bigger of its tile class and its catalogue class.</summary>
    internal ShipSizeClass? CarrierHullClass(EntityUid grid)
    {
        return GridClass(grid) is { } tiles ? Larger(tiles, CataloguedClass(GridVesselId(grid))) : null;
    }

    /// <summary>A stored ship's class: the bigger of its recorded class and its catalogue class.</summary>
    internal ShipSizeClass? CarrierStoredClass(string? sizeClass, string? vesselProto)
    {
        return ShipSizeRules.TryParseClass(sizeClass, out var recorded) ? Larger(recorded, CataloguedClass(vesselProto)) : null;
    }

    private ShipSizeClass? GridClass(EntityUid grid)
    {
        return TryComp<MapGridComponent>(grid, out var map) ? _drydockSizes.GetSizeClass((grid, map)) : null;
    }

    private string? GridVesselId(EntityUid grid)
    {
        return TryComp<VesselComponent>(grid, out var vessel) ? vessel.VesselId.Id : null;
    }

    private ShipSizeClass? CataloguedClass(string? vesselId)
    {
        return !string.IsNullOrEmpty(vesselId) && DrydockVesselBerths.TryGetClass(_prototypeManager, vesselId, out var sizeClass)
            ? sizeClass
            : null;
    }

    private static ShipSizeClass Larger(ShipSizeClass a, ShipSizeClass? b)
    {
        return b is { } other && other > a ? other : a;
    }

    private static bool CarrierTakes(CarrierRules rules, ShipSizeClass? hullClass)
    {
        return !rules.HostTooSmall && hullClass is { } hull && hull <= rules.MaxShip;
    }

    /// <summary>Whether the grid is a player ship rather than a station.</summary>
    private bool IsShipGrid(EntityUid grid)
    {
        return HasComp<ShuttleDeedComponent>(grid)
            || HasComp<ShipOwnershipComponent>(grid)
            || HasComp<VesselComponent>(grid);
    }

    /// <summary>Refuses a store or retrieve the carrier can't take.</summary>
    private bool RefuseAtCarrier(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, DrydockConsoleVerb verb, bool isCleaning, ShipSizeClass? hullClass)
    {
        if (CarrierRulesFor(uid) is not { } rules)
            return false;

        if (isCleaning)
            return false;

        if (rules.HostTooSmall)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-carrier-host-too-small", ("min", rules.MinHost.ToString())));
            return true;
        }

        if (!CarrierTakes(rules, hullClass))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-carrier-hull-too-large", ("max", rules.MaxShip.ToString())));
            return true;
        }

        return false;
    }

    /// <summary>Refuses anything but store and retrieve at a carrier.</summary>
    private bool RefuseCarrierBusiness(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, DrydockConsoleVerb chatVerb)
    {
        if (CarrierRulesFor(uid) == null)
            return false;

        DenyWithReason(player, uid, component, DrydockError(chatVerb, "drydock-error-carrier-station-only"));
        return true;
    }

    /// <summary>Refuses drydock actions from barred operators such as faction crews.</summary>
    private bool RefuseBarredOperator(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, DrydockConsoleVerb chatVerb)
    {
        if (!DrydockBarsOperator(player, component))
            return false;

        DenyWithReason(player, uid, component, DrydockError(chatVerb, "drydock-error-barred"));
        return true;
    }

    /// <summary>
    /// Moves a ship's deed onto the inserted card and removes it from every other card, so lost or
    /// stolen cards stop working.
    /// </summary>
    internal async Task<bool> TryReissueDeed(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, NetEntity shipNet, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.ReissueDeed;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-card"));
            return false;
        }

        // The same three conditions CanReissueDeedTo reads for the tab, split so each names itself.
        if (!HasComp<IdCardComponent>(targetId))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-card-not-id"));
            return false;
        }

        if (HasComp<ShipyardVoucherComponent>(targetId))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-card-voucher"));
            return false;
        }

        if (HasComp<ShuttleDeedComponent>(targetId))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-card-has-deed"));
            return false;
        }

        if (!TryGetOperatorAccount(player, out var account))
            return false;

        if (!TryGetEntity(shipNet, out var maybeGrid)
            || maybeGrid is not { } grid
            || TerminatingOrDeleted(grid)
            || !TryComp<ShipOwnershipComponent>(grid, out var ownership))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-reissue-ship-gone"));
            return false;
        }

        if (ownership.OwnerUserId.UserId != account)
        {
            RefuseAccess(uid, component, player, account, TryGetDrydockShipId(grid), Name(grid), ownership.OwnerUserId.UserId, null, "reissue deed",
                DrydockError(verb, "drydock-error-not-owner"));
            return false;
        }

        // Provisioned hulls are not the drydock's to re-key, and a hull mid-store is about to have
        // its deeds settled by the store itself. Owner and existence are already settled above, so
        // a hull missing from the civilian list is a faction or voucher one.
        if (HasComp<DrydockInProgressComponent>(grid))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-reissue-storing"));
            return false;
        }

        if (!CivilianShipsOut(account).Contains(grid))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-reissue-provisioned"));
            return false;
        }

        var loadedFromSave = TryComp<ShuttleDeedComponent>(grid, out var gridDeed) && gridDeed.LoadedFromSave;

        MintDeeds(targetId, grid, player);
        if (TryComp<ShuttleDeedComponent>(targetId, out var cardDeed))
        {
            // The sale rule rides the card; a reissue is not a way to make an unsellable hull sellable.
            cardDeed.LoadedFromSave = loadedFromSave;
            Dirty(targetId, cardDeed);
        }

        AddNewShuttleDeedAccessLevels(targetId, component);

        // Collected before acting, because removing inside the walk mutates what is being walked.
        // AllEntityQuery for the same reason as the count: a card can sit on a paused map.
        var stale = new List<EntityUid>();
        var deeds = AllEntityQuery<ShuttleDeedComponent>();
        while (deeds.MoveNext(out var holder, out var deed))
        {
            if (deed.ShuttleUid == grid && holder != grid && holder != targetId)
                stale.Add(holder);
        }

        foreach (var holder in stale)
            RemComp<ShuttleDeedComponent>(holder);

        _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Medium,
            $"{ToPrettyString(player):actor} reissued the deed to {ToPrettyString(grid)} onto {ToPrettyString(targetId)} via {ToPrettyString(uid)}, stripping {stale.Count} other card(s)");

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return true;
    }

    /// <summary>Whether the ship is docked to this console's station. Storing requires it.</summary>
    private bool IsDockedToStation(EntityUid shuttle, EntityUid station)
    {
        foreach (var dock in _docking.GetDocks(shuttle))
        {
            if (dock.Comp.DockedWith is not { } partner || !Exists(partner))
                continue;

            if (Transform(partner).GridUid is { } grid && _station.GetOwningStation(grid) == station)
                return true;
        }

        return false;
    }

    private static int SecondsLeft(DateTime expiresAt, DateTime now)
    {
        return (int)Math.Max(0, Math.Ceiling((expiresAt - now).TotalSeconds));
    }

    private int? CachedRetrieveCooldownSecondsLeft(Guid? account)
    {
        if (account is not { } id || !_retrieveCooldownEnds.TryGetValue(id, out var cooldowns))
            return null;

        var left = SecondsLeft(cooldowns.Time, DateTime.UtcNow);
        return left > 0 && cooldowns.RoundId == DrydockRoundId ? left : null;
    }

    private static int CooldownMinutes(int seconds)
    {
        return Math.Max(1, (int)Math.Ceiling(seconds / 60.0));
    }

    /// <summary>The ship's drydock id, or null if it was never stored.</summary>
    internal Guid? TryGetDrydockShipId(EntityUid grid)
    {
        return TryComp<DrydockIdentityComponent>(grid, out var identity) && identity.ShipId != Guid.Empty
            ? identity.ShipId
            : null;
    }

    /// <summary>
    /// The character's name if online, otherwise the account's last seen name, otherwise a
    /// placeholder.
    /// </summary>
    private string CaptainName(Guid userId, Dictionary<Guid, string> lastSeen)
    {
        if (_player.TryGetSessionById(new NetUserId(userId), out var session))
            return SessionDisplayName(session);

        return lastSeen.TryGetValue(userId, out var name) ? name : Loc.GetString("shipyard-console-transfer-someone");
    }

    private string SessionDisplayName(ICommonSession session)
    {
        if (session.AttachedEntity is { } ent && !TerminatingOrDeleted(ent))
        {
            var name = Name(ent).Trim();
            if (name.Length > 0)
                return name;
        }

        return session.Name;
    }

    /// <summary>
    /// The deed card at the top of the tab: the ship, time out, whether it's docked here and which
    /// free berths fit it.
    /// </summary>
    private DrydockDeedShipInfo? BuildDeedShip(EntityUid console, EntityUid targetId, List<DrydockShip> rows, List<DrydockBerthSlot> slots)
    {
        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttle
            || !TryComp<MapGridComponent>(shuttle, out var map))
        {
            return null;
        }

        var sizeClass = _drydockSizes.GetSizeClass((shuttle, map));
        var hullClass = sizeClass.ToString();

        DrydockShip? row = null;
        if (TryGetDrydockShipId(shuttle) is { } shipId)
            row = rows.FirstOrDefault(r => r.ShipGuid == shipId);

        int? minutesOut = row is { State: DrydockShipState.CheckedOut }
            ? (int)Math.Max(0, (DateTime.UtcNow - row.StateChangedAt).TotalMinutes)
            : null;

        // The same preference the store applies: the ship's own last berth if it is free and
        // fits, else the smallest free berth that fits. The dropdown lists the rest.
        var tooLarge = _drydock.ExceedsTileCap(shuttle, out var tiles) && !_configManager.GetCVar(TriadCCVars.DrydockIgnorePassMaxLimit);
        var fitting = tooLarge ? new List<int>() : FittingFreeBerths(slots, hullClass);
        var preferred = ShipSizeRules.PreferredBerth(fitting, row?.LastBerthId);

        var consoleStation = _station.GetOwningStation(console);
        var docked = consoleStation is { Valid: true } station && IsDockedToStation(shuttle, station);

        var shuttleStation = _station.GetOwningStation(shuttle);
        var isCarrierHost = shuttleStation == consoleStation;

        return new DrydockDeedShipInfo(GetFullName(deed), hullClass, minutesOut, preferred, fitting, docked,
            tooLarge ? tiles : 0, _drydock.MaxShipTiles, isCarrierHost);
    }

    /// <summary>Free berths the ship fits, smallest first.</summary>
    private static List<int> FittingFreeBerths(List<DrydockBerthSlot> slots, string? hullClass)
    {
        return ShipSizeRules.OrderByFitPreference(
                slots.Where(s => s.Occupant == null && ShipSizeRules.Fits(hullClass, s.Berth.MaxSizeClass)),
                s => s.Berth.MaxSizeClass,
                s => s.Berth.BerthId)
            .Select(s => s.Berth.BerthId)
            .ToList();
    }

    /// <summary>
    /// Starts a drydock refresh without waiting. Every handler that publishes console state must
    /// call this, or the tab shows stale data.
    /// </summary>
    internal void KickDrydockRefresh(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled))
            return;

        _ = RefreshDrydockStateSafe(uid, component, player, uiKey);
    }

    private async Task RefreshDrydockStateSafe(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey)
    {
        try
        {
            await RefreshDrydockState(uid, component, player, uiKey);
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: refreshing the tab on {ToPrettyString(uid)} for {ToPrettyString(player)} threw: {e}");
        }
    }

    /// <summary>Refreshes every open drydock tab for this account.</summary>
    internal void KickDrydockRefreshForAccount(Guid userId)
    {
        KickDrydockRefreshWhere(actorUserId => actorUserId == userId);
    }

    /// <summary>Refreshes every open drydock tab.</summary>
    internal void KickDrydockRefreshAll()
    {
        KickDrydockRefreshWhere(_ => true);
    }

    private void KickDrydockRefreshWhere(Func<Guid, bool> accountMatches)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled))
            return;

        var query = EntityQueryEnumerator<ShipyardConsoleComponent>();
        while (query.MoveNext(out var uid, out var console))
        {
            foreach (var key in Enum.GetValues<ShipyardConsoleUiKey>())
            {
                foreach (var viewer in _ui.GetActors(uid, key))
                {
                    if (TryComp<ActorComponent>(viewer, out var actor) && accountMatches(actor.PlayerSession.UserId.UserId))
                        KickDrydockRefresh(uid, console, viewer, key);
                }
            }
        }
    }

    /// <summary>
    /// Builds the drydock tab state. Without a viewer it holds only what the console shows anyone,
    /// for the shared UI state; with one it adds that player's cached data.
    /// </summary>
    internal DrydockTabState BuildDrydockState(EntityUid uid, EntityUid? viewerUid = null)
    {
        // The same floor the offer itself applies, so the prompt never promises less than an offer gets.
        var offerMinutes = (int)Math.Ceiling(Math.Max(60, _configManager.GetCVar(TriadCCVars.DrydockTransferOfferSeconds)) / 60.0);
        var enabled = _configManager.GetCVar(TriadCCVars.DrydockEnabled);
        var prices = DrydockBerthPrices();

        if (!TryComp<ShipyardConsoleComponent>(uid, out var console))
            return DrydockTabState.Empty with { DrydockEnabled = enabled, BerthPrices = prices, TransferOfferMinutes = offerMinutes };

        var carrier = CarrierRulesFor(uid);
        DrydockViewer? viewer = null;
        if (viewerUid is { } viewerEnt)
            console.DrydockViewers.TryGetValue(viewerEnt, out viewer);

        return (viewer?.Tab ?? DrydockTabState.Empty) with
        {
            CarrierDrydock = carrier != null,
            CarrierMaxClass = carrier?.MaxShip.ToString(),
            CarrierMinHostClass = carrier?.MinHost.ToString(),
            CarrierHostTooSmall = carrier?.HostTooSmall ?? false,
            CarrierTakesDeedShip = carrier is { } rules
                && TryComp<ShuttleDeedComponent>(console.TargetIdSlot.ContainerSlot?.ContainedEntity, out var carrierDeed)
                && carrierDeed.ShuttleUid is { Valid: true } deedShuttle
                && CarrierTakes(rules, CarrierHullClass(deedShuttle)),
            DrydockEnabled = enabled,
            BerthPrices = prices,
            DeedOwnerUserId = DeedOwnerAccount(console),
            TransferOfferMinutes = offerMinutes,
            ImportableShips = viewer?.Importables ?? new(),
            ImportEnabled = enabled && carrier == null && _configManager.GetCVar(TriadCCVars.DrydockImportEnabled),
            DeedSale = DeedSaleFor(console.TargetIdSlot.ContainerSlot?.ContainedEntity, viewer?.Tab.DeedShip),
            RetrieveCooldownSecondsLeft = CachedRetrieveCooldownSecondsLeft(viewer?.For?.Account),
            StoreProgressPercent = console.DrydockProgressPercent,
        };
    }

    /// <summary>
    /// What the footer's sell button does with the inserted card's deed: sell, return a voucher
    /// ship, or nothing (stored ships sell from the drydock tab).
    /// </summary>
    internal ShipyardDeedSale DeedSaleFor(EntityUid? card, DrydockDeedShipInfo? deedShip = null)
    {
        if (card is not { Valid: true } id
            || !TryComp<ShuttleDeedComponent>(id, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttle)
        {
            return ShipyardDeedSale.None;
        }

        if (deed.PurchasedWithVoucher)
            return ShipyardDeedSale.Return;

        // MinutesOut is what the card reads "never stored" from: null unless a row has the hull
        // checked out. The identity alone is not proof, because a store mints it before its later
        // gates and one that fails leaves it on a hull with no row. It is only the fallback for a
        // card the console has not drawn yet, or that has since been swapped for another.
        // LoadedFromSave is not enough alone either, since a retrieve deliberately leaves that unset.
        var neverStored = deedShip != null && deedShip.Name == GetFullName(deed)
            ? deedShip.MinutesOut == null
            : TryGetDrydockShipId(shuttle) == null;

        if (_configManager.GetCVar(TriadCCVars.DrydockEnabled)
            && !HasComp<ShipSavingBlacklistComponent>(shuttle)
            && (deed.LoadedFromSave || !neverStored))
        {
            return ShipyardDeedSale.StoreFirst;
        }

        return ShipyardDeedSale.Sell;
    }

    /// <summary>Refuses a footer sale the console wouldn't offer.</summary>
    internal bool RefuseFooterSale(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, EntityUid card)
    {
        if (DeedSaleFor(card, ViewerDrydock(component, player).DeedShip) != ShipyardDeedSale.StoreFirst)
            return false;

        DenyWithReason(player, uid, component, DrydockError(DrydockConsoleVerb.Sell, "drydock-error-sell-store-first"));
        return true;
    }

    /// <summary>Owner of the ship on the inserted card's deed, so the client can show the lockout.</summary>
    private Guid? DeedOwnerAccount(ShipyardConsoleComponent console)
    {
        if (console.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId
            || !TryComp<ShuttleDeedComponent>(targetId, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttle
            || !TryComp<ShipOwnershipComponent>(shuttle, out var ownership))
        {
            return null;
        }

        return ownership.OwnerUserId.UserId;
    }

    /// <summary>
    /// The account behind the click. Drydock checks use the account, not the mind, since minds can
    /// go missing on revival.
    /// </summary>
    private bool TryGetOperatorAccount(EntityUid player, out Guid userId)
    {
        userId = default;
        if (!TryComp<ActorComponent>(player, out var actor))
            return false;

        userId = actor.PlayerSession.UserId.UserId;
        return true;
    }

    /// <summary>
    /// Whether the operator is barred from the drydock: faction crews via their job's blacklist
    /// component, or the console's own whitelist and blacklist.
    /// </summary>
    private bool DrydockBarsOperator(EntityUid player, ShipyardConsoleComponent component)
    {
        return HasComp<ShipSavingBlacklistComponent>(player) || !IsShipSaveWhitelistValid(player, component);
    }

    /// <summary>Refuses a request for something the sender doesn't own and logs it to the timeline.</summary>
    private void RefuseAccess(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid actor, Guid? shipGuid, string? shipName, Guid? ownerUserId, int? berthId, string verb, string reason)
    {
        Log.Info($"Drydock: {verb} by {ToPrettyString(player)} ({actor}) refused, not the owner of {shipName ?? shipGuid?.ToString() ?? $"berth {berthId}"}.");

        _ = WriteRefusalAsync(new DrydockAudit
        {
            ShipGuid = shipGuid,
            ShipName = shipName,
            BerthId = berthId,
            Action = DrydockAuditAction.AccessRefused,
            ActorUserId = actor,
            SubjectUserId = ownerUserId,
            RoundId = DrydockRoundId,
            Reason = verb,
        });

        DenyWithReason(player, uid, component, reason);
    }

    private async Task WriteRefusalAsync(DrydockAudit entry)
    {
        try
        {
            await _drydockStore.WriteAudit(entry);
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: refused-access audit row could not be written: {e.Message}");
        }
    }

    /// <summary>Republishes the console's whole UI state.</summary>
    private void RefreshDrydockUi(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey)
    {
        if (!TryComp<BankAccountComponent>(player, out var bank))
            return;

        var targetId = component.TargetIdSlot.ContainerSlot?.ContainedEntity;
        TryComp<ShuttleDeedComponent>(targetId, out var deed);

        var sellValue = 0;
        if (deed?.ShuttleUid is { } deedShuttle && Exists(deedShuttle))
        {
            sellValue = AppraiseHull(deedShuttle);
            sellValue = CalculateShipResaleValue((uid, component), sellValue);
        }

        RefreshState(
            uid,
            bank.Balance,
            true,
            deed != null ? GetFullName(deed) : null,
            sellValue,
            targetId,
            uiKey,
            HasComp<ShipyardVoucherComponent>(targetId));
    }

    /// <summary>
    /// Sends each player with the console open their own drydock tab and balance. Called after
    /// every shared state publish, since the card and deed parts of the tab change with it.
    /// </summary>
    internal void SendDrydockToViewers(EntityUid uid, ShipyardConsoleUiKey uiKey)
    {
        if (!TryComp<ShipyardConsoleComponent>(uid, out var console))
            return;

        foreach (var actor in _ui.GetActors(uid, uiKey))
        {
            if (!console.DrydockViewers.ContainsKey(actor) || !TryComp<BankAccountComponent>(actor, out var bank))
                continue;

            _ui.ServerSendUiMessage(uid, uiKey, new ShipyardConsoleDrydockViewerMessage(BuildDrydockState(uid, actor), bank.Balance), actor);
        }
    }

    // ---------------------------------------------------------------- Store and retrieve

    /// <summary>
    /// Console side of a store: find the ship from the card's deed, check the operator owns it, run
    /// the pipeline, clean up the card. Ownership comes from the ship, not the card. Returns null
    /// if refused before the pipeline started.
    /// </summary>
    internal async Task<(DrydockStoreResult Result, Guid? ShipId)?> TryDrydockStore(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey, int? berthId = null, bool clean = false)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Store;

        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-store-no-card"));
            return null;
        }

        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed) || deed.ShuttleUid is not { Valid: true } shuttleUid)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-store-no-deed"));
            return null;
        }

        if (RefuseBarredOperator(uid, component, player, verb))
            return null;

        if (!TryGetOperatorAccount(player, out var operatorAccount))
            return null;

        // No account owns it, so nobody can put it away. Not a forged message and not somebody
        // else's ship, so it is a refusal and not a timeline row.
        if (!TryComp<ShipOwnershipComponent>(shuttleUid, out var ownership))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-store-unowned"));
            return null;
        }

        if (ownership.OwnerUserId.UserId != operatorAccount)
        {
            // A ship that has been stored before carries its id; a new hull has none yet, and the
            // refusal is filed against the actor alone.
            RefuseAccess(uid, component, player, operatorAccount, TryGetDrydockShipId(shuttleUid), Name(shuttleUid), ownership.OwnerUserId.UserId, null, "store",
                DrydockError(verb, "drydock-error-not-owner"));
            return null;
        }

        // The hull itself: a faction vessel carries the blacklist on its grid, and a deed bought on
        // a voucher says so. Both are what the ship-save path refuses, for the same reason.
        if (HasComp<ShipSavingBlacklistComponent>(shuttleUid))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-store-faction-ship"));
            return null;
        }

        if (deed.PurchasedWithVoucher)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-store-voucher-ship"));
            return null;
        }

        // A store is a hand-over at a berth. The ship has to be docked to the station this console
        // belongs to, not parked somewhere in the sector while its captain files it remotely.
        if (_station.GetOwningStation(uid) is not { Valid: true } station)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-station"));
            return null;
        }

        // Ahead of the docked gate, because a store already in flight has undocked the hull and moved
        // it to a private map: every gate below would then refuse it for the wrong reason and tell
        // the captain their ship is not docked for the length of the store. The pipeline's own
        // re-entrancy sentinel is the marker, read here because the pipeline is only reached past
        // these gates.
        if (HasComp<DrydockInProgressComponent>(shuttleUid))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, DrydockStoreErrorKey(DrydockStoreResult.InProgress)));
            return (DrydockStoreResult.InProgress, null);
        }

        if (!IsDockedToStation(shuttleUid, station))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-store-not-docked"));
            return null;
        }

        if (RefuseAtCarrier(uid, component, player, verb, clean, CarrierHullClass(shuttleUid)))
            return null;

        // This is the only layer that holds the console, the operator and the interface key at
        // once, so the pipeline is handed a delegate rather than being told about any of them. The
        // station goes with it because the store now moves the hull onto a private map before it
        // does any work, and the unwind needs somewhere to put it back that it cannot re-derive
        // from a grid sitting on that map.
        DrydockProgressCallback onProgress = (percent, _) =>
            PushDrydockProgress(uid, component, player, uiKey, DrydockProgressKind.Store, percent);

        (DrydockStoreResult Result, Guid? ShipId) result;
        try
        {
            var ignoreTileCap = _configManager.GetCVar(TriadCCVars.DrydockIgnorePassMaxLimit);
            result = await _drydock.TryStoreShip(shuttleUid, ownership.OwnerUserId.UserId, DrydockRoundId, berthId, station, onProgress, ownerUid: player, shipyardConsole: (uid, component), clean: clean, ignoreTileCap: ignoreTileCap);
        }
        finally
        {
            // Every path out of here runs a refresh, and a refresh publishes the cached percentage
            // to whoever opens this console next. A cancellation throws past every one of those
            // return sites, so the clear is a finally: a stale figure would otherwise sit in the
            // cache for the rest of the round and draw a busy button at an idle console.
            ClearDrydockProgress(uid, component);
        }

        // The write yielded. The store itself has already succeeded or refused; everything below is
        // the console epilogue.
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return result;

        if (result.Result != DrydockStoreResult.Success)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, DrydockStoreErrorKey(result.Result), ("max", _drydock.MaxShipTiles)));
            await RefreshAfterRefusal(uid, component, player, uiKey);
            return result;
        }

        var name = GetFullName(deed);
        SendSaveMessage(uid, deed.ShuttleOwner!, name, component.ShipyardChannel, player, secret: false, berthId.ToString() ?? "?");
        if (component.SecretShipyardChannel is { } secretChannel)
            SendSaveMessage(uid, deed.ShuttleOwner!, name, secretChannel, player, secret: true);

        // The grid is gone, so the card deed now points at nothing. Strip it as the sell path does;
        // the ship's durable identity is the database row, not this card.
        if (!TerminatingOrDeleted(targetId))
            RemComp<ShuttleDeedComponent>(targetId);

        if (result.ShipId is { } storedId)
            RecordCaptain(storedId, player);

        PlayConfirmSound(player, uid, component);

        await RefreshDrydockState(uid, component, player, uiKey);
        return result;
    }

    /// <summary>
    /// Console side of a retrieve: check the card, run the pipeline, then mint the deed. The
    /// pipeline itself checks ownership.
    /// </summary>
    internal async Task<EntityUid?> TryDrydockRetrieve(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Retrieve;

        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-card"));
            return null;
        }

        // Before the tax, so a refused carrier retrieve costs nothing.
        if (CarrierRulesFor(uid) != null)
        {
            var carried = await _drydockStore.GetShipHeader(shipId);
            if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
                return null;

            if (RefuseAtCarrier(uid, component, player, verb, false, CarrierStoredClass(carried?.SizeClass, carried?.VesselProto)))
                return null;
        }

        // One ship per card is card capacity, not duplicate prevention: the row state is what stops
        // a ship existing twice. Refusing here keeps a card from carrying two claims at once.
        if (HasComp<ShuttleDeedComponent>(targetId))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-card-has-deed"));
            return null;
        }

        if (RefuseBarredOperator(uid, component, player, verb))
            return null;

        // A voucher is a claim on a new hull from the faction's list, not a card a stored ship can
        // be called in on. The ship-load path refuses it for the same reason.
        if (HasComp<ShipyardVoucherComponent>(targetId))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-card-voucher"));
            return null;
        }

        if (!TryGetOperatorAccount(player, out var operatorAccount))
            return null;

        var cooldownLeft = CachedRetrieveCooldownSecondsLeft(operatorAccount);
        if (cooldownLeft is { } secondsLeft)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-retrieve-cooldown",
                ("minutes", CooldownMinutes(secondsLeft))));
            return null;
        }

        var taxes = await _drydockStore.GetCurrentRetrieveTaxes(operatorAccount);

        // Tax them if they weren't already taxed this round
        if (!_lastTaxedShips.TryGetValue(shipId, out var lastTaxedRound)
            || lastTaxedRound != DrydockRoundId)
        {
            if (HasComp<BankAccountComponent>(player)
                && taxes.TryGetValue(shipId, out var tax) && tax is { } taxAmount)
            {
                if (_bank.TryBankWithdraw(player, taxAmount))
                {
                    _lastTaxedShips[shipId] = DrydockRoundId ?? 0;
                    RouteDrydockTaxToAccountsEvenly(component.TaxAccounts.Keys, taxAmount);
                }
                else
                {
                    DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-retrieve-no-funds-for-tax"));
                    return null;
                }
            }
        }

        if (_station.GetOwningStation(uid) is not { Valid: true } station)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-station"));
            return null;
        }

        // Check if the maximum ships out threshold was reached
        if (HasShipOut(operatorAccount))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-retrieve-ship-out"));
            return null;
        }

        _retrievesInFlight.Add(operatorAccount);
        try
        {
            return await RetrieveAfterGates(uid, component, player, shipId, uiKey, targetId, operatorAccount, station);
        }
        finally
        {
            _retrievesInFlight.Remove(operatorAccount);
        }
    }

    /// <summary>The retrieve after its checks pass, while the account's retrieve lock is held.</summary>
    private async Task<EntityUid?> RetrieveAfterGates(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, ShipyardConsoleUiKey uiKey, EntityUid targetId, Guid operatorAccount, EntityUid station)
    {
        // The pipeline re-reads the owner and refuses on its own; this earlier read is what turns
        // a forged retrieve into a timeline row rather than a silent null.
        var header = await _drydockStore.GetShipHeader(shipId);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return null;

        if (header != null && header.OwnerUserId != operatorAccount)
        {
            RefuseAccess(uid, component, player, operatorAccount, shipId, header.ShipName, header.OwnerUserId, header.BerthId, "retrieve",
                DrydockError(DrydockConsoleVerb.Retrieve, "drydock-error-not-owner"));
            return null;
        }

        DrydockProgressCallback onProgress = (percent, _) =>
            PushDrydockProgress(uid, component, player, uiKey, DrydockProgressKind.Retrieve, percent);

        DrydockRetrieve retrieve;
        try
        {
            retrieve = await _drydock.TryRetrieveShip(shipId, operatorAccount, station, DrydockRoundId, onProgress);
        }
        finally
        {
            // Same reason as the store's: the cached figure outlives a cancellation otherwise, and
            // every refresh below would publish it to the next person at this console.
            ClearDrydockProgress(uid, component);
        }

        if (!retrieve.Succeeded)
        {
            if (!TerminatingOrDeleted(player))
            {
                // A success with no grid is not a refusal the pipeline names, so it reads as the
                // generic error rather than as a mapped reason.
                var reason = retrieve.Result == DrydockRetrieveResult.Success
                    ? DrydockError(DrydockConsoleVerb.Retrieve, "drydock-error-exception")
                    : DrydockError(DrydockConsoleVerb.Retrieve, DrydockRetrieveErrorKey(retrieve.Result));
                DenyWithReason(player, uid, component, reason);
            }

            await RefreshAfterRefusal(uid, component, player, uiKey);
            return null;
        }

        var grid = retrieve.Grid!.Value;

        // The read yielded and the card may be gone. The ship is already docked and its row is
        // checked out, so skipping the mint is recoverable through an admin: the console cannot
        // store a hull no card carries a deed to, but an impound takes it and a release puts it
        // back in a berth for nothing. Throwing out of an async void handler is not recoverable.
        if (TerminatingOrDeleted(targetId) || TerminatingOrDeleted(player))
            return grid;

        MintDeeds(targetId, grid, player);
        AddNewShuttleDeedAccessLevels(targetId, component);
        AddCompanyInformation(targetId, grid);
        AddRetrievedShuttleRecord(component, grid, player);

        // The rest of what a purchase and a ship load do for their captain, in their order (the
        // list is the ship-load path's, walked with its author): a station record on
        // the ship's own station, ship access on every door and locker, the grid-split lifecycle
        // marker, the permits claimed by whoever is retrieving and anyone else's seized, and the
        // shipyard channel hearing about it. Not the direction message: a success writes nothing to
        // the captain's chat, and the tab already shows the ship out. Ownership is the drydock's own step, since
        // the row, not the card, says who owns a retrieved ship. Console locks are the drydock's
        // too, because they hold the grid uid, which only the retrieve knows.
        if (_station.GetOwningStation(grid) is { Valid: true } shipStation)
            EnsureCaptainStationRecord(shipStation, targetId, player);

        _shipLoadRespawn.RespawnMarkedEntities(grid);
        _shipyardDirection.SendShipDirectionMessage(player, grid);

        AddShipAccessToEntities(grid);
        EnsureComp<LinkedLifecycleGridParentComponent>(grid);
        _contrabandPermit.InitializePermitItemsOnGrid(grid, player);

        var gridName = Name(grid);
        SendPurchaseMessage(uid, player, gridName, component.ShipyardChannel, secret: false);
        if (component.SecretShipyardChannel is { } secretChannel)
            SendPurchaseMessage(uid, player, gridName, secretChannel, secret: true);

        RecordCaptain(shipId, player);
        PlayConfirmSound(player, uid, component);
        BeginRetrieveCooldown(operatorAccount);

        await RefreshDrydockState(uid, component, player, uiKey);
        return grid;
    }

    internal void BeginRetrieveCooldown(Guid account)
    {
        var cooldown = _configManager.GetCVar(TriadCCVars.DrydockRetrieveCooldownSeconds);
        if (cooldown <= 0)
            return;

        var end = DateTime.UtcNow + TimeSpan.FromSeconds(cooldown);
        _retrieveCooldownEnds[account] = (end, DrydockRoundId ?? 0);
    }

    private void SendSaveMessage(EntityUid uid, string? player, string name, string shipyardChannel, EntityUid saver, bool secret, string berthId = "?")
    {
        var channel = _prototypeManager.Index<RadioChannelPrototype>(shipyardChannel);

        if (secret)
        {
            _chat.TrySendInGameICMessage(uid, Loc.GetString("shipyard-console-leaving-secret"), InGameICChatType.Speak, true);
        }
        else
        {
            _radio.SendRadioMessage(uid, Loc.GetString("shipyard-console-saved", ("owner", player!), ("vessel", name!), ("player", saver), ("berth", berthId)), channel, uid);
            _chat.TrySendInGameICMessage(uid, Loc.GetString("shipyard-console-saved", ("owner", player!), ("vessel", name!), ("player", saver), ("berth", berthId)), InGameICChatType.Speak, true);
        }
    }

    // ---------------------------------------------------------------- Berths

    /// <summary>
    /// Buys a berth for the operator's character. Takes the money first and refunds it if the berth
    /// can't be added.
    /// </summary>
    internal async Task<bool> TryBuyBerth(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, string sizeClassText, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.BuyBerth;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryComp<ActorComponent>(player, out var actor))
            return false;

        if (!ShipSizeRules.TryParseClass(sizeClassText, out var sizeClass))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-berth-class-unknown"));
            return false;
        }

        var price = DrydockBerthPrice(sizeClass);
        if (price <= 0)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-buy-berth-not-for-sale"));
            return false;
        }

        var owner = actor.PlayerSession.UserId.UserId;
        var character = _drydock.CharacterOf(player);
        var caps = DrydockCaps();
        var slots = await _drydockStore.GetBerths(owner);
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return false;

        var hit = DrydockBerthLimits.Check(caps, OwnBerthClasses(slots, character), sizeClass);
        if (hit != DrydockBerthLimitHit.None)
        {
            DenyWithReason(player, uid, component, DrydockLimitText(verb, hit, sizeClass));
            return false;
        }

        if (!_bank.TryBankWithdraw(player, price, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth }))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-funds", ("price", BankSystemExtensions.ToSpesoString(price))));
            return false;
        }

        var accounts = component.TaxAccounts.Keys;
        RouteDrydockTaxToAccountsEvenly(accounts, price);

        try
        {
            var (outcome, _) = await _drydockStore.TryAddBerth(owner, character, sizeClass, DrydockBerthKind.Purchased, price, owner, DrydockRoundId, caps);
            if (outcome != DrydockBerthResult.Success)
            {
                if (!TerminatingOrDeleted(player))
                {
                    RouteDrydockTaxToAccountsEvenly(accounts, -price);
                    _bank.TryBankDeposit(player, price, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth });
                    DenyWithReason(player, uid, component, BerthRefusalText(verb, outcome));
                }

                return false;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: berth purchase for {owner} failed after payment: {e.Message}");
            if (!TerminatingOrDeleted(player))
            {
                RouteDrydockTaxToAccountsEvenly(accounts, -price);
                _bank.TryBankDeposit(player, price, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth });
                ReportConsoleError(player, DrydockError(verb, "drydock-error-exception"));
            }

            return false;
        }

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return true;

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return true;
    }

    /// <summary>Sells one of the operator's empty berths for a share of its price.</summary>
    internal async Task<bool> TrySellBerth(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, int berthId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.SellBerth;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryComp<ActorComponent>(player, out var actor))
            return false;

        var owner = actor.PlayerSession.UserId.UserId;
        var (outcome, berth) = await _drydockStore.TryRemoveBerth(berthId, owner, DrydockAuditAction.BerthSale, owner, DrydockRoundId, _drydock.CharacterOf(player));

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return outcome == DrydockBerthResult.Success;

        if (outcome != DrydockBerthResult.Success || berth == null)
        {
            DenyWithReason(player, uid, component, BerthRefusalText(verb, outcome));
            return false;
        }

        var refund = (int)(berth.PricePaid * _configManager.GetCVar(TriadCCVars.DrydockBerthRefund));
        if (refund > 0)
        {
            RouteDrydockTaxToAccount(-refund);
            _bank.TryBankDeposit(player, refund, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth });
        }

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return true;
    }

    /// <summary>Upgrades a berth one class, charging the price difference.</summary>
    internal async Task<bool> TryUpgradeBerth(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, int berthId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.UpgradeBerth;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryComp<ActorComponent>(player, out var actor))
            return false;

        var owner = actor.PlayerSession.UserId.UserId;
        var character = _drydock.CharacterOf(player);
        var slots = await _drydockStore.GetBerths(owner);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return false;

        var slot = slots.FirstOrDefault(s => s.Berth.BerthId == berthId);
        if (slot == null || slot.Berth.CharacterIndex is { } berthCharacter && character is { } c && berthCharacter != c)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-berth-not-yours"));
            return false;
        }

        if (!ShipSizeRules.TryParseClass(slot.Berth.MaxSizeClass, out var current))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-berth-class-unknown"));
            return false;
        }

        if (ShipSizeRules.NextSizeClass(current) is not { } next)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-upgrade-berth-largest"));
            return false;
        }

        var caps = DrydockCaps();
        if (slot.Berth.CharacterIndex is { } owning)
        {
            var hit = DrydockBerthLimits.Check(caps, OwnBerthClasses(slots, owning), next, current);
            if (hit != DrydockBerthLimitHit.None)
            {
                DenyWithReason(player, uid, component, DrydockLimitText(verb, hit, next));
                return false;
            }
        }

        var delta = Math.Max(0, DrydockBerthPrice(next) - DrydockBerthPrice(current));
        if (delta > 0 && !_bank.TryBankWithdraw(player, delta, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth }))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-funds", ("price", BankSystemExtensions.ToSpesoString(delta))));
            return false;
        }

        var accounts = component.TaxAccounts.Keys;
        if (delta > 0)
            RouteDrydockTaxToAccountsEvenly(accounts, delta);

        var outcome = await _drydockStore.TryUpgradeBerth(berthId, owner, next, delta, owner, DrydockRoundId, character, caps);
        return await FinishVerb(uid, component, player, uiKey, outcome == DrydockBerthResult.Success, () => BerthRefusalText(verb, outcome), onDeny: () =>
        {
            if (delta > 0)
            {
                RouteDrydockTaxToAccountsEvenly(accounts, -delta);
                _bank.TryBankDeposit(player, delta, new MarketRecord { Kind = MarketTransactionKind.DrydockBerth });
            }
        });
    }

    // ---------------------------------------------------------------- Transfer

    /// <summary>
    /// Offers a stored ship to another player, who must be online. The ship is held in escrow until
    /// they answer or it expires.
    /// </summary>
    internal async Task<bool> TryOfferTransfer(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, Guid recipient, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.OfferTransfer;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryGetOperatorAccount(player, out var owner))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-account"));
            return false;
        }

        if (recipient == owner)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-offer-self"));
            return false;
        }

        // The account behind the click must own the row. The card in the slot says nothing here,
        // and this is checked before anything about the recipient so a forged offer of someone
        // else's ship lands on the timeline whoever it was addressed to.
        if (await GateOwnedShip(uid, component, player, shipId, owner, "transfer", verb, DrydockShipState.Stored) is null)
            return false;

        if (!_player.TryGetSessionById(new NetUserId(recipient), out _))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-offer-recipient-offline"));
            return false;
        }

        var seconds = Math.Max(60, _configManager.GetCVar(TriadCCVars.DrydockTransferOfferSeconds));
        var (outcome, transfer) = await _drydockStore.TryOfferTransfer(shipId, owner, recipient, TimeSpan.FromSeconds(seconds), DrydockRoundId, SelectedCharacter(new NetUserId(recipient)));
        return await FinishVerb(uid, component, player, uiKey, outcome == DrydockBerthResult.Success && transfer != null,
            () => BerthRefusalText(verb, outcome),
            onSuccess: () => KickDrydockRefreshForAccount(recipient));
    }

    /// <summary>Withdraws an offer; the ship leaves escrow.</summary>
    internal async Task<bool> TryCancelTransfer(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, long transferId, ShipyardConsoleUiKey uiKey)
    {
        return await TryEndTransfer(uid, component, player, transferId, DrydockTransferResolution.Cancelled, uiKey);
    }

    /// <summary>Declines an offer; the ship goes back to the owner.</summary>
    internal async Task<bool> TryDeclineTransfer(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, long transferId, ShipyardConsoleUiKey uiKey)
    {
        return await TryEndTransfer(uid, component, player, transferId, DrydockTransferResolution.Declined, uiKey);
    }

    private async Task<bool> TryEndTransfer(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, long transferId, DrydockTransferResolution resolution, ShipyardConsoleUiKey uiKey)
    {
        // Cancel is the owner's verb and decline the recipient's.
        var chatVerb = resolution == DrydockTransferResolution.Cancelled
            ? DrydockConsoleVerb.CancelTransfer
            : DrydockConsoleVerb.DeclineTransfer;

        if (RefuseCarrierBusiness(uid, component, player, chatVerb))
            return false;

        if (RefuseBarredOperator(uid, component, player, chatVerb))
            return false;

        if (!TryGetOperatorAccount(player, out var operatorAccount))
            return false;

        var pending = await _drydockStore.GetPendingTransfer(transferId);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return false;

        if (pending is not var (transfer, ship))
        {
            DenyWithReason(player, uid, component, DrydockError(chatVerb, "drydock-error-offer-not-open"));
            return false;
        }

        // The console never offers the other party's verb, so the wrong party here is a forged
        // message and goes on the timeline.
        var (rightParty, verb, notYoursKey) = resolution == DrydockTransferResolution.Cancelled
            ? (transfer.FromUserId, "cancel offer", "drydock-error-offer-not-made-by-you")
            : (transfer.ToUserId, "decline offer", "drydock-error-offer-not-addressed");
        if (rightParty != operatorAccount)
        {
            RefuseAccess(uid, component, player, operatorAccount, ship.ShipGuid, ship.ShipName, ship.OwnerUserId, ship.BerthId, verb,
                DrydockError(chatVerb, notYoursKey));
            return false;
        }

        // Null is the store's only refusal here, and past the party check above it means the offer
        // stopped being pending between the read and the write.
        var resolved = await _drydockStore.TryResolveTransfer(transferId, resolution, operatorAccount, DrydockRoundId);
        return await FinishVerb(uid, component, player, uiKey, resolved != null,
            () => DrydockError(chatVerb, "drydock-error-offer-not-open"),
            onSuccess: () => KickDrydockRefreshForAccount(resolution == DrydockTransferResolution.Cancelled ? resolved!.ToUserId : resolved!.FromUserId));
    }

    /// <summary>
    /// Accepts an offer. The deadline and berth are checked again, so a stale alert or a full
    /// drydock is refused.
    /// </summary>
    internal async Task<bool> TryAcceptTransfer(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, long transferId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.AcceptTransfer;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryGetOperatorAccount(player, out var recipient))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-account"));
            return false;
        }

        // A card has to be in the slot. The tab lists against the account behind the click, not the
        // card, so this is not who the card belongs to; it is that a retrieve mints the deed onto
        // a card, and a recipient with none in cannot follow the accept with the retrieve.
        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true })
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-card"));
            return false;
        }

        var pending = await _drydockStore.GetPendingTransfer(transferId);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return false;

        if (pending is not var (transfer, ship))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-offer-not-open"));
            return false;
        }

        if (transfer.ToUserId != recipient)
        {
            RefuseAccess(uid, component, player, recipient, ship.ShipGuid, ship.ShipName, ship.OwnerUserId, ship.BerthId, "accept offer",
                DrydockError(verb, "drydock-error-offer-not-addressed"));
            return false;
        }

        var (outcome, _, acceptedName) = await _drydockStore.TryAcceptTransfer(transferId, recipient, DrydockRoundId, _drydock.CharacterOf(player));

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return outcome == DrydockBerthResult.Success;

        if (outcome != DrydockBerthResult.Success || acceptedName == null)
        {
            DenyWithReason(player, uid, component, BerthRefusalText(verb, outcome));
            return false;
        }

        RecordCaptain(ship.ShipGuid, player);
        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        KickDrydockRefreshForAccount(transfer.FromUserId);
        return true;
    }

    // ---------------------------------------------------------------- Sell, rename, move

    /// <summary>
    /// The shipyard's appraisal of a live ship. Saved at store time as the sell price basis.
    /// </summary>
    public int AppraiseHull(EntityUid grid)
    {
        return (int)_pricing.AppraiseGrid(grid, LacksPreserveOnSaleComp);
    }

    /// <summary>Calculates the retrieve tax for a grid.</summary>
    public int CalculateRetrieveTax(
        EntityUid grid,
        bool includeContents,
        out Dictionary<DrydockTaxType, (int ItemAmount, int TotalTax)> taxList)
    {
        taxList = new();

        var xform = Transform(grid);

        if (!TryGetDrydockTaxedEntities(xform, includeContents, out var taxedEntities))
            return 0;

        double taxed = 0;

        var idCounts = new Dictionary<string, int>();
        var completedFees = new List<string>();

        var materialInStorageCounts = new Dictionary<ProtoId<MaterialPrototype>, int>();

        foreach ((var ent, var taxedComp) in taxedEntities)
        {
            if (_materialStorageQuery.TryComp(ent, out var materialStorage)
                && (!TryComp<OreSiloClientComponent>(ent, out var siloClient) || siloClient.Silo == null))
            {
                var matStorage = materialStorage.Storage;

                foreach ((var material, _, _, _) in DrydockMaterialStorageTaxAmounts)
                {
                    if (matStorage.TryGetValue(material, out var amount) && amount > 0)
                    {
                        // Divide by 100 to normalize it into the stack amounts
                        materialInStorageCounts[material] = materialInStorageCounts.GetValueOrDefault(material, 0) + amount / 100;
                    }
                }

                // Fast path so the below logic doesn't run if it doesn't have a taxed value past the material storage
                if (taxedComp.FlatFee == null && taxedComp.Amount <= 0)
                    continue;
            }

            var value = 0;

            var stackAmount = 1;
            if (_stackQuery.TryComp(ent, out var stackComp))
                stackAmount = stackComp.Count;

            var id = taxedComp.TaxId;
            idCounts[id] = idCounts.GetValueOrDefault(id, 0) + stackAmount;

            // If there isn't a flat fee, then add the base value. Otherwise, check if it hit the minimum threshold.
            if (taxedComp.FlatFee == null && idCounts[id] >= taxedComp.MinimumThreshold)
            {
                value += taxedComp.Amount * stackAmount;
            }
            else if (idCounts[id] >= taxedComp.MinimumThreshold && !completedFees.Contains(id) && taxedComp.FlatFee != null)
            {
                value += taxedComp.FlatFee.Value;
                completedFees.Add(id);
            }

            if (taxList.TryGetValue(taxedComp.TaxType, out var taxInfo) && value > 0)
                taxList[taxedComp.TaxType] = (taxInfo.ItemAmount + stackAmount, taxInfo.TotalTax + value);
            else if (value > 0)
                taxList[taxedComp.TaxType] = (stackAmount, value);

            // Check solutions (i.e. puddles)
            if (taxedComp.CheckSolutionContainer && TryComp<SolutionContainerManagerComponent>(ent, out var solutionComp))
            {
                foreach (var (_, soln) in _solutionContainer.EnumerateSolutions((ent, solutionComp)))
                {
                    var solution = soln.Comp.Solution;
                    foreach (var (reagent, quanity) in solution.Contents)
                    {
                        if (!_prototypeManager.TryIndex(reagent.Prototype, out var reagentProto))
                            continue;

                        if (reagentProto.DrydockTaxFeePerUnit == null)
                            continue;

                        if (quanity < reagentProto.DrydockTaxMinQuantity)
                            continue;

                        var uncleanFee = reagentProto.DrydockTaxFeePerUnit.Value * quanity.Int();
                        var reagentFee = Math.Min(uncleanFee, reagentProto.DrydockMaxTaxFee);

                        if (taxList.TryGetValue(reagentProto.DrydockTaxType, out var reagentTaxInfo))
                            taxList[reagentProto.DrydockTaxType] = (reagentTaxInfo.ItemAmount + 1, reagentTaxInfo.TotalTax + reagentFee);
                        else
                            taxList[reagentProto.DrydockTaxType] = (1, reagentFee);

                        value += reagentFee;
                    }
                }
            }

            taxed += value;
        }

        foreach ((var material, var minAmount, var flatFlee, var taxType) in DrydockMaterialStorageTaxAmounts)
        {
            if (!materialInStorageCounts.TryGetValue(material, out var amount) || amount < minAmount)
                continue;

            if (taxList.TryGetValue(taxType, out var currentTaxInfo))
            {
                taxList[taxType] = (currentTaxInfo.ItemAmount + amount, currentTaxInfo.TotalTax + flatFlee);
            }
            else
            {
                taxList[taxType] = (amount, flatFlee);
            }

            taxed += flatFlee;
        }

        return (int)taxed;
    }

    private bool TryGetDrydockTaxedEntities(TransformComponent xform, bool recursive, out List<(EntityUid Entity, DrydockTaxedComponent Comp)> taxedEntities)
    {
        taxedEntities = new();

        var enumerator = xform.ChildEnumerator;
        while (enumerator.MoveNext(out var child))
        {
            if (_drydockTaxedQuery.TryComp(child, out var taxedComp))
                taxedEntities.Add((child, taxedComp));

            if (recursive && TryComp<ContainerManagerComponent>(child, out var containers))
            {
                foreach (var container in containers.Containers.Values)
                {
                    // We don't need to tax items used as parts for machines
                    if (container.ID == MachineFrameComponent.PartContainerName || container.ID == MachineFrameComponent.BoardContainerName)
                        continue;

                    foreach (var ent in container.ContainedEntities)
                    {
                        if (_drydockTaxedQuery.TryComp(ent, out var containerTaxedComp))
                            taxedEntities.Add((ent, containerTaxedComp));
                    }
                }
            }
        }

        return taxedEntities.Count > 0;
    }

    /// <summary>
    /// What selling a stored ship pays and what each tax account takes. Same maths as a live sale.
    /// </summary>
    public (int Gross, int Net, List<(SectorBankAccount Account, int Tax)> Taxes) DrydockSalePrice(Entity<ShipyardConsoleComponent> console, int appraisal)
    {
        var gross = console.Comp.IgnoreBaseSaleRate ? appraisal : (int)(appraisal * _baseSaleRate);
        gross = Math.Max(0, gross);

        var taxes = new List<(SectorBankAccount, int)>();
        var net = gross;
        foreach (var (account, coeff) in console.Comp.TaxAccounts)
        {
            var tax = CalculateSalesTax(gross, coeff);
            taxes.Add((account, tax));
            net -= tax;
        }

        return (gross, Math.Max(0, net), taxes);
    }

    /// <summary>Puts the stored name on a retrieved ship and its deed.</summary>
    public void StampStoredName(EntityUid grid, string fullName)
    {
        fullName = fullName.Trim();
        if (fullName.Length == 0)
            return;

        if (TryComp<ShuttleDeedComponent>(grid, out var deed))
        {
            var (name, suffix) = DrydockNameRules.SplitShuttleName(fullName);
            deed.ShuttleName = name;
            deed.ShuttleNameSuffix = suffix;
            Dirty(grid, deed);
        }

        _metaData.SetEntityName(grid, fullName);
    }

    /// <summary>
    /// Sells a stored ship. Money is paid after the row is marked sold.
    /// </summary>
    internal async Task<(bool Sold, int Price, bool Paid)> TrySellStoredShip(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Sell;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return (false, 0, false);

        if (RefuseBarredOperator(uid, component, player, verb))
            return (false, 0, false);

        if (!TryGetOperatorAccount(player, out var owner))
            return (false, 0, false);

        if (!HasComp<BankAccountComponent>(player))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-bank"));
            return (false, 0, false);
        }

        var header = await _drydockStore.GetShipHeader(shipId);
        var appraisals = await _drydockStore.GetCurrentAppraisals(owner);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return (false, 0, false);

        if (header != null && header.OwnerUserId != owner)
        {
            RefuseAccess(uid, component, player, owner, shipId, header.ShipName, header.OwnerUserId, header.BerthId, "sell",
                DrydockError(verb, "drydock-error-not-owner"));
            return (false, 0, false);
        }

        if (header == null)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-ship-not-found"));
            return (false, 0, false);
        }

        if (header.State != DrydockShipState.Stored)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-ship-not-stored"));
            return (false, 0, false);
        }

        if (!appraisals.TryGetValue(shipId, out var appraisal) || appraisal is not { } value)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-sell-no-appraisal"));
            return (false, 0, false);
        }

        var price = DrydockSalePrice((uid, component), value);
        var (outcome, soldName) = await _drydockStore.TrySellShip(shipId, owner, price.Net, value, DrydockRoundId);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return (outcome == DrydockBerthResult.Success, price.Net, false);

        if (outcome != DrydockBerthResult.Success || soldName == null)
        {
            DenyWithReason(player, uid, component, BerthRefusalText(verb, outcome));
            return (false, 0, false);
        }

        foreach (var (account, tax) in price.Taxes)
            _bank.TrySectorDeposit(account, tax, LedgerEntryType.ShipyardTax);

        var paid = price.Net <= 0 || _bank.TryBankDeposit(player, price.Net, new MarketRecord { Kind = MarketTransactionKind.ShipyardSale });
        if (!paid)
            Log.Error($"Drydock: {shipId} ({soldName}) was sold by {owner} for {price.Net} but the deposit to {ToPrettyString(player)} failed; the timeline row carries the amount.");

        _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low, $"{ToPrettyString(player):actor} scrapped stored ship {soldName} ({shipId}) for {price.Net} credits via {ToPrettyString(uid)}");

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return (true, price.Net, paid);
    }

    /// <summary>
    /// Updates the drydock row after a live shipyard sale, so a sold ship doesn't look stranded.
    /// </summary>
    internal void RecordDrydockLiveSale(Guid shipId, EntityUid player, int price, int appraisal)
    {
        if (!TryGetOperatorAccount(player, out var seller))
            return;

        _ = RecordDrydockLiveSaleAsync(shipId, seller, price, appraisal);
    }

    private async Task RecordDrydockLiveSaleAsync(Guid shipId, Guid seller, int price, int appraisal)
    {
        try
        {
            var (outcome, _) = await _drydockStore.TrySellLiveShip(shipId, seller, price, appraisal, DrydockRoundId);
            if (outcome != DrydockBerthResult.Success)
                Log.Warning($"Drydock: {shipId} was sold live at the shipyard but its row would not move to sold ({outcome}); the shipyard log carries the sale.");
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: recording the live sale of {shipId} threw: {e}");
        }
    }

    /// <summary>
    /// Renames a stored ship. The suffix is kept; the ship and deed get the new name on the next
    /// retrieve.
    /// </summary>
    internal async Task<bool> TryRenameStoredShip(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, string newName, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Rename;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryGetOperatorAccount(player, out var owner))
            return false;

        newName = newName.Trim();
        if (!DrydockNameRules.IsValidStoredShipName(newName))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-rename-invalid", ("max", ShuttleDeedComponent.MaxNameLength)));
            return false;
        }

        if (await GateOwnedShip(uid, component, player, shipId, owner, "rename", verb, DrydockShipState.Stored) is not { } header)
            return false;

        var (_, suffix) = DrydockNameRules.SplitShuttleName(header.ShipName);
        var fullName = suffix == null ? newName : $"{newName} {suffix}";

        var outcome = await _drydockStore.TryRenameShip(shipId, owner, fullName, DrydockRoundId);
        return await FinishVerb(uid, component, player, uiKey, outcome == DrydockBerthResult.Success, () => BerthRefusalText(verb, outcome));
    }

    /// <summary>Moves a stored ship to another empty berth of the owner's that fits.</summary>
    internal async Task<bool> TryMoveStoredShip(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, int berthId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Move;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryGetOperatorAccount(player, out var owner))
            return false;

        if (await GateOwnedShip(uid, component, player, shipId, owner, "move", verb, DrydockShipState.Stored) is null)
            return false;

        var outcome = await _drydockStore.TryMoveShip(shipId, berthId, owner, DrydockRoundId, "moved at the console");
        return await FinishVerb(uid, component, player, uiKey, outcome == DrydockBerthResult.Success, () => BerthRefusalText(verb, outcome));
    }

    // ---------------------------------------------------------------- The impound lot

    /// <summary>
    /// Pays the impound fee and returns the ship to one of the owner's berths. Takes the money
    /// first and refunds on any refusal. Refused if the fee changed since it was read.
    /// </summary>
    internal async Task<bool> TryRedeemImpound(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, int berthId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Reclaim;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryGetOperatorAccount(player, out var owner))
            return false;

        if (!HasComp<BankAccountComponent>(player))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-no-bank"));
            return false;
        }

        if (await GateOwnedShip(uid, component, player, shipId, owner, "reclaim", verb, DrydockShipState.Impounded) is not { } header)
            return false;

        if (!header.ImpoundRedeemable)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-impound-locked"));
            return false;
        }

        // The fee is owed to the Triad Frontier Administration, which has no account to receive it
        // until the economy update; RouteDrydockFeeToTfa is the seam that work fills in.
        var fee = header.ImpoundFee;
        if (fee > 0 && !_bank.TryBankWithdraw(player, fee, new MarketRecord { Kind = MarketTransactionKind.DrydockImpound }))
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-reclaim-funds", ("fee", BankSystemExtensions.ToSpesoString(fee))));
            return false;
        }

        var accounts = component.TaxAccounts.Keys;
        if (fee > 0)
            RouteDrydockTaxToAccountsEvenly(accounts, fee);

        var outcome = await _drydockStore.TryRedeemImpound(shipId, owner, berthId, fee, DrydockRoundId);

        if (outcome != DrydockBerthResult.Success)
        {
            // Nothing moved, so the money goes back to whoever is still standing there.
            if (fee > 0 && !TerminatingOrDeleted(player))
            {
                RouteDrydockTaxToAccountsEvenly(accounts, -fee);
                if (!_bank.TryBankDeposit(player, fee, new MarketRecord { Kind = MarketTransactionKind.DrydockImpound }))
                    Log.Error($"Drydock: reclaim of {shipId} by {owner} was refused ({outcome}) and the {fee} taken could not be returned to {ToPrettyString(player)}.");
            }

            if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
                return false;

            DenyWithReason(player, uid, component, BerthRefusalText(verb, outcome));
            await RefreshAfterRefusal(uid, component, player, uiKey);
            return false;
        }

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return true;

        _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low, $"{ToPrettyString(player):actor} reclaimed impounded ship {header.ShipName} ({shipId}) into berth {berthId} for {fee} credits via {ToPrettyString(uid)}");

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return true;
    }

    /// <summary>
    /// Gives up an impounded ship for nothing. Locked impounds are refused.
    /// </summary>
    internal async Task<bool> TryAbandonShip(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, ShipyardConsoleUiKey uiKey)
    {
        const DrydockConsoleVerb verb = DrydockConsoleVerb.Abandon;

        if (RefuseCarrierBusiness(uid, component, player, verb))
            return false;

        if (RefuseBarredOperator(uid, component, player, verb))
            return false;

        if (!TryGetOperatorAccount(player, out var owner))
            return false;

        if (await GateOwnedShip(uid, component, player, shipId, owner, "abandon", verb, DrydockShipState.Impounded) is not { } header)
            return false;

        if (!header.ImpoundRedeemable)
        {
            DenyWithReason(player, uid, component, DrydockError(verb, "drydock-error-impound-locked"));
            return false;
        }

        var (outcome, abandonedName) = await _drydockStore.TryAbandonShip(shipId, owner, DrydockRoundId);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return outcome == DrydockBerthResult.Success;

        if (outcome != DrydockBerthResult.Success || abandonedName == null)
        {
            DenyWithReason(player, uid, component, BerthRefusalText(verb, outcome));
            await RefreshAfterRefusal(uid, component, player, uiKey);
            return false;
        }

        _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low, $"{ToPrettyString(player):actor} abandoned impounded ship {abandonedName} ({shipId}) via {ToPrettyString(uid)}");

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return true;
    }

    // ---------------------------------------------------------------- Console errors

    /// <summary>Drydock actions whose refusals are shown in chat. Each has its own label.</summary>
    internal enum DrydockConsoleVerb : byte
    {
        Store,
        Retrieve,
        Purchase,
        BerthGrant,
        BuyBerth,
        SellBerth,
        UpgradeBerth,
        OfferTransfer,
        CancelTransfer,
        DeclineTransfer,
        AcceptTransfer,
        Sell,
        Rename,
        Move,
        Reclaim,
        Abandon,
        ReissueDeed,
        DeedAction,
    }

    /// <summary>Locale key for a verb's failure label.</summary>
    internal static string DrydockVerbKey(DrydockConsoleVerb verb)
    {
        return verb switch
        {
            DrydockConsoleVerb.Store => "drydock-error-verb-store",
            DrydockConsoleVerb.Retrieve => "drydock-error-verb-retrieve",
            DrydockConsoleVerb.Purchase => "drydock-error-verb-purchase",
            DrydockConsoleVerb.BerthGrant => "drydock-error-verb-berth-grant",
            DrydockConsoleVerb.BuyBerth => "drydock-error-verb-buy-berth",
            DrydockConsoleVerb.SellBerth => "drydock-error-verb-sell-berth",
            DrydockConsoleVerb.UpgradeBerth => "drydock-error-verb-upgrade-berth",
            DrydockConsoleVerb.OfferTransfer => "drydock-error-verb-offer",
            DrydockConsoleVerb.CancelTransfer => "drydock-error-verb-cancel-offer",
            DrydockConsoleVerb.DeclineTransfer => "drydock-error-verb-decline-offer",
            DrydockConsoleVerb.AcceptTransfer => "drydock-error-verb-accept-offer",
            DrydockConsoleVerb.Sell => "drydock-error-verb-sell",
            DrydockConsoleVerb.Rename => "drydock-error-verb-rename",
            DrydockConsoleVerb.Move => "drydock-error-verb-move",
            DrydockConsoleVerb.Reclaim => "drydock-error-verb-reclaim",
            DrydockConsoleVerb.Abandon => "drydock-error-verb-abandon",
            DrydockConsoleVerb.ReissueDeed => "drydock-error-verb-reissue-deed",
            DrydockConsoleVerb.DeedAction => "drydock-error-verb-deed-action",
            _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, null),
        };
    }

    /// <summary>Locale key for a store refusal.</summary>
    internal static string DrydockStoreErrorKey(DrydockStoreResult result)
    {
        return result switch
        {
            DrydockStoreResult.SerializeFailed => "drydock-error-store-serialize-failed",
            DrydockStoreResult.OrganicsAboard => "drydock-error-store-organics-aboard",
            DrydockStoreResult.HazardAboard => "drydock-error-store-hazard-aboard",
            DrydockStoreResult.ValidationFailed => "drydock-error-store-validation-failed",
            DrydockStoreResult.Disabled => "drydock-error-store-disabled",
            DrydockStoreResult.NoBerth => "drydock-error-store-no-berth",
            DrydockStoreResult.BerthTooSmall => "drydock-error-store-berth-too-small",
            DrydockStoreResult.InProgress => "drydock-error-store-in-progress",
            DrydockStoreResult.BerthOccupied => "drydock-error-berth-occupied",
            DrydockStoreResult.Cancelled => "drydock-error-interrupted",
            DrydockStoreResult.TooLarge => "drydock-error-store-too-large",
            DrydockStoreResult.Success => throw new ArgumentOutOfRangeException(nameof(result), result, "A successful store has no error line."),
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
        };
    }

    /// <summary>Locale key for a retrieve refusal.</summary>
    internal static string DrydockRetrieveErrorKey(DrydockRetrieveResult result)
    {
        return result switch
        {
            DrydockRetrieveResult.Disabled => "drydock-error-retrieve-disabled",
            DrydockRetrieveResult.NoStation => "drydock-error-retrieve-no-dock-grid",
            DrydockRetrieveResult.NoStagingMap => "drydock-error-retrieve-no-staging-map",
            DrydockRetrieveResult.NotFound => "drydock-error-retrieve-not-found",
            DrydockRetrieveResult.NotOwned => "drydock-error-not-owner",
            DrydockRetrieveResult.AlreadyOut => "drydock-error-retrieve-already-out",
            DrydockRetrieveResult.Impounded => "drydock-error-retrieve-impounded",
            DrydockRetrieveResult.InEscrow => "drydock-error-retrieve-in-escrow",
            DrydockRetrieveResult.Sold => "drydock-error-retrieve-sold",
            DrydockRetrieveResult.NotStored => "drydock-error-retrieve-not-stored",
            DrydockRetrieveResult.NoReadableRevision => "drydock-error-retrieve-unreadable",
            DrydockRetrieveResult.StationLost => "drydock-error-retrieve-station-lost",
            DrydockRetrieveResult.Cancelled => "drydock-error-interrupted",
            DrydockRetrieveResult.Destroyed => "drydock-error-retrieve-destroyed",
            DrydockRetrieveResult.Abandoned => "drydock-error-retrieve-abandoned",
            DrydockRetrieveResult.ContentDrift => "drydock-error-retrieve-content-drift",
            DrydockRetrieveResult.Success => throw new ArgumentOutOfRangeException(nameof(result), result, "A successful retrieve has no error line."),
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
        };
    }

    /// <summary>
    /// Locale key for a berth refusal. Some verbs have their own wording; everything else uses the
    /// result's general message.
    /// </summary>
    internal static string DrydockBerthErrorKey(DrydockConsoleVerb verb, DrydockBerthResult result)
    {
        return (verb, result) switch
        {
            (_, DrydockBerthResult.Success) => throw new ArgumentOutOfRangeException(nameof(result), result, "A successful write has no error line."),

            // TryRemoveBerth.
            (DrydockConsoleVerb.SellBerth, DrydockBerthResult.NotFound) => "drydock-error-berth-not-yours",
            (DrydockConsoleVerb.SellBerth, DrydockBerthResult.BerthOccupied) => "drydock-error-sell-berth-occupied",

            // TryUpgradeBerth. A wrong state past the console's own class check is another upgrade
            // that landed first.
            (DrydockConsoleVerb.UpgradeBerth, DrydockBerthResult.NotFound) => "drydock-error-berth-not-yours",
            (DrydockConsoleVerb.UpgradeBerth, DrydockBerthResult.WrongState) => "drydock-error-upgrade-berth-already",

            // TryOfferTransfer. The berth outcomes are the recipient's garage, not the owner's.
            (DrydockConsoleVerb.OfferTransfer, DrydockBerthResult.NoBerth) => "drydock-error-offer-recipient-no-berth",
            (DrydockConsoleVerb.OfferTransfer, DrydockBerthResult.BerthTooSmall) => "drydock-error-offer-recipient-too-small",
            (DrydockConsoleVerb.OfferTransfer, DrydockBerthResult.Conflict) => "drydock-error-offer-conflict",

            // TryAcceptTransfer.
            (DrydockConsoleVerb.AcceptTransfer, DrydockBerthResult.NotFound) => "drydock-error-offer-not-open",
            (DrydockConsoleVerb.AcceptTransfer, DrydockBerthResult.WrongState) => "drydock-error-accept-expired",
            (DrydockConsoleVerb.AcceptTransfer, DrydockBerthResult.NoBerth) => "drydock-error-accept-no-berth",
            (DrydockConsoleVerb.AcceptTransfer, DrydockBerthResult.BerthTooSmall) => "drydock-error-accept-berth-too-small",
            (DrydockConsoleVerb.AcceptTransfer, DrydockBerthResult.Conflict) => "drydock-error-accept-conflict",

            // The row is re-read inside each write, so these are the ship leaving the account
            // (offer, sale, rename, abandon) or leaving the stored state (offer, sale, rename, move)
            // after the console's own gate passed.
            (DrydockConsoleVerb.OfferTransfer or DrydockConsoleVerb.Sell or DrydockConsoleVerb.Rename or DrydockConsoleVerb.Abandon, DrydockBerthResult.NotFound) => "drydock-error-ship-not-found",
            (DrydockConsoleVerb.OfferTransfer or DrydockConsoleVerb.Sell or DrydockConsoleVerb.Rename or DrydockConsoleVerb.Move, DrydockBerthResult.WrongState) => "drydock-error-ship-not-stored",

            // TryMoveShip and TryRedeemImpound name a berth, so its checks are the named berth's.
            (DrydockConsoleVerb.Move or DrydockConsoleVerb.Reclaim, DrydockBerthResult.NotFound) => "drydock-error-berth-or-ship-not-yours",
            (DrydockConsoleVerb.Move or DrydockConsoleVerb.Reclaim, DrydockBerthResult.BerthTooSmall) => "drydock-error-named-berth-too-small",

            // TryRedeemImpound and TryAbandonShip.
            (DrydockConsoleVerb.Reclaim or DrydockConsoleVerb.Abandon, DrydockBerthResult.WrongState) => "drydock-error-impound-changed",
            (DrydockConsoleVerb.Reclaim, DrydockBerthResult.Conflict) => "drydock-error-reclaim-fee-changed",

            // Pairings the store does not produce for the verb, read as the value itself.
            (_, DrydockBerthResult.NoBerth) => "drydock-error-berth-no-berth",
            (_, DrydockBerthResult.BerthTooSmall) => "drydock-error-berth-too-small",
            (_, DrydockBerthResult.BerthOccupied) => "drydock-error-berth-occupied",
            (_, DrydockBerthResult.NotFound) => "drydock-error-berth-or-ship-not-yours",
            (_, DrydockBerthResult.WrongState) => "drydock-error-berth-wrong-state",
            (_, DrydockBerthResult.Conflict) => "drydock-error-berth-conflict",
            (_, DrydockBerthResult.BerthLimit) => "drydock-error-berth-limit",
            (_, DrydockBerthResult.BerthClassLimit) => "drydock-error-berth-class-limit",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
        };
    }

    /// <summary>Builds a drydock failure line with the verb's label.</summary>
    private string DrydockError(DrydockConsoleVerb verb, string key, params (string, object)[] args)
    {
        var all = new (string, object)[args.Length + 1];
        all[0] = ("verb", Loc.GetString(DrydockVerbKey(verb)));
        args.CopyTo(all, 1);
        return Loc.GetString(key, all);
    }

    /// <summary>The failure line for a berth refusal.</summary>
    private string BerthRefusalText(DrydockConsoleVerb verb, DrydockBerthResult outcome)
    {
        return outcome == DrydockBerthResult.Success
            ? DrydockError(verb, "drydock-error-exception")
            : DrydockError(verb, DrydockBerthErrorKey(verb, outcome), ("limit", _configManager.GetCVar(TriadCCVars.DrydockBerthLimit)));
    }

    /// <summary>The character slot the account has selected, or null if not cached.</summary>
    private int? SelectedCharacter(NetUserId userId)
    {
        return _prefManager.TryGetCachedPreferences(userId, out var prefs) ? prefs.SelectedCharacterIndex : null;
    }

    /// <summary>The berth limits for player actions.</summary>
    private DrydockBerthCaps DrydockCaps()
    {
        return DrydockBerthLimits.Caps(_prototypeManager, _configManager.GetCVar(TriadCCVars.DrydockBerthLimit));
    }

    /// <summary>Berth classes a character owns, as its limits count them.</summary>
    private static List<string> OwnBerthClasses(IEnumerable<DrydockBerthSlot> slots, int? character)
    {
        return character is { } c
            ? slots.Where(s => s.Berth.CharacterIndex == c).Select(s => s.Berth.MaxSizeClass).ToList()
            : new List<string>();
    }

    /// <summary>The refusal line for a berth limit, naming the class for a class limit.</summary>
    private string DrydockLimitText(DrydockConsoleVerb verb, DrydockBerthLimitHit hit, ShipSizeClass sizeClass)
    {
        return hit == DrydockBerthLimitHit.Class
            ? DrydockError(verb, "drydock-error-berth-class-limit-named", ("class", sizeClass.ToString()), ("limit", DrydockBerthLimits.ClassLimit(_prototypeManager, sizeClass) ?? 0))
            : DrydockError(verb, "drydock-error-berth-limit", ("limit", _configManager.GetCVar(TriadCCVars.DrydockBerthLimit)));
    }

    // ---------------------------------------------------------------- Helpers

    /// <summary>
    /// Sends the pipeline's progress to the player who pressed, and caches it so a reopened console
    /// shows it. Sent as a message instead of a full state to keep it cheap.
    /// </summary>
    private void PushDrydockProgress(EntityUid uid, ShipyardConsoleComponent component, EntityUid player,
        ShipyardConsoleUiKey uiKey, DrydockProgressKind kind, int percent)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return;

        component.DrydockProgressPercent = percent;

        _ui.ServerSendUiMessage(uid, uiKey, new ShipyardConsoleDrydockProgressMessage(kind, percent), player);
    }

    /// <summary>Clears this console's cached progress after an operation ends.</summary>
    private void ClearDrydockProgress(EntityUid uid, ShipyardConsoleComponent component)
    {
        if (TerminatingOrDeleted(uid))
            return;

        component.DrydockProgressPercent = null;
    }

    /// <summary>
    /// Sends a state after a refusal so the client takes down its progress indicator. Errors are
    /// logged and ignored.
    /// </summary>
    private async Task RefreshAfterRefusal(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return;

        try
        {
            await RefreshDrydockState(uid, component, player, uiKey);
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: state refresh after a refusal at {ToPrettyString(uid)} threw: {e.Message}");
        }
    }

    /// <summary>
    /// Shared check for stored or impounded ship actions: the ship exists, the operator owns it, it
    /// belongs to their current character and is in the right state. Refuses with a chat reason and
    /// returns null otherwise.
    /// </summary>
    private async Task<DrydockShip?> GateOwnedShip(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, Guid shipId, Guid owner, string verb, DrydockConsoleVerb chatVerb, DrydockShipState requiredState)
    {
        var header = await _drydockStore.GetShipHeader(shipId);

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return null;

        if (header != null && header.OwnerUserId != owner)
        {
            RefuseAccess(uid, component, player, owner, shipId, header.ShipName, header.OwnerUserId, header.BerthId, verb,
                DrydockError(chatVerb, "drydock-error-not-owner"));
            return null;
        }

        if (header == null)
        {
            DenyWithReason(player, uid, component, DrydockError(chatVerb, "drydock-error-ship-not-found"));
            return null;
        }

        if (header.CharacterIndex is { } shipCharacter && _drydock.CharacterOf(player) is { } operatorCharacter && shipCharacter != operatorCharacter)
        {
            DenyWithReason(player, uid, component, DrydockError(chatVerb, "drydock-error-ship-other-character"));
            return null;
        }

        if (header.State != requiredState)
        {
            var key = requiredState == DrydockShipState.Impounded ? "drydock-error-ship-not-impounded" : "drydock-error-ship-not-stored";
            DenyWithReason(player, uid, component, DrydockError(chatVerb, key));
            return null;
        }

        return header;
    }

    /// <summary>
    /// Finishes a drydock action: on refusal runs onDeny, plays the deny sound and shows the
    /// reason; on success plays the confirm sound, refreshes and runs onSuccess.
    /// </summary>
    private async Task<bool> FinishVerb(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey, bool success, Func<string> denyReason, Action? onDeny = null, Action? onSuccess = null)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return success;

        if (!success)
        {
            onDeny?.Invoke();
            DenyWithReason(player, uid, component, denyReason());
            return false;
        }

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        onSuccess?.Invoke();
        return true;
    }

    /// <summary>
    /// Mints the card and grid deeds a retrieved ship needs. The grid deed is only minted if the
    /// document didn't bring one, which legacy imports never do.
    /// </summary>
    internal void MintDeeds(EntityUid targetId, EntityUid shuttleUid, EntityUid player)
    {
        TryComp<ShuttleDeedComponent>(shuttleUid, out var gridDeed);
        var name = gridDeed != null ? GetFullName(gridDeed) : Name(shuttleUid);
        var owner = Name(player).Trim();

        var deed = EnsureComp<ShuttleDeedComponent>(targetId);
        AssignShuttleDeedProperties(deed, shuttleUid, name, owner, purchasedWithVoucher: false);
        deed.DeedHolder = targetId;

        if (gridDeed == null)
        {
            // The name is the row's, already stamped onto the grid by the retrieve. Not
            // loadedFromSave, deliberately: that flag bars a sale at any shipyard console, and a
            // retrieved hull is meant to sell like a purchased one whichever way it got here.
            gridDeed = EnsureComp<ShuttleDeedComponent>(shuttleUid);
            AssignShuttleDeedProperties(gridDeed, shuttleUid, name, owner, purchasedWithVoucher: false);
        }

        // The grid-side deed tracks which card currently holds it; retrieve's rebind left that
        // blank because the card it pointed at did not survive the store.
        gridDeed.DeedHolder = targetId;
        Dirty(shuttleUid, gridDeed);
    }

    /// <summary>
    /// Applies the vessel prototype's added components to a retrieved ship, as a purchase does.
    /// Additive, except that an IFF missing the player-shuttle flag is replaced so the ship shows
    /// correctly on scanners.
    /// </summary>
    internal void GrantVesselComponents(EntityUid grid, string? vesselProto)
    {
        if (string.IsNullOrEmpty(vesselProto) && TryComp<VesselComponent>(grid, out var vessel))
            vesselProto = vessel.VesselId.Id;

        if (!string.IsNullOrEmpty(vesselProto)
            && _prototypeManager.TryIndex<VesselPrototype>(vesselProto, out var proto))
        {
            if (TryComp<IFFComponent>(grid, out var iff) && (iff.Flags & IFFFlags.IsPlayerShuttle) == 0x0)
                RemComp<IFFComponent>(grid);

            EntityManager.AddComponents(grid, proto.AddComponents, removeExisting: false);
        }

        // Deliberately no IFF floor here for a hull that resolves to no vessel. The import sets
        // its own, and a retrieve has to hand back what the document holds: a floor in this shared
        // path mints a gold IFF on every stored hull that never had one, which the round-trip
        // oracle reads as state appearing out of nowhere.
    }

    /// <summary>Adds a shuttle record for a retrieved ship.</summary>
    private void AddRetrievedShuttleRecord(ShipyardConsoleComponent component, EntityUid grid, EntityUid player)
    {
        if (!component.CanTransferDeed || !TryComp<ShuttleDeedComponent>(grid, out var gridDeed))
            return;

        uint price = 0;
        if (TryComp<VesselComponent>(grid, out var vesselComp)
            && _prototypeManager.TryIndex(vesselComp.VesselId, out var vessel))
        {
            price = (uint)vessel.Price;
        }

        _shuttleRecordsSystem.AddRecord(
            new ShuttleRecord(
                name: gridDeed.ShuttleName ?? "",
                suffix: gridDeed.ShuttleNameSuffix ?? "",
                ownerName: Name(player).Trim(),
                entityUid: GetNetEntity(grid),
                purchasedWithVoucher: false,
                loadedFromSave: false,
                purchasePrice: price));
    }

    /// <summary>Adds the captain to the station records.</summary>
    internal void EnsureCaptainStationRecord(EntityUid shuttleStation, EntityUid targetId, EntityUid player)
    {
        if (!TryComp<StationRecordKeyStorageComponent>(targetId, out var keyStorage) || keyStorage.Key == null)
            return;

        var recSuccess = false;
        var stationList = EntityQueryEnumerator<StationRecordsComponent>();
        while (stationList.MoveNext(out _, out _))
        {
            if (!_records.TryGetRecord<GeneralStationRecord>(keyStorage.Key.Value, out var record))
                continue;

            _records.AddRecordEntry(shuttleStation, record);
            recSuccess = true;
            break;
        }

        if (!recSuccess
            && _mind.TryGetMind(player, out _, out var mindComp)
            && mindComp.UserId != null
            && _prefManager.GetPreferences(mindComp.UserId.Value).SelectedCharacter is HumanoidCharacterProfile playerProfile
            && TryComp<StationRecordsComponent>(shuttleStation, out var stationRec))
        {
            TryComp<FingerprintComponent>(player, out var fingerprintComponent);
            TryComp<DnaComponent>(player, out var dnaComponent);

            _records.CreateGeneralRecord(
                shuttleStation,
                targetId,
                playerProfile.Name,
                playerProfile.Age,
                playerProfile.Species,
                playerProfile.Gender,
                "Captain",
                fingerprintComponent?.Fingerprint ?? string.Empty,
                dnaComponent?.DNA ?? string.Empty,
                playerProfile,
                stationRec);
        }

        if (HasComp<StationRecordsComponent>(shuttleStation))
            _records.Synchronize(shuttleStation);
    }

    internal EntityUid? DetachGridDeedHolder(EntityUid grid)
    {
        if (!TryComp<ShuttleDeedComponent>(grid, out var deed))
            return null;

        var holder = deed.DeedHolder;
        deed.DeedHolder = null;
        Dirty(grid, deed);
        return holder;
    }

    /// <summary>Undoes DetachGridDeedHolder.</summary>
    internal void ReattachGridDeedHolder(EntityUid grid, EntityUid? holder)
    {
        if (holder == null || !TryComp<ShuttleDeedComponent>(grid, out var deed))
            return;

        deed.DeedHolder = holder;
        Dirty(grid, deed);
    }
}
