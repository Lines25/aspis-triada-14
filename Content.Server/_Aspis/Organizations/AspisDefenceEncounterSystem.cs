using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Destructible;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.Parallax;
using Content.Server.Radio.EntitySystems;
using Content.Shared.Radio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Server.Player;
using Robust.Shared.Player;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.CombatMode;
using Content.Shared.GameTicking;
using Content.Shared.Damage.Components;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC;
using Content.Shared.NPC.Systems;
using Content.Shared.Popups;
using Content.Shared.Shuttles.Components;
using Content.Shared.Weapons.Melee;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._Aspis.Organizations;

[RegisterComponent]
public sealed partial class AspisDefenceFortressComponent : Component { }

[RegisterComponent]
public sealed partial class AspisDefenceRaiderComponent : Component
{
    public EntityUid Fortress;
    public EntityUid? LightBreach;
}

/// <summary>Round-local physical encounter. Never trusts progress supplied by a client.</summary>
public sealed partial class AspisDefenceEncounterSystem : EntitySystem
{
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private BiomeSystem _biomes = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private OrganizationSystem _organizations = default!;
    [Dependency] private AspisDefenceRelaySystem _relay = default!;
    [Dependency] private NPCSteeringSystem _steering = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private SharedCombatModeSystem _combat = default!;
    [Dependency] private SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _transforms = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    [Dependency] private RadioSystem _radio = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    private static readonly SoundSpecifier WaveSound = new SoundPathSpecifier("/Audio/Announcements/announce.ogg");
    [Dependency] private MobThresholdSystem _thresholds = default!;
    private static readonly float[] HealthMultipliers = [1.25f, 1.40f, 1.55f, 1.70f, 1.85f];
    private static readonly TimeSpan RouteInterval = TimeSpan.FromSeconds(5);

    private static readonly ResPath FortressPath = new("/Maps/_Aspis/Organizations/defence_fortress.yml");
    private static readonly Vector2 FortressPosition = new(60, 60);
    private static readonly int[] WaveTotals = [5, 8, 11, 14, 17];
    private static readonly int[] EnemyTotals = [45, 90, 150, 230, 330];
    private static readonly string[] Xenos = ["AspisDefenceXenoRunner", "AspisDefenceXenoDrone", "AspisDefenceXenoRavager"];
    private static readonly string[] Robots = ["AspisDefenceRobotScrap", "AspisDefenceRobotThreads", "AspisDefenceRobotFlayer"];
    private const int ConcurrentLimit = 32;
    private readonly Dictionary<string, Encounter> _encounters = new(StringComparer.Ordinal);
    private TimeSpan _nextUpdate;

    private sealed class Encounter(string code, EntityUid surface, EntityUid air, EntityUid grid, EntityUid relay, EntityUid returnMap,
        int slot, bool robots)
    {
        public readonly string Code = code;
        public readonly EntityUid Surface = surface, Air = air, Grid = grid, Relay = relay, ReturnMap = returnMap;
        public readonly int Slot = slot;
        public readonly bool Robots = robots;
        public readonly HashSet<EntityUid> Enemies = new();
        public readonly HashSet<EntityUid> Corpses = new();
        public bool PreserveSurvivors;
        public EntityUid? Ship;
        public EntityUid? Disk;
        public int Wave, Spawned, Cleared;
        public bool Armed, Failed, Ready;
        public TimeSpan NextWave;
        public TimeSpan NextPlan;
        public bool ActivationAnnounced;
        public readonly Dictionary<(int X, int Y), RouteCell> Cells = new();
        public readonly Dictionary<(int X, int Y), (int X, int Y)> Next = new();
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => { _encounters.Clear(); _nextUpdate = TimeSpan.Zero; });
    }

    public static int Waves(int slot) => WaveTotals[Math.Clamp(slot, 0, 4)];
    public static int TotalEnemies(int slot) => EnemyTotals[Math.Clamp(slot, 0, 4)];
    public bool Available => Xenos.Concat(Robots).All(p => _prototypes.HasIndex<EntityPrototype>(p)) &&
        _prototypes.HasIndex<EntityPrototype>("AspisDefenceRelay");

    public bool TryDeploy(string code, EntityUid surface, EntityUid air, EntityUid returnMap, int slot, bool robots)
    {
        if (!Available || !returnMap.Valid || Deleted(returnMap) || returnMap == air || returnMap == surface || _encounters.ContainsKey(code) || !TryComp<MapComponent>(surface, out var map))
            return false;
        var reserved = new List<(Vector2i Index, Tile Tile)>();
        _biomes.ReserveTiles(surface, new Box2(FortressPosition - new Vector2(12), FortressPosition + new Vector2(12)), reserved);
        if (!_loader.TryLoadGrid(map.MapId, FortressPath, out var loaded, offset: FortressPosition) || loaded is null)
            return false;
        var grid = loaded.Value.Owner;
        var query = EntityQueryEnumerator<AspisDefenceRelayComponent, TransformComponent>();
        EntityUid? relay = null;
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid != grid) continue;
            if (relay != null) { QueueDel(grid); return false; }
            relay = uid;
        }
        if (relay is not { } tower) { QueueDel(grid); return false; }
        EnsureComp<AspisDefenceFortressComponent>(grid);
        EnsureComp<GodmodeComponent>(grid);
        EnsureComp<ShuttleComponent>(grid);
        _shuttle.Disable(grid, force: true);
        Comp<ShuttleComponent>(grid).Enabled = false;
        EnsureComp<NoFTLComponent>(grid);
        _metadata.SetEntityName(grid, "Ретрансляційний комплекс");
        _encounters.Add(code, new Encounter(code, surface, air, grid, tower, returnMap, slot, robots));
        return true;
    }

    public void SetDisk(string code, EntityUid disk)
    {
        if (_encounters.TryGetValue(code, out var encounter)) encounter.Disk = disk;
    }

    public bool NotifyLanding(string code, EntityUid ship, EntityUid pilot)
    {
        if (!_encounters.TryGetValue(code, out var e) || e.Failed || e.Ready ||
            Transform(ship).MapUid != e.Surface || Transform(pilot).GridUid != ship ||
            !_organizations.CanOperateAspisDefence(pilot, code)) return false;
        if (e.Armed) return e.Ship == ship;
        if (!_relay.TryArmAfterLanding(e.Relay, code)) return false;
        e.Armed = true;
        e.Ship = ship;
        // The shared landing controller sends the actual bearing on Shortband.
        return true;
    }

    public string Bearing(string code, EntityUid ship)
    {
        if (!_encounters.TryGetValue(code, out var e) || TerminatingOrDeleted(e.Grid) ||
            Transform(ship).MapUid != e.Surface)
            return "Сигнал оборонного комплексу не знайдено.";
        var target = TerminatingOrDeleted(e.Relay) ? e.Grid : e.Relay;
        var delta = Transform(target).WorldPosition - Transform(ship).WorldPosition;
        var distance = delta.Length();
        var directions = new[] { "схід", "північний схід", "північ", "північний захід",
            "захід", "південний захід", "південь", "південний схід" };
        var octant = ((int) MathF.Round(MathF.Atan2(delta.Y, delta.X) / (MathF.PI / 4)) + 8) % 8;
        var message = distance < 2f ? "Оборонний комплекс поруч." :
            $"Оборонний комплекс: {directions[octant]}; відстань ≈{MathF.Round(distance)} м.";
        if (e.Armed && !e.Failed && TryComp<AspisDefenceRelayComponent>(e.Relay, out var relay) && !relay.Active)
        {
            var seconds = Math.Max(0, (relay.ActivateAt - _timing.CurTime).TotalSeconds);
            message += $" До автоматичної активації: {TimeSpan.FromSeconds(seconds):mm\\:ss}.";
        }
        return message;
    }

    // A short-lived mission transmitter on the landing map. It uses native radio
    // channel/range/frequency checks, without requiring a powered telecom on every agro map.
    public void BroadcastLandingBearing(EntityUid pilot, string bearing)
    {
        if (TerminatingOrDeleted(pilot) || !_prototypes.TryIndex<RadioChannelPrototype>("Traffic", out var channel))
            return;
        var transmitter = Spawn("AspisPlanetaryLandingTransmitter", Transform(pilot).Coordinates);
        try
        {
            _radio.SendRadioMessage(pilot, $"[Планетарна служба] Посадку завершено. {bearing}",
                channel, transmitter, frequency: channel.Frequency);
        }
        finally { QueueDel(transmitter); }
    }

    public bool CanSettle(string code, EntityUid relay) => _encounters.TryGetValue(code, out var e) &&
        !e.Failed && e.Ready && e.Relay == relay && !TerminatingOrDeleted(relay) &&
        !TerminatingOrDeleted(e.Grid) && e.Cleared == Waves(e.Slot) && e.Enemies.Count == 0;

    public bool IsStarted(string code) => _encounters.TryGetValue(code, out var e) && e.Armed;
    public bool IsFailed(string code) => _encounters.TryGetValue(code, out var e) && e.Failed;
    public bool IsReady(string code) => _encounters.TryGetValue(code, out var e) && e.Ready && !e.Failed;
    public int ClearedWaves(string code) => _encounters.TryGetValue(code, out var e) ? e.Cleared : 0;

    public bool TryManualActivation(EntityUid actor, EntityUid relay, string code) =>
        _encounters.TryGetValue(code, out var e) && !e.Failed && !e.Ready && e.Armed && e.Relay == relay &&
        !TerminatingOrDeleted(actor) && !TerminatingOrDeleted(relay) && Transform(actor).MapUid == e.Surface &&
        _organizations.IsAspisDefenceActive(code) &&
        _relay.TryActivateAuthorized(relay, code);

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_timing.CurTime < _nextUpdate) return;
        _nextUpdate = _timing.CurTime + TimeSpan.FromSeconds(0.4);
        foreach (var e in _encounters.Values.ToArray())
        {
            if (TerminatingOrDeleted(e.Surface)) { Cleanup(e); _encounters.Remove(e.Code); continue; }
            // A failed claim is removed immediately by the organization system.
            // Keep its physical survivors on the map rather than treating it as cancellation.
            if (e.Failed)
            {
                if (e.PreserveSurvivors) UpdateSurvivors(e);
                else _encounters.Remove(e.Code);
                continue;
            }
            if (e.Ready && !_organizations.IsAspisDefenceActive(e.Code))
            {
                // Final-wave corpses remain until the map/round is removed.
                ReleaseRoute(e);
                _encounters.Remove(e.Code);
                continue;
            }
            if (!_organizations.IsAspisDefenceActive(e.Code))
            { Cleanup(e); _encounters.Remove(e.Code); continue; }
            if (TerminatingOrDeleted(e.Relay) || TerminatingOrDeleted(e.Grid))
            { Fail(e, "Ретрансляційну щоглу знищено!", preserveSurvivors: true); continue; }
            if (e.Ready)
            {
                _organizations.TryCompleteAspisDefence(e.Code, e.Relay);
                continue;
            }
            if (!e.Armed || !TryComp<AspisDefenceRelayComponent>(e.Relay, out var relay) || !relay.Active) continue;
            if (!e.ActivationAnnounced)
            {
                e.ActivationAnnounced = true;
                Announce(e, "Передавач працює. Приготуйтеся до атаки.");
            }
            if (_timing.CurTime >= e.NextPlan)
            {
                RebuildRoutes(e);
                e.NextPlan = _timing.CurTime + RouteInterval;
            }
            // Dead or deleted raiders count only if they never left this encounter's map.
            // Missing/critical raiders cannot award a wave by teleporting away.
            foreach (var enemy in e.Enemies.ToArray())
            {
                if (Deleted(enemy) || TerminatingOrDeleted(enemy)) { e.Enemies.Remove(enemy); continue; }
                if (Transform(enemy).MapUid != e.Surface) { Fail(e, "Противник залишив район завдання."); break; }
                if (TryComp<MobStateComponent>(enemy, out var state) && state.CurrentState == MobState.Dead)
                { RetainCorpse(e, enemy); continue; }
                DriveRaider(e, enemy);
            }
            if (e.Failed) continue;
            if (e.Wave > e.Cleared && e.Spawned == CountForWave(e.Slot, e.Wave) && e.Enemies.Count == 0)
            {
                e.Cleared = e.Wave;
                _organizations.ReportAspisDefenceWave(e.Code, e.Cleared);
                Announce(e, $"Хвилю {e.Cleared}/{Waves(e.Slot)} відбито." +
                    (e.Cleared == Waves(e.Slot) ? string.Empty : " Наступна атака через 30 секунд."));
                if (e.Cleared == Waves(e.Slot))
                {
                    e.Ready = true;
                    Announce(e, "Передачу завершено. Комплекс утримано. Можете евакуюватися.");
                    _organizations.TryCompleteAspisDefence(e.Code, e.Relay);
                    continue;
                }
                e.NextWave = _timing.CurTime + TimeSpan.FromSeconds(30);
            }
            if (e.Wave == e.Cleared && _timing.CurTime >= e.NextWave)
            {
                ClearCorpses(e);
                e.Wave++;
                e.Spawned = 0;
                Announce(e, $"Увага! Хвиля {e.Wave}/{Waves(e.Slot)}. Виявлено {CountForWave(e.Slot, e.Wave)} противників.", true);
            }
            if (e.Wave > e.Cleared && e.Enemies.Count < ConcurrentLimit && e.Spawned < CountForWave(e.Slot, e.Wave))
                SpawnRaider(e);
        }
    }

    // Distribute the exact declared total among waves, with a gradually rising workload.
    private static int CountForWave(int slot, int wave)
    {
        var waves = Waves(slot);
        var total = TotalEnemies(slot);
        var minimum = 5 + Math.Clamp(slot, 0, 4);
        var extra = total - waves * minimum;
        var denominator = waves * (waves + 1) / 2;
        return minimum + extra * wave * (wave + 1) / 2 / denominator - extra * (wave - 1) * wave / 2 / denominator;
    }

    private void SpawnRaider(Encounter e)
    {
        var angle = (e.Spawned * 2.399963f + e.Wave * 1.41f) % (2 * MathF.PI);
        var center = Transform(e.Relay).WorldPosition;
        var position = center + 18f * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        var pool = e.Robots ? Robots : Xenos;
        var tier = Math.Min(2, (e.Slot + e.Wave + 1) / 3);
        var proto = pool[e.Spawned % (tier + 1)];
        EntityUid enemy;
        try { enemy = Spawn(proto, new EntityCoordinates(e.Surface, position)); }
        catch (Exception ex) { Logger.Error($"Defence spawn failed: {ex}"); Fail(e, "Помилка створення противника."); return; }
        if (Deleted(enemy) || Transform(enemy).MapUid != e.Surface || !HasComp<MobStateComponent>(enemy) ||
            !_melee.TryGetWeapon(enemy, out _, out _))
        { if (!Deleted(enemy)) QueueDel(enemy); Fail(e, "Помилка створення противника."); return; }
        ScaleRaiderHealth(enemy, e.Slot);
        EnsureComp<AspisDefenceRaiderComponent>(enemy).Fortress = e.Grid;
        // Use native movement, combat and collision. Disable the competing HTN planner only on mission NPCs.
        RemComp<HTNComponent>(enemy);
        EnsureComp<ActiveNPCComponent>(enemy);
        _factions.ClearFactions(enemy);
        _factions.AddFaction(enemy, "AspisDefenceRaiders");
        e.Enemies.Add(enemy);
        e.Spawned++;
    }

    private void ScaleRaiderHealth(EntityUid enemy, int slot)
    {
        var multiplier = HealthMultipliers[Math.Clamp(slot, 0, 4)];
        // Work from high to low to avoid a new critical threshold replacing the old death threshold.
        foreach (var state in new[] { MobState.Dead, MobState.Critical })
            if (_thresholds.TryGetThresholdForState(enemy, state, out var threshold))
                _thresholds.SetMobStateThreshold(enemy, threshold.Value * multiplier, state);
        _thresholds.SetAllowRevives(enemy, false);
    }

    private void RetainCorpse(Encounter e, EntityUid enemy)
    {
        _steering.Unregister(enemy);
        if (HasComp<ActiveNPCComponent>(enemy)) RemComp<ActiveNPCComponent>(enemy);
        e.Enemies.Remove(enemy);
        e.Corpses.Add(enemy);
    }

    private void ClearCorpses(Encounter e)
    {
        foreach (var corpse in e.Corpses)
            if (!TerminatingOrDeleted(corpse)) QueueDel(corpse);
        e.Corpses.Clear();
    }

    private void UpdateSurvivors(Encounter e)
    {
        foreach (var enemy in e.Enemies.ToArray())
        {
            if (TerminatingOrDeleted(enemy)) { e.Enemies.Remove(enemy); continue; }
            if (Transform(enemy).MapUid != e.Surface) { QueueDel(enemy); e.Enemies.Remove(enemy); continue; }
            if (TryComp<MobStateComponent>(enemy, out var state) && state.CurrentState == MobState.Dead)
            { RetainCorpse(e, enemy); continue; }
            DriveSurvivor(e, enemy);
        }
    }

    private void Announce(Encounter e, string message, bool wave = false)
    {
        if (TerminatingOrDeleted(e.Relay)) return;
        _popup.PopupEntity(message, e.Relay);
        if (wave)
        {
            var filter = Filter.Empty();
            filter.AddPlayers(_players.Sessions.Where(session => session.AttachedEntity is { } player &&
                !TerminatingOrDeleted(player) && Transform(player).MapUid == e.Surface));
            _audio.PlayGlobal(WaveSound, filter, true, AudioParams.Default.WithVolume(-2f));
        }
        try
        {
            if (_prototypes.TryIndex<RadioChannelPrototype>("Traffic", out var channel))
                _radio.SendRadioMessage(e.Relay, message, channel, e.Relay, frequency: channel.Frequency);
        }
        catch (Exception ex) { Logger.Warning($"Defence Shortband: {ex.Message}"); }
    }

    private void Fail(Encounter e, string reason, bool preserveSurvivors = false)
    {
        if (e.Failed) return;
        e.Failed = true;
        e.PreserveSurvivors = preserveSurvivors;
        if (preserveSurvivors)
        {
            // Relay may already be deleted, so anchor the warning to each actual player.
            foreach (var session in _players.Sessions)
                if (session.AttachedEntity is { } player && !TerminatingOrDeleted(player) &&
                    Transform(player).MapUid == e.Surface)
                    _popup.PopupEntity(reason, player, player, PopupType.LargeCaution);
            foreach (var enemy in e.Enemies)
                if (!TerminatingOrDeleted(enemy)) _steering.Unregister(enemy);
            e.Cells.Clear();
            e.Next.Clear();
            ReleaseRoute(e);
        }
        else
        {
            if (!TerminatingOrDeleted(e.Relay)) Announce(e, reason);
            Cleanup(e);
        }
        _organizations.FailAspisDefence(e.Code, reason);
    }

    private void ReleaseRoute(Encounter e)
    {
        if (e.Disk is { } disk && !TerminatingOrDeleted(disk)) QueueDel(disk);
        if (TryComp<AspisDefenceRelayComponent>(e.Relay, out var relay)) relay.Armed = false;
    }

    private void Cleanup(Encounter e)
    {
        foreach (var enemy in e.Enemies)
            if (!TerminatingOrDeleted(enemy)) QueueDel(enemy);
        e.Enemies.Clear();
        foreach (var corpse in e.Corpses)
            if (!TerminatingOrDeleted(corpse)) QueueDel(corpse);
        e.Corpses.Clear();
        ReleaseRoute(e);
        // Keep maps and infrastructure until round restart: do not delete stranded players or ships.
    }
}
