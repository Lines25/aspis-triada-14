using System.Linq;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Database;
using Content.Server.Mind;
using Content.Server.Preferences.Managers;
using Content.Server.Roles.Jobs;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.ShuttleRecords;
using Content.Shared._NF.ShuttleRecords.Components;
using Content.Shared._Triad.CCVar;
using Content.Shared._Triad.Drydock;
using Content.Shared._Triad.ShipSize;
using Content.Shared.Preferences;
using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;

namespace Content.Server._Triad.Drydock;

/// <summary>
/// The shuttle records console's read-only drydock list: online characters, their berths and the
/// ships they have out.
/// </summary>
public sealed partial class DrydockRegistrySystem : EntitySystem
{
    [Dependency] private DrydockStore _store = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IServerPreferencesManager _prefs = default!;
    [Dependency] private JobSystem _jobs = default!;
    [Dependency] private MindSystem _minds = default!;
    [Dependency] private ShipSizeSystem _shipSize = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    private readonly record struct OnlineCharacter(Guid Account, int Slot, string Name);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ShuttleRecordsConsoleComponent, DrydockRegistryRequestMessage>(OnRequest);
    }

    private async void OnRequest(EntityUid uid, ShuttleRecordsConsoleComponent component, DrydockRegistryRequestMessage args)
    {
        if (args.Actor is not { Valid: true } actor)
            return;

        try
        {
            var online = OnlineCharacters();
            var berths = new List<DrydockBerth>();
            var ships = new List<DrydockShip>();
            if (_cfg.GetCVar(TriadCCVars.DrydockEnabled))
                (berths, ships) = await _store.GetFleets(online.Select(c => c.Account).ToList());

            if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(actor))
                return;

            var berthsByOwner = berths.ToLookup(b => b.OwnerUserId);
            var shipsByOwner = ships.ToLookup(s => s.OwnerUserId);
            var characters = new List<DrydockRegistryCharacter>();
            foreach (var character in online)
                AddCharacter(characters, character, berthsByOwner[character.Account], shipsByOwner[character.Account].ToList());

            characters.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            _ui.ServerSendUiMessage(uid,
                ShuttleRecordsUiKey.Default,
                new DrydockRegistryListMessage(characters, _cfg.GetCVar(TriadCCVars.DrydockMaximumShipsOut)),
                actor);
        }
        catch (Exception e)
        {
            Log.Error($"Drydock: registry list for {ToPrettyString(actor)} at {ToPrettyString(uid)} threw: {e}");
        }
    }

    /// <summary>Players in the round as their own character, so no observers or ghost roles.</summary>
    private List<OnlineCharacter> OnlineCharacters()
    {
        var online = new List<OnlineCharacter>();
        foreach (var session in _players.Sessions)
        {
            if (session.Status != SessionStatus.InGame
                || !_minds.TryGetMind(session, out var mindId, out var mind)
                || !_jobs.MindTryGetJobId(mindId, out _)
                || !_prefs.TryGetCachedPreferences(session.UserId, out var prefs)
                || prefs.SelectedCharacter is not HumanoidCharacterProfile profile
                || mind.CharacterName?.Trim() != profile.Name.Trim())
            {
                continue;
            }

            online.Add(new OnlineCharacter(session.UserId.UserId, prefs.SelectedCharacterIndex, profile.Name.Trim()));
        }

        return online;
    }

    private void AddCharacter(List<DrydockRegistryCharacter> characters, OnlineCharacter character, IEnumerable<DrydockBerth> berths, List<DrydockShip> ships)
    {
        bool Own(int? slot) => slot == null || slot == character.Slot;

        var info = new DrydockRegistryCharacter(character.Name, new(), new(), new());

        foreach (var berth in berths.Where(b => Own(b.CharacterIndex)))
        {
            var occupant = ships.FirstOrDefault(s => s.BerthId == berth.BerthId);

            // Another character's ship in a shared berth would show the two share a player.
            if (occupant != null && !Own(occupant.CharacterIndex))
                continue;

            info.Berths.Add(new DrydockRegistryBerth(
                berth.BerthId,
                berth.MaxSizeClass,
                occupant?.ShipName,
                occupant?.SizeClass,
                occupant?.State == DrydockShipState.InEscrow));
        }

        foreach (var ship in ships.Where(s => s.State == DrydockShipState.Impounded && Own(s.CharacterIndex)))
            info.Impounds.Add(new DrydockRegistryImpound(ship.ShipName, ship.ImpoundFee, ship.ImpoundReason));

        // Ships another character took out are listed under that character's name.
        var others = new Dictionary<string, DrydockRegistryCharacter>();
        foreach (var grid in _shipyard.CivilianShipsOut(character.Account))
        {
            if (!TryComp<MapGridComponent>(grid, out var map))
                continue;

            var deed = CompOrNull<ShuttleDeedComponent>(grid);
            var shipId = _shipyard.TryGetDrydockShipId(grid);
            var row = shipId == null ? null : ships.FirstOrDefault(s => s.ShipGuid == shipId);
            var holder = row?.CharacterIndex == character.Slot
                ? character.Name
                : row?.CaptainName ?? deed?.ShuttleOwner ?? character.Name;

            var target = info;
            if (holder != character.Name && !others.TryGetValue(holder, out target))
                others[holder] = target = new DrydockRegistryCharacter(holder, new(), new(), new());

            target.ActiveShips.Add(new DrydockRegistryActiveShip(
                deed != null ? ShipyardSystem.GetFullName(deed) : Name(grid),
                _shipSize.GetSizeClass((grid, map)).ToString(),
                HasComp<DrydockInProgressComponent>(grid)));
        }

        if (info.ActiveShips.Count + info.Berths.Count + info.Impounds.Count > 0)
            characters.Add(info);

        characters.AddRange(others.Values);
    }
}
