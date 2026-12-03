using System;
using System.Collections.Generic;
using Content.Server._Aspis.Organizations;
using Content.Server._NF.Trade;
using Content.Server._NF.Cargo.Components;
using Content.Server.Cargo.Components;
using Content.Shared._NF.Trade;
using Content.Shared._NF.Bank.Components;
using System.Linq;
using Content.Shared.Cargo;
using Content.Shared.Cargo.BUI;
using Content.Shared.Cargo.Components;
using Content.Shared.Cargo.Events;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Content.Server.Cargo.Systems;

/// <summary>
/// A separate directed event component allows the contract cargo integration to run
/// after the stock cargo handler, without replacing the stock CargoSystem.Shuttle.cs.
/// The registered crates remain blacklisted for every other sale path.
/// </summary>
[RegisterComponent]
public sealed partial class AspisSpaceVaultPalletComponent : Component;

public sealed partial class AspisSpaceVaultPalletSystem : EntitySystem
{
    [Dependency] private CargoSystem _cargo = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<CargoPalletConsoleComponent, ComponentInit>(OnConsoleInit);
        SubscribeLocalEvent<CargoPalletConsoleComponent, MapInitEvent>(OnConsoleMapInit);
        SubscribeLocalEvent<AspisSpaceVaultPalletComponent, BoundUIOpenedEvent>(OnOpen,
            after: new[] { typeof(CargoSystem) });
        SubscribeLocalEvent<AspisSpaceVaultPalletComponent, CargoPalletAppraiseMessage>(OnAppraise,
            after: new[] { typeof(CargoSystem) });
        SubscribeLocalEvent<AspisSpaceVaultPalletComponent, CargoPalletSellMessage>(OnSell,
            after: new[] { typeof(CargoSystem) });
    }

    private void OnConsoleInit(EntityUid uid, CargoPalletConsoleComponent component, ComponentInit args)
    {
        EnsureComp<AspisSpaceVaultPalletComponent>(uid);
    }

    private void OnConsoleMapInit(EntityUid uid, CargoPalletConsoleComponent component, MapInitEvent args)
        => EnsureComp<AspisSpaceVaultPalletComponent>(uid);

    private void OnOpen(EntityUid uid, AspisSpaceVaultPalletComponent component, BoundUIOpenedEvent args)
        => _cargo.ProcessSpaceVaultPallet(uid, args.Actor, false);

    private void OnAppraise(EntityUid uid, AspisSpaceVaultPalletComponent component, CargoPalletAppraiseMessage args)
        => _cargo.ProcessSpaceVaultPallet(uid, args.Actor, false);

    private void OnSell(EntityUid uid, AspisSpaceVaultPalletComponent component, CargoPalletSellMessage args)
        => _cargo.ProcessSpaceVaultPallet(uid, args.Actor, true);
}

public sealed partial class CargoSystem
{
    // Assign a genuine destination after the map is loaded, rather than trusting
    // ComponentInit order or a random unrelated station. Reuse the stock route label.
    public bool TryConfigureSpaceVaultTradeCrate(EntityUid crate, int price)
    {
        if (!TryComp<TradeCrateComponent>(crate, out var route)) return false;
        var destinations = new List<EntityUid>();
        foreach (var station in _destinations)
        {
            if (TerminatingOrDeleted(station) || !TryComp<TradeCrateDestinationComponent>(station, out var dest))
                continue;
            if (dest.DestinationProto.Id is "CargoA" or "CargoB" or "CargoC" or "CargoD" or "Trade")
                destinations.Add(station);
        }
        if (destinations.Count == 0) return false;
        var target = destinations[_random.Next(destinations.Count)];
        route.DestinationStation = target;
        route.ValueAtDestination = price;
        route.ValueElsewhere = 0;
        if (TryComp<TradeCrateDestinationComponent>(target, out var destination))
            _appearance.SetData(crate, TradeCrateVisuals.DestinationIcon, destination.DestinationProto.Id);
        if (TryComp<MetaDataComponent>(target, out var metadata))
            _label.Label(crate, metadata.EntityName);
        return true;
    }

    public void ProcessSpaceVaultPallet(EntityUid console, EntityUid? actor, bool sell)
    {
        if (actor is not { } seller || !seller.Valid ||
            !TryComp<CargoPalletConsoleComponent>(console, out var component) ||
            Transform(console).GridUid is not { Valid: true } grid)
            return;

        var station = _station.GetOwningStation(console) ?? _station.GetOwningStation(grid);
        var organizations = EntityManager.System<OrganizationSystem>();
        var crates = new HashSet<EntityUid>();
        var checkedCrates = new HashSet<EntityUid>();
        var candidates = new HashSet<EntityUid>();
        var reasons = new HashSet<string>();
        var amount = 0;
        // The stock handler still handles all normal cargo. These original contract
        // entities remain blacklisted there, so there is never a double payout.
        foreach (var (pallet, _, _) in GetCargoPallets(console, grid, BuySellType.Sell))
        {
            candidates.Clear();
            _lookup.GetEntitiesIntersecting(pallet, candidates, LookupFlags.Dynamic | LookupFlags.Sundries);
            foreach (var crate in candidates)
            {
                if (!HasComp<AspisSpaceVaultCargoComponent>(crate) || TerminatingOrDeleted(crate) ||
                    !checkedCrates.Add(crate)) continue;
                if (!TryComp<TransformComponent>(crate, out var xform) || xform.Anchored ||
                    xform.ParentUid != grid || xform.GridUid != grid)
                {
                    reasons.Add("Розмістіть контейнер безпосередньо на торговому піддоні.");
                    continue;
                }
                if (component.CashType.Id != "Credit" || station is not { Valid: true } ||
                    !HasComp<TradeCrateDestinationComponent>(station.Value))
                {
                    reasons.Add("Цей термінал не приймає контрактний вантаж. Потрібне торгове депо Auric або Trade Center.");
                    continue;
                }
                if (!TryComp<TradeCrateComponent>(crate, out var route) ||
                    route.DestinationStation != station.Value)
                {
                    var destinationName = route != null && TryComp<MetaDataComponent>(route.DestinationStation, out var destMeta)
                        ? destMeta.EntityName : "невідоме депо";
                    reasons.Add($"Неправильний пункт доставки: {destinationName}.");
                    continue;
                }
                if (_whitelist.IsWhitelistFail(component.Whitelist, crate))
                {
                    reasons.Add("Цей спеціалізований термінал не приймає такий вантаж.");
                    continue;
                }
                if (!organizations.TryGetSpaceVaultTradeSaleValue(crate, seller, out var value, out var reason, sell))
                {
                    reasons.Add(reason);
                    continue;
                }
                amount = checked(amount + value);
                crates.Add(crate);
            }
        }
        // Opening or appraising the console is silent. Only an explicit sale
        // attempt displays the rejection, and only to the initiating player.
        if (sell && reasons.Count > 0)
            organizations.NotifySpaceVaultTrade(console, seller, string.Join(" | ", reasons.Take(2)));
        if (crates.Count == 0)
            return;

        if (!sell)
        {
            // Include ordinary cargo in the displayed appraisal, without changing
            // how the stock handler settles any ordinary shipment.
            GetPalletGoods((console, component), grid, out var ordinary, out var price,
                out var noMultiplierPrice, out _, out _, out _, out _);
            var tradeMultiplier = 1d;
            var otherMultiplier = 1d;
            if (TryComp<MarketModifierComponent>(console, out var market) && !market.Buy)
                otherMultiplier = market.Mod;
            _uiSystem.SetUiState(console, CargoPalletConsoleUiKey.Sale,
                new CargoPalletConsoleInterfaceState(
                    (int) Math.Clamp(price + noMultiplierPrice + amount, 0, int.MaxValue),
                    ordinary.Count + crates.Count, true, tradeMultiplier, otherMultiplier));
            return;
        }

        // Confirm each entity exactly once, before deletion or issuing its payout.
        // Blacklisted crates cannot have been sold by the stock handler above.
        foreach (var crate in crates)
            organizations.MarkSpaceVaultCargoSold(crate);
        var sale = new EntitySoldEvent(crates, grid);
        RaiseLocalEvent(ref sale);
        foreach (var crate in crates)
            if (!TerminatingOrDeleted(crate))
                Del(crate);
        var cash = _protoMan.Index<StackPrototype>(component.CashType);
        _stack.Spawn(amount, cash, Transform(console).Coordinates);
        _audio.PlayPvs(ApproveSound, console);
        Log.Info($"Contract cargo sold: actor={seller}, station={station}, crates={crates.Count}, payout={amount}");
        UpdatePalletConsoleInterface((console, component));
    }
}
