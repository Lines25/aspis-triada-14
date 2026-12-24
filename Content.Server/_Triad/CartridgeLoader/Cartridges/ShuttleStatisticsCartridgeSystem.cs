using System.Linq;
using System.Threading.Tasks;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._Triad.Drydock;
using Content.Server.CartridgeLoader;
using Content.Server.Database;
using Content.Server.Preferences.Managers;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._Triad.CartridgeLoader.Cartridges;
using Content.Shared._Triad.CCVar;
using Content.Shared._Triad.Drydock;
using Content.Shared._Triad.ShipSize;
using Content.Shared.CartridgeLoader;
using Content.Shared.PDA;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._Triad.CartridgeLoader.Cartridges;

/// <summary>PDA program listing the player's active and stored ships.</summary>
public sealed class ShuttleStatisticsCartridgeSystem : EntitySystem
{
    [Dependency] private CartridgeLoaderSystem _cartridgeLoader = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private DrydockStore _drydockStore = default!;
    [Dependency] private IServerPreferencesManager _prefs = default!;
    [Dependency] private ShipSizeSystem _shipSize = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ShuttleStatisticsCartridgeComponent, CartridgeUiReadyEvent>(OnUiReady);
    }

    private void OnUiReady(Entity<ShuttleStatisticsCartridgeComponent> ent, ref CartridgeUiReadyEvent args)
    {
        RefreshUi(ent, args.Loader);
    }

    private async void RefreshUi(EntityUid cartridge, EntityUid loader)
    {
        try
        {
            await UpdateUi(cartridge, loader);
        }
        catch (Exception e)
        {
            Log.Error($"Shuttle statistics refresh for {ToPrettyString(loader)} threw: {e}");
        }
    }

    private async Task UpdateUi(EntityUid cartridge, EntityUid loader)
    {
        if (!TryComp<CartridgeLoaderComponent>(loader, out var loaderComp)
            || GetViewer(loader, loaderComp.UiKey) is not { } session)
        {
            return;
        }

        var account = session.UserId.UserId;
        int? character = _prefs.TryGetCachedPreferences(session.UserId, out var prefs) ? prefs.SelectedCharacterIndex : null;
        var drydockEnabled = _cfg.GetCVar(TriadCCVars.DrydockEnabled);

        var rows = new List<DrydockShip>();
        var slots = new List<DrydockBerthSlot>();
        if (drydockEnabled)
        {
            var rowsTask = _drydockStore.GetShipsByOwner(account);
            var slotsTask = _drydockStore.GetBerths(account);
            await Task.WhenAll(rowsTask, slotsTask);
            rows = await rowsTask;
            slots = await slotsTask;
        }

        // Skip if the player switched programs while this was loading.
        if (TerminatingOrDeleted(cartridge) || TerminatingOrDeleted(loader) || loaderComp.ActiveProgram != cartridge)
            return;

        var deedShip = TryComp<PdaComponent>(loader, out var pda)
            && TryComp<ShuttleDeedComponent>(pda.ContainedId, out var cardDeed)
                ? cardDeed.ShuttleUid
                : null;

        var active = new List<ShuttleStatisticsActiveShip>();
        foreach (var grid in _shipyard.CivilianShipsOut(account))
        {
            if (!TryComp<MapGridComponent>(grid, out var map))
                continue;

            var tiles = _shipSize.GetBuiltTileCount((grid, map));
            var bounds = map.LocalAABB;

            int? minutesOut = null;
            if (_shipyard.TryGetDrydockShipId(grid) is { } shipId
                && rows.FirstOrDefault(r => r.ShipGuid == shipId) is { State: DrydockShipState.CheckedOut } row)
            {
                minutesOut = (int)Math.Max(0, (DateTime.UtcNow - row.StateChangedAt).TotalMinutes);
            }

            active.Add(new ShuttleStatisticsActiveShip(
                TryComp<ShuttleDeedComponent>(grid, out var deed) ? ShipyardSystem.GetFullName(deed) : Name(grid),
                ShipSizeSystem.ClassFromTileCount(tiles).ToString(),
                tiles,
                (int)Math.Round(bounds.Width / map.TileSize),
                (int)Math.Round(bounds.Height / map.TileSize),
                minutesOut,
                HasComp<DrydockInProgressComponent>(grid),
                grid == deedShip));
        }

        var stored = rows
            .Where(r => r.CharacterIndex == null || r.CharacterIndex == character)
            .Where(r => r.State is DrydockShipState.Stored or DrydockShipState.InEscrow or DrydockShipState.Impounded)
            .OrderBy(r => r.BerthId ?? int.MaxValue)
            .ThenBy(r => r.ShipName)
            .Select(r => new ShuttleStatisticsStoredShip(
                r.ShipName,
                r.SizeClass,
                r.State == DrydockShipState.Impounded ? DrydockRegistryStatus.Impounded : DrydockRegistryStatus.Stored,
                r.State == DrydockShipState.InEscrow,
                r.BerthId))
            .ToList();

        var ownSlots = slots.Where(s => s.Berth.CharacterIndex == null || s.Berth.CharacterIndex == character).ToList();

        _cartridgeLoader.UpdateCartridgeUiState(loader, new ShuttleStatisticsUiState(
            active,
            stored,
            _cfg.GetCVar(TriadCCVars.DrydockMaximumShipsOut),
            _cfg.GetCVar(TriadCCVars.DrydockMaxShipTiles),
            ownSlots.Count(s => s.Occupant != null),
            ownSlots.Count,
            drydockEnabled));
    }

    private ICommonSession? GetViewer(EntityUid loader, Enum uiKey)
    {
        foreach (var actor in _ui.GetActors(loader, uiKey))
        {
            if (TryComp<ActorComponent>(actor, out var actorComp))
                return actorComp.PlayerSession;
        }

        return null;
    }
}
