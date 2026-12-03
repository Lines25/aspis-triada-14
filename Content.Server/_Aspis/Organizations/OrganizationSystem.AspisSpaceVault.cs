using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Radio;
using Content.Shared.Access.Components;
using Content.Shared.Atmos;
using Content.Shared.Doors.Components;
using Content.Shared.Lock;
using Content.Shared.Weapons.Ranged.Events;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.DeviceLinking.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Humanoid;
using Content.Shared.Ghost;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Doors;
using Content.Server.Power.Components;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Robust.Shared.Physics.Events;
using Content.Shared.Radio.Components;
using Content.Server._NF.Shuttles.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Aspis.Organizations;
using Content.Shared._Triad.Shipyard.Save;
using Content.Shared.Gravity;
using Content.Shared.Shuttles.Components;
using Content.Shared.Database;
using Robust.Shared.Audio;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.Server._Aspis.Organizations;

[RegisterComponent]
public sealed partial class AspisSpaceVaultCargoComponent : Component;

[RegisterComponent]
public sealed partial class AspisSpaceVaultDoorComponent : Component;

[RegisterComponent]
public sealed partial class AspisSpaceVaultFenceComponent : Component;

public sealed partial class OrganizationSystem
{
    private const int SpaceVaultSlot = 5; // Slots 5–8: difficulty II–V, separate from planetary defence.
    private const int SpaceVaultLevelCount = 4;
    private const int SpaceVaultMapCapacity = 12;
    private const int LegacySpaceVaultBond = 240_000;
    private const int LegacySpaceVaultStage2Bond = 1_080_000;

    private sealed record SpaceVaultTier(int MinUnits, int MaxUnits, int Minutes, int Price, int RewardPerUnit, int Influence);
    private static readonly SpaceVaultTier[] SpaceVaultTiers =
    [
        new(4, 8, 30, 90_000, 15_000, 30),
        new(9, 10, 40, 110_000, 20_000, 50),
        new(11, 11, 50, 130_000, 25_000, 75),
        new(12, 12, 60, 150_000, 30_000, 110)
    ];

    private static SpaceVaultTier SpaceVaultTierFor(int slot) => SpaceVaultTiers[slot - SpaceVaultSlot];
    private static int SpaceVaultDifficulty(int slot) => slot - SpaceVaultSlot + 2;
    private static bool ValidSpaceVaultEscrow(long amount) => amount == 0 ||
        amount == LegacySpaceVaultBond || amount == LegacySpaceVaultStage2Bond ||
        SpaceVaultTiers.Any(tier => amount % tier.Price == 0 &&
            amount / tier.Price >= tier.MinUnits && amount / tier.Price <= tier.MaxUnits);
    private const string SpaceVaultScenario = "company.security.space.vault";
    private const string SpaceVaultCrate = "AspisStrategicVaultContainer";
    private static readonly ResPath SpaceVaultMap = new("/Maps/_Aspis/Organizations/space_vault_t2.yml");
    private static readonly SoundSpecifier SpaceVaultSound = new SoundPathSpecifier("/Audio/Announcements/attention.ogg");
    private static readonly Color SpaceVaultAccentColor = Color.FromHex("#E10F9B");
    private const string SpaceVaultAnnouncer = "Транссекторальне сповіщення";
    private readonly Dictionary<string, SpaceVaultRun> _spaceVaults = new(StringComparer.Ordinal);
    private readonly Dictionary<EntityUid, SpaceVaultRun> _spaceVaultCargo = new();
    private readonly Dictionary<EntityUid, SpaceVaultRun> _spaceVaultDoors = new();
    private TimeSpan _nextSpaceVaultScan;
    private TimeSpan _nextSpaceVaultRecovery;
    [Dependency] private GunSystem _spaceVaultGunSystem = default!;

    private sealed class SpaceVaultRun(SectorQuotaClaim claim, EntityUid grid, Vector2i center)
    {
        public readonly SectorQuotaClaim Claim = claim;
        public readonly EntityUid Grid = grid;
        public readonly Vector2i Center = center;
        public readonly List<EntityUid> Cargo = new();
        public readonly HashSet<EntityUid> Sold = new();
        public readonly HashSet<CharacterKey> RestrictedCharacters = new();
        public readonly List<EntityUid> Doors = new();
        public readonly List<EntityUid> Turrets = new();
        public bool AtmosphereInitialized;
        public bool DepartureQueued;
        public bool Warned;
        public bool Settled;
        public int FinalSaved = -1;
        public readonly SpaceVaultTier Tier = SpaceVaultTierFor(claim.DifficultySlot);
        public int Units => Claim.Units;
        public int Bond => Units * Tier.Price;
        public int PreviousPresent = claim.Units;
        public TimeSpan NextSettlementAttempt;
        public TimeSpan NextSentryScan;
    }

    private static bool IsSpaceVault(SectorQuotaClaim claim) => claim.Scenario.Proof == QuotaProofKind.SpaceVault;
    private static bool IsSecurityVaultSlot(OrganizationKind kind, int category, int slot) =>
        kind == OrganizationKind.Company && category == (int) OrganizationIndustry.Security && slot >= SpaceVaultSlot && slot < SpaceVaultSlot + SpaceVaultLevelCount;
    private static int QuotaSlotCount(OrganizationKind kind, int category) =>
        kind == OrganizationKind.Company && category == (int) OrganizationIndustry.Security
            ? SpaceVaultSlot + SpaceVaultLevelCount : OrganizationQuotaRules.SlotsPerCategory;

    private SectorQuotaOffer? MakeSpaceVaultOffer(int slot)
    {
        if (!_store.Available || !_prototypes.HasIndex<Robust.Shared.Prototypes.EntityPrototype>(SpaceVaultCrate))
            return null;
        var tier = SpaceVaultTierFor(slot);
        // The shared offer is rolled once and then frozen in the accepted claim.
        var units = System.Random.Shared.Next(tier.MinUnits, tier.MaxUnits + 1);
        var scenario = new QuotaScenarioDefinition(SpaceVaultScenario, OrganizationKind.Company,
            OrganizationQuotaWorkflow.SpaceVault, QuotaProofKind.SpaceVault, slot, slot,
            tier.Minutes, 0, 0, tier.Minutes);
        return new SectorQuotaOffer(units, tier.Minutes, [units, 0, 0, 0], 0,
            scenario, tier.Minutes);
    }

    private void InitializeSpaceVaults()
    {
        SubscribeLocalEvent<AspisSpaceVaultDoorComponent, LockToggleAttemptEvent>(OnSpaceVaultLockToggle);
        SubscribeLocalEvent<AspisSpaceVaultTurretComponent, ShotAttemptedEvent>(OnSpaceVaultShotAttempt);
        SubscribeLocalEvent<AspisSpaceVaultFenceComponent, PreventCollideEvent>(OnSpaceVaultFenceCollision);
    }

    private bool IsActiveSpaceVaultProperty(EntityUid grid, Guid organization) =>
        _spaceVaults.Values.Any(run => !run.Settled && run.Grid == grid &&
            run.Claim.Organization == organization && !TerminatingOrDeleted(grid));

    // Physical access is tied to the original character and the actual card, not
    // to an active player session. A disconnected guard with a valid ID stays exempt.
    // Only the original controller may refresh an ordinary ID from membership data.
    private bool HasSpaceVaultAccess(EntityUid user, Guid organization, int slot)
    {
        if (slot is < 1 or > MaxOrganizationAccessSlots ||
            !TryGetCharacter(user, out var key, out _) ||
            !_organizations.TryGetValue(organization, out var org) ||
            org.InsolvencyState != OrganizationInsolvencyState.Active ||
            !org.Members.TryGetValue(key, out var member) ||
            (CurrentMemberAccessMask(org, member) & (1 << (slot - 1))) == 0)
            return false;
        if (IsOriginalController(user))
            SynchronizeOrdinaryCompanyId(user, key);
        foreach (var item in _reader.FindPotentialAccessItems(user))
        {
            if (!TryComp<OrganizationAccessCardComponent>(item, out var card) || card.Organization != organization)
                continue;
            if (TryComp<OrganizationIssuedCardIdentityComponent>(item, out var identity) &&
                (identity.UserId != key.UserId || identity.Slot != key.Slot))
                continue;
            if ((card.AccessMask & (1 << (slot - 1))) != 0)
                return true;
        }
        return false;
    }

    // The same physical ID permission used by ordinary company property.
    private void OnSpaceVaultLockToggle(EntityUid uid, AspisSpaceVaultDoorComponent component, ref LockToggleAttemptEvent args)
    {
        if (_spaceVaultDoors.TryGetValue(uid, out var run) && !run.Settled &&
            !HasSpaceVaultAccess(args.User, run.Claim.Organization, 1))
            args.Cancelled = true;
    }

    // A normal actor-driven opening must reach SharedDoorSystem.HasAccess so
    // both peers can play the stock opening or access-denied feedback. Keep the
    // previous restriction on actor-less signals for non-vault company doors.
    private void OnCorporateDoorAccessNative(EntityUid uid, OrganizationPropertyAccessReaderComponent reader,
        BeforeDoorOpenedEvent args)
    {
        if (args.User != null)
            return;
        if (Transform(uid).GridUid is not { } grid || !IsActiveSpaceVaultProperty(grid, reader.Organization))
            args.Cancel();
    }

    private bool IsSpaceVaultSentryTarget(EntityUid turret, EntityUid target, Guid organization)
    {
        if (!target.Valid || target == turret || TerminatingOrDeleted(target) ||
            Transform(turret).GridUid is not { } grid || Transform(target).GridUid != grid ||
            HasComp<AspisSpaceVaultTurretComponent>(target) || HasComp<GhostComponent>(target) ||
            (!HasComp<MindContainerComponent>(target) && !HasComp<HumanoidAppearanceComponent>(target)) ||
            !TryComp<MobStateComponent>(target, out var mob) || mob.CurrentState != MobState.Alive)
            return false;
        return !HasSpaceVaultAccess(target, organization, 1);
    }

    // Do not rely on faction hostility, utility scores, or a stale HTN plan.
    // Use a bounded scan of living characters on the exact mission grid, and
    // the stock gun, ammunition, cooldown and line-of-sight systems.
    private void TickSpaceVaultSentries(SpaceVaultRun run, TimeSpan now)
    {
        if (now < run.NextSentryScan || run.FinalSaved >= 0 || run.Settled || TerminatingOrDeleted(run.Grid))
            return;
        run.NextSentryScan = now + TimeSpan.FromSeconds(0.25);
        var candidates = new List<EntityUid>();
        var query = EntityQueryEnumerator<MobStateComponent, TransformComponent>();
        while (query.MoveNext(out var actor, out var mob, out var xform))
        {
            if (mob.CurrentState != MobState.Alive || xform.GridUid != run.Grid ||
                HasComp<GhostComponent>(actor) || HasComp<AspisSpaceVaultTurretComponent>(actor) ||
                (!HasComp<MindContainerComponent>(actor) && !HasComp<HumanoidAppearanceComponent>(actor)))
                continue;
            if (!HasSpaceVaultAccess(actor, run.Claim.Organization, 1))
                candidates.Add(actor);
        }
        foreach (var turret in run.Turrets)
        {
            if (TerminatingOrDeleted(turret) || Transform(turret).GridUid != run.Grid ||
                !TryComp<GunComponent>(turret, out var gun) ||
                !TryComp<MobStateComponent>(turret, out var turretMob) || turretMob.CurrentState != MobState.Alive)
                continue;
            EntityUid? target = null;
            var from = _organizationOutpostTransforms.GetWorldPosition(Transform(turret));
            var best = 12f * 12f;
            foreach (var actor in candidates)
            {
                if (TerminatingOrDeleted(actor)) continue;
                var to = _organizationOutpostTransforms.GetWorldPosition(Transform(actor));
                var distance = System.Numerics.Vector2.DistanceSquared(from, to);
                if (distance >= best || !HasSpaceVaultSentryLineOfSight(turret, actor, run.Grid, from, to))
                    continue;
                target = actor;
                best = distance;
            }
            if (target is not { } victim)
            {
                gun.Target = null;
                continue;
            }
            // The shot attempt event below rechecks the actual ID, even if the
            // target's access changed between the scan and the gun event.
            var delta = _organizationOutpostTransforms.GetWorldPosition(Transform(victim)) - from;
            if (delta.LengthSquared() > 0.0001f)
                _organizationOutpostTransforms.SetWorldRotation(turret, delta.ToWorldAngle());
            _spaceVaultGunSystem.SetTarget(gun, victim);
            _spaceVaultGunSystem.AttemptShoot(turret, turret, gun, Transform(victim).Coordinates);
        }
    }

    // The sentry enclosures contain both glass and a second, overlapping grille.
    // Use a centre-to-centre ray rather than the interaction/fixture approach ray:
    // that path is intended for reaching objects, not seeing through windows.
    private bool HasSpaceVaultSentryLineOfSight(EntityUid turret, EntityUid target, EntityUid grid,
        System.Numerics.Vector2 from, System.Numerics.Vector2 to)
    {
        var source = Transform(turret);
        var destination = Transform(target);
        if (source.MapID != destination.MapID || source.GridUid != grid || destination.GridUid != grid)
            return false;
        if (System.Numerics.Vector2.DistanceSquared(from, to) < 0.0001f)
            return true;
        return _organizationOutpostInteraction.InRangeUnobstructed(
            new MapCoordinates(from, source.MapID), new MapCoordinates(to, destination.MapID), 12f,
            CollisionGroup.Opaque | CollisionGroup.Impassable | CollisionGroup.BulletImpassable,
            predicate: obstacle => obstacle == turret || obstacle == target ||
                IsSpaceVaultSentryTransparent(obstacle, grid));
    }

    private bool IsSpaceVaultSentryTransparent(EntityUid obstacle, EntityUid grid)
    {
        if (TerminatingOrDeleted(obstacle) || Transform(obstacle).GridUid != grid)
            return false;
        // These are the actual glass and grille prototypes on this map. Do not
        // ignore shutters, windoors, solid walls, or other actors in the ray.
        return HasComp<AspisSpaceVaultFenceComponent>(obstacle) ||
            MetaData(obstacle).EntityPrototype?.ID is "PlasmaWindowDiagonal" or
                "ReinforcedPlasmaWindow" or "Grille" or "GrilleDiagonal";
    }

    private void OnSpaceVaultShotAttempt(EntityUid uid, AspisSpaceVaultTurretComponent component, ref ShotAttemptedEvent args)
    {
        if (!TryComp<OrganizationPropertyAccessReaderComponent>(uid, out var reader) ||
            Transform(uid).GridUid is not { } grid || !IsActiveSpaceVaultProperty(grid, reader.Organization) ||
            args.Used.Comp.Target is not { } target || !IsSpaceVaultSentryTarget(uid, target, reader.Organization))
            args.Cancel();
    }

    // The perimeter mesh still blocks people and foreign projectiles. The L85
    // fire-control ray ignores its Impassable layer (removed in the local prototype),
    // and this filter lets only rounds from this grid's L85 pass its mesh.
    private void OnSpaceVaultFenceCollision(EntityUid uid, AspisSpaceVaultFenceComponent component, ref PreventCollideEvent args)
    {
        if (!TryComp<ProjectileComponent>(args.OtherEntity, out var projectile) ||
            projectile.Weapon is not { } weapon || TerminatingOrDeleted(weapon) ||
            MetaData(weapon).EntityPrototype?.ID != "WeaponTurretL85Autocannon" ||
            Transform(uid).GridUid is not { } grid || Transform(weapon).GridUid != grid)
            return;
        args.Cancelled = true;
    }

    private static void GrantSecurityStarterAccess(Organization org)
    {
        if (org.Kind != OrganizationKind.Company || org.Industry != OrganizationIndustry.Security ||
            org.AccessProfiles.Any(a => a.Slot == 1))
            return;
        org.AccessProfiles.Add(new OrganizationAccessProfileRecord { Slot = 1, Title = "Охорона" });
        org.AccessProfiles.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        foreach (var role in new[] { "deputy", "officer", "member" }.Concat(org.CustomRoles.Select(c => $"custom:{c.Id:D}")))
        {
            var grant = org.AccessRoleGrants.FirstOrDefault(g => string.Equals(g.RoleKey, role, StringComparison.OrdinalIgnoreCase));
            if (grant == null)
                org.AccessRoleGrants.Add(new OrganizationAccessRoleGrantRecord { RoleKey = role, AccessMask = 1 });
            else
                grant.AccessMask |= 1;
        }
    }

    private bool TryFindSpaceVaultPosition(MapId map, System.Numerics.Vector2 origin, out System.Numerics.Vector2 position)
    {
        position = default;
        const float clearance = 250f;
        var nearby = new List<Entity<MapGridComponent>>();
        for (var attempt = 0; attempt < 96; attempt++)
        {
            var angle = System.Random.Shared.NextDouble() * Math.PI * 2;
            var radius = 5000f + (float) System.Random.Shared.NextDouble() * 5000f;
            var candidate = origin + new System.Numerics.Vector2((float) Math.Cos(angle), (float) Math.Sin(angle)) * radius;
            if (_constructionYardReservations.Any(r => r.MapId == map &&
                System.Numerics.Vector2.DistanceSquared(candidate, r.WorldPosition) < MathF.Pow(clearance + r.ClearanceRadius, 2)))
                continue;
            nearby.Clear();
            _organizationMapSystem.FindGridsIntersecting(map, Box2.CenteredAround(candidate,
                new System.Numerics.Vector2(clearance * 2f)), ref nearby, false, false);
            if (nearby.Count != 0) continue;
            position = candidate;
            return true;
        }
        return false;
    }

    private void ConfigureSpaceVaultReader(EntityUid entity, SpaceVaultRun run)
    {
        var access = EnsureComp<OrganizationPropertyAccessReaderComponent>(entity);
        access.Organization = run.Claim.Organization;
        access.RequiredSlot = 1;
        EnsureComp<OrganizationDoorAccessMaskComponent>(entity).AllowedMask = 1;
        access.PredictionMask = 1;
        Dirty(entity, access);
        // All corporate doors, locks and signal switches have a genuine reader.
        // Stock IsAllowed already delegates corporate readers to the registry.
        var reader = EnsureComp<AccessReaderComponent>(entity);
        reader.AccessLists.Clear();
        reader.AccessKeys.Clear();
        reader.DenyTags.Clear();
        reader.ContainerAccessProvider = null;
        reader.Enabled = true;
        Dirty(entity, reader);
        // Contract airlocks have local backup power; the rest of the outpost
        // still uses its mapped generator and APCs normally.
        if (HasComp<DoorComponent>(entity) && TryComp<ApcPowerReceiverComponent>(entity, out var power))
            power.NeedsPower = false;
    }

    private void InitializeSpaceVaultAtmosphere(SpaceVaultRun run)
    {
        if (run.AtmosphereInitialized || TerminatingOrDeleted(run.Grid)) return;
        // Only the supplied grid's actual non-space atmospheric tiles are filled once.
        // No changes to the sector map atmosphere; breaches can vent normally.
        var tiles = new List<GasMixture>();
        for (var x = -16; x < 16; x++)
        for (var y = -16; y < 16; y++)
        {
            var tile = new Vector2i(x, y);
            if (_organizationOutpostAtmos.IsTileSpace(run.Grid, null, tile)) continue;
            var air = _organizationOutpostAtmos.GetTileMixture(run.Grid, null, tile, true);
            if (air is null || air.Immutable) continue;
            tiles.Add(air);
        }
        if (tiles.Count == 0) return; // Map atmosphere may not yet be initialized.
        foreach (var air in tiles)
        {
            air.Temperature = Atmospherics.T20C;
            air.SetMoles(Gas.Oxygen, 21.8f);
            air.SetMoles(Gas.Nitrogen, 82.1f);
        }
        run.AtmosphereInitialized = true;
    }

    private bool TryDeploySpaceVault(SectorQuotaClaim claim, Organization org, out string failure)
    {
        failure = "Не вдалося розгорнути вантажне сховище.";
        var tier = SpaceVaultTierFor(claim.DifficultySlot);
        var bond = claim.Units * tier.Price;
        if (org.SpaceVaultEscrow != 0 || org.Treasury < bond)
        {
            failure = $"Потрібно {bond:N0} $ вільних коштів для забезпечення контракту.";
            return false;
        }
        if (!TryGetConstructionSector(out var sector, out var map, out var origin) ||
            !TryFindSpaceVaultPosition(map, origin, out var position))
        {
            failure = "У спільному секторі немає вільного місця для сховища.";
            return false;
        }
        EntityUid? grid = null;
        SpaceVaultRun? run = null;
        var committed = false;
        try
        {
            if (!_organizationGridLoader.TryLoadGrid(map, SpaceVaultMap, out var result) || result is null)
                return false;
            grid = result.Value.Owner;
            if (Transform(grid.Value).MapUid != sector || !HasComp<MapGridComponent>(grid.Value))
                return false;
            _organizationOutpostTransforms.SetWorldRotation(grid.Value, Angle.Zero);
            _organizationOutpostTransforms.SetWorldPosition(grid.Value, position);
            EnsureComp<ShuttleComponent>(grid.Value);
            _organizationShuttle.Disable(grid.Value, force: true);
            Comp<ShuttleComponent>(grid.Value).Enabled = false;
            EnsureComp<PreventGridAnchorChangesComponent>(grid.Value);
            EnsureComp<NoFTLComponent>(grid.Value);
            EnsureComp<ShipSavingBlacklistComponent>(grid.Value);
            EnsureComp<TelecomExemptComponent>(grid.Value);
            var gravity = EnsureComp<GravityComponent>(grid.Value);
            gravity.Inherent = true;
            gravity.EnabledVV = true;
            _organizationMetadata.SetEntityName(grid.Value, $"Вантажне сховище {claim.Code}");
            var affiliation = EnsureComp<OrganizationShipIFFComponent>(grid.Value);
            affiliation.OrganizationId = org.Id.ToString("N");
            affiliation.OrganizationName = org.Name;
            Dirty(grid.Value, affiliation);
            _organizationShuttle.SetIFFColor(grid.Value, SpaceVaultAccentColor);
            _organizationShuttle.SetIFFReadOnly(grid.Value, true);
            run = new SpaceVaultRun(claim, grid.Value, new Vector2i((int) position.X, (int) position.Y));
            // Register all physical doors and existing lockable storage on the supplied grid.
            var doors = AllEntityQuery<DoorComponent, TransformComponent>();
            while (doors.MoveNext(out var door, out _, out var xform))
            {
                if (xform.GridUid != grid.Value) continue;
                ConfigureSpaceVaultReader(door, run);
                EnsureComp<AspisSpaceVaultDoorComponent>(door);
                run.Doors.Add(door);
                _spaceVaultDoors.Add(door, run);
            }
            var locks = AllEntityQuery<LockComponent, TransformComponent>();
            while (locks.MoveNext(out var locker, out _, out var xform))
            {
                if (xform.GridUid != grid.Value || _spaceVaultDoors.ContainsKey(locker)) continue;
                ConfigureSpaceVaultReader(locker, run);
                EnsureComp<AspisSpaceVaultDoorComponent>(locker);
                run.Doors.Add(locker);
                _spaceVaultDoors.Add(locker, run);
            }
            // Preserve the map's actual DeviceLinkSource links. The switch
            // itself, not the receiver's anonymous signal, verifies the ID.
            var switches = AllEntityQuery<SignalSwitchComponent, TransformComponent>();
            while (switches.MoveNext(out var signal, out _, out var xform))
            {
                if (xform.GridUid != grid.Value || _spaceVaultDoors.ContainsKey(signal)) continue;
                ConfigureSpaceVaultReader(signal, run);
                run.Doors.Add(signal);
                _spaceVaultDoors.Add(signal, run);
            }
            var sentries = AllEntityQuery<AspisSpaceVaultTurretComponent, TransformComponent>();
            while (sentries.MoveNext(out var turret, out _, out var xform))
            {
                if (xform.GridUid != grid.Value) continue;
                ConfigureSpaceVaultReader(turret, run);
                // Removing HTN shuts down its active plan; the vault owns fire control.
                if (HasComp<HTNComponent>(turret)) RemComp<HTNComponent>(turret);
                if (HasComp<NPCRangedCombatComponent>(turret)) RemComp<NPCRangedCombatComponent>(turret);
                run.Turrets.Add(turret);
            }
            if (run.Doors.Count == 0 || run.Turrets.Count != 3) return false;

            // The map's twelve former CryoPod positions are the cargo positions.
            var cargo = AllEntityQuery<AspisSpaceVaultCargoComponent, TransformComponent>();
            while (cargo.MoveNext(out var crate, out _, out var xform))
                if (xform.GridUid == grid.Value)
                    run.Cargo.Add(crate);
            if (run.Cargo.Count != SpaceVaultMapCapacity || claim.Units > run.Cargo.Count || claim.Units <= 0)
                return false;
            // Choose a random subset of the existing twelve mapped positions.
            // No extra crates overlap the walls, machinery or paths.
            for (var i = run.Cargo.Count - 1; i >= claim.Units; i--)
            {
                var index = System.Random.Shared.Next(i + 1);
                (run.Cargo[index], run.Cargo[i]) = (run.Cargo[i], run.Cargo[index]);
                var unused = run.Cargo[i];
                run.Cargo.RemoveAt(i);
                QueueDel(unused);
            }
            run.Cargo.Sort((a, b) =>
            {
                var ap = Transform(a).Coordinates.Position;
                var bp = Transform(b).Coordinates.Position;
                var x = ap.X.CompareTo(bp.X);
                return x != 0 ? x : ap.Y.CompareTo(bp.Y);
            });
            for (var i = 0; i < run.Cargo.Count; i++)
            {
                var crate = run.Cargo[i];
                if (!_quotaCargoSystem.TryConfigureSpaceVaultTradeCrate(crate, tier.Price))
                {
                    failure = "Немає активних торгових депо для вантажу сховища.";
                    return false;
                }
                _spaceVaultCargo.Add(crate, run);
                EnsureComp<ShipSavingBlacklistComponent>(crate);
                _organizationMetadata.SetEntityName(crate, $"Вантажний контейнер {claim.Code}/{i + 1:00}");
            }
            _spaceVaults.Add(claim.Code, run);
            RememberSpaceVaultMembers();
            // The bond and its persistent ledger entry are committed atomically.
            // If the server dies before settlement, the orphaned bond can be refunded.
            if (!Commit(() => { GrantSecurityStarterAccess(org); org.Treasury -= bond; org.SpaceVaultEscrow = bond; }))
            {
                failure = "Не вдалося зарезервувати забезпечення в реєстрі компаній.";
                return false;
            }
            committed = true;
            // The free first access can be granted on acceptance. Update any
            // currently carried IDs now, rather than waiting for the 5s sweep.
            foreach (var session in _players.Sessions)
            {
                if (session.AttachedEntity is not { } actor || !TryGetCharacter(actor, out var key, out _) ||
                    !org.Members.ContainsKey(key) || !IsOriginalController(actor)) continue;
                SynchronizeOrdinaryCompanyId(actor, key);
            }
            ReserveConstructionYardPosition(map, position, 50f);
            _adminLog.Add(LogType.Action, LogImpact.Medium, $"Space vault opened: {claim.Code}, company={org.Id}, bond={bond}");
            _chat.DispatchGlobalAnnouncement($"До сектора прибуло вантажне сховище {claim.Code}. " +
                $"Охорону доручено компанії «{org.Name}». Координати: X {run.Center.X}, Y {run.Center.Y}. " +
                $"Відбуття заплановано через {tier.Minutes} хвилин.", SpaceVaultAnnouncer, announcementSound: SpaceVaultSound, colorOverride: SpaceVaultAccentColor);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Space vault deployment {claim.Code}: {ex}");
            // An announcement failure must not roll back an already funded contract.
            return committed;
        }
        finally
        {
            if (!committed)
            {
                _spaceVaults.Remove(claim.Code);
                if (run != null)
                {
                    foreach (var crate in run.Cargo) { _spaceVaultCargo.Remove(crate); if (!TerminatingOrDeleted(crate)) QueueDel(crate); }
                    foreach (var door in run.Doors) _spaceVaultDoors.Remove(door);
                }
                if (grid is { } failedGrid && !TerminatingOrDeleted(failedGrid)) QueueDel(failedGrid);
            }
        }
    }

    // Remember the same stable character identity used by the organization registry.
    // Respawning the same character or leaving the company cannot clear the restriction.
    // A genuinely different character on the same account is a separate participant.
    private void RememberSpaceVaultMembers()
    {
        foreach (var run in _spaceVaults.Values)
        {
            if (!_organizations.TryGetValue(run.Claim.Organization, out var org)) continue;
            foreach (var key in org.Members.Keys) run.RestrictedCharacters.Add(key);
        }
    }

    private bool IsSpaceVaultCargoPresent(SpaceVaultRun run, EntityUid crate)
    {
        if (run.Sold.Contains(crate) || TerminatingOrDeleted(crate) || TerminatingOrDeleted(run.Grid) ||
            !HasComp<AspisSpaceVaultCargoComponent>(crate)) return false;
        var transform = Transform(crate);
        if (transform.ParentUid != run.Grid || transform.GridUid != run.Grid) return false;
        // The new grid has three separated storage areas. Count only original cargo
        // physically on the vault grid, never aboard a visiting ship.
        return true;
    }

    private int CountSpaceVaultCargo(SpaceVaultRun run) => run.Cargo.Count(crate => IsSpaceVaultCargoPresent(run, crate));

    // The earlier TCC exchange path must not bypass the actual freight route.
    // Keep the old signature for the already-installed contraband pallet integration.
    public bool TryGetSpaceVaultSaleValue(EntityUid crate, EntityUid? actor, string currency, out int value)
    {
        value = 0;
        return false;
    }

    // Called by the ordinary cargo pallet integration after it checks the real
    // TradeCrate destination, station, currency and physical pallet position.
    public bool TryGetSpaceVaultTradeSaleValue(EntityUid crate, EntityUid actor, out int value,
        out string reason, bool settlingSale = false)
    {
        value = 0;
        reason = "Контейнер не зареєстровано в чинному контракті.";
        if (!_spaceVaultCargo.TryGetValue(crate, out var run) || run.Sold.Contains(crate) ||
            TerminatingOrDeleted(crate) || Transform(crate).GridUid == run.Grid)
            return false;
        reason = "Реєстр організацій недоступний.";
        if (!_store.Available) return false;
        reason = "Не вдалося підтвердити особу продавця. Використайте свого звичайного персонажа.";
        if (!IsOriginalController(actor) || !TryGetCharacter(actor, out var key, out _)) return false;
        if (settlingSale)
            RememberSpaceVaultMembers();
        if (run.RestrictedCharacters.Contains(key) ||
            (_organizations.TryGetValue(run.Claim.Organization, out var org) && org.Members.ContainsKey(key)))
        {
            reason = $"Ціна вантажу: {run.Tier.Price:N0} $. Продаж заборонений працівникам компанії, відповідальної за охорону.";
            return false;
        }
        // Appraisal is read-only. Freeze the result only on a real sale attempt.
        if (settlingSale && _gameTiming.CurTime >= run.Claim.Deadline && run.FinalSaved < 0)
            FreezeSpaceVault(run);
        value = run.Tier.Price;
        reason = string.Empty;
        return true;
    }

    public void NotifySpaceVaultTrade(EntityUid console, EntityUid actor, string message) =>
        _quotaPopup.PopupEntity(message, console, actor, PopupType.MediumCaution);

    public void MarkSpaceVaultCargoSold(EntityUid crate)
    {
        if (!_spaceVaultCargo.TryGetValue(crate, out var run) || !run.Sold.Add(crate)) return;
        _adminLog.Add(LogType.Action, LogImpact.Medium, $"Space vault cargo sold: {run.Claim.Code}, entity={crate}");
    }

    private void RefreshSpaceVaultProgress(SpaceVaultRun run)
    {
        var claim = run.Claim;
        var present = run.FinalSaved >= 0 ? run.FinalSaved : CountSpaceVaultCargo(run);
        claim.DeliveredByPost[0] = present;
        claim.LastInspectionQuality = present * 100 / run.Units;
        var permanent = run.FinalSaved >= 0 ? run.Units - run.FinalSaved :
            run.Cargo.Count(crate => run.Sold.Contains(crate) || TerminatingOrDeleted(crate));
        var missing = run.Units - present;
        claim.LastInspectionReport = $"X {run.Center.X}, Y {run.Center.Y} | Відсутні: {missing}; безповоротні: {permanent}. " +
            $"Винагорода: {run.Tier.RewardPerUnit * present:N0} $, штраф: {run.Bond * missing / run.Units:N0} $.";
        if (run.FinalSaved < 0 && present != run.PreviousPresent)
        {
            var message = $"Сховище {claim.Code}: у вантажній зоні {present}/{run.Units} контейнерів.";
            NotifyQuotaAssignee(claim, message, false);
            try
            {
                if (!TerminatingOrDeleted(run.Grid) && _prototypes.TryIndex<RadioChannelPrototype>("Traffic", out var channel))
                    _radio.SendRadioMessage(run.Grid, message, channel, run.Grid, frequency: channel.Frequency);
            }
            catch (Exception ex) { Logger.Warning($"Space vault Shortband: {ex.Message}"); }
            run.PreviousPresent = present;
        }
    }

    private void FreezeSpaceVault(SpaceVaultRun run)
    {
        if (run.FinalSaved >= 0) return;
        run.FinalSaved = CountSpaceVaultCargo(run);
        run.Claim.DeliveredByPost[0] = run.FinalSaved;
        run.Claim.Completed = true;
        run.Claim.SettlementPending = true;
        // Remove only confirmed cargo; never delete the occupied station or docked ships.
        // Missing crates remain valid for third-party sale, with their loss already frozen.
        foreach (var crate in run.Cargo)
            if (IsSpaceVaultCargoPresent(run, crate))
            {
                _spaceVaultCargo.Remove(crate);
                QueueDel(crate);
            }
        RefreshSpaceVaultProgress(run);
    }

    private void TickSpaceVaults()
    {
        var now = _gameTiming.CurTime;
        var scan = now >= _nextSpaceVaultScan;
        if (scan)
        {
            _nextSpaceVaultScan = now + TimeSpan.FromSeconds(1);
            // Synchronize the multi-access mask of previously saved company
            // doors too, without changing the persisted server component.
            var readers = AllEntityQuery<OrganizationPropertyAccessReaderComponent>();
            while (readers.MoveNext(out var uid, out var reader))
                if (!TerminatingOrDeleted(uid)) GetCorporateDoorMask(uid, reader);
        }
        foreach (var run in _spaceVaults.Values)
        {
            if (run.Settled)
            {
                if (scan) TryDepartSpaceVault(run);
                continue;
            }
            if (scan) InitializeSpaceVaultAtmosphere(run);
            if (now >= run.Claim.Deadline || TerminatingOrDeleted(run.Grid)) FreezeSpaceVault(run);
            if (run.FinalSaved >= 0)
            {
                if (now >= run.NextSettlementAttempt)
                {
                    run.NextSettlementAttempt = now + TimeSpan.FromSeconds(10);
                    TrySettleSpaceVault(run);
                }
                continue;
            }
            TickSpaceVaultSentries(run, now);
            if (!scan) continue;
            RefreshSpaceVaultProgress(run);
            if (!run.Warned && run.Claim.Deadline - now <= TimeSpan.FromMinutes(5))
            {
                run.Warned = true;
                _chat.DispatchGlobalAnnouncement($"Розпочато підготовку до відбуття сховища {run.Claim.Code}. До виходу із сектора залишилося 5 хвилин. Просимо залишити об’єкт та відстикувати шатли.",
                    SpaceVaultAnnouncer, announcementSound: SpaceVaultSound, colorOverride: SpaceVaultAccentColor);
            }
        }
        if (now >= _nextSpaceVaultRecovery)
        {
            _nextSpaceVaultRecovery = now + TimeSpan.FromSeconds(30);
            RefundOrphanSpaceVaultBonds();
        }
    }

    private void TrySettleSpaceVault(SpaceVaultRun run)
    {
        if (run.Settled || run.FinalSaved < 0 || !_store.Available ||
            !_organizations.TryGetValue(run.Claim.Organization, out var org) || org.SpaceVaultEscrow != run.Bond) return;
        var saved = run.FinalSaved;
        var missing = run.Units - saved;
        var reward = run.Tier.RewardPerUnit * saved;
        var fine = run.Bond * missing / run.Units;
        var returned = run.Bond - fine;
        var influence = run.Tier.Influence * (saved - 2 * missing) / run.Units;
        if (org.Treasury > MaxTreasury - returned - reward) return;
        // Dedicated finite contract payment, not the recurring commodity demand pool.
        // The debit, release, reward and influence change are a single persisted transaction.
        if (!Commit(() =>
        {
            org.SpaceVaultEscrow = 0;
            org.Treasury += returned + reward;
            org.GrossRevenue += reward;
            org.OperatingCosts += fine;
            var free = Math.Max(0, MarketCapacityBp - _organizations.Values.Sum(o => o.SectorInfluenceBp));
            org.SectorInfluenceBp = Math.Clamp(org.SectorInfluenceBp + Math.Min(free, influence), 0, MarketCapacityBp);
        })) return;
        run.Settled = true;
        run.Claim.SettlementPending = false;
        var outcome = saved == run.Units ? "Виконано повністю" : saved * 2 >= run.Units ? "Часткове виконання" : "Контракт провалено";
        run.Claim.LastInspectionReport = $"{outcome}. Збережено {saved}/{run.Units}. Винагорода {reward:N0} $, штраф {fine:N0} $.";
        if (!TerminatingOrDeleted(run.Grid))
            _organizationMetadata.SetEntityName(run.Grid, $"Вантажне сховище {run.Claim.Code} (відбуття)");
        // Stop NPC sentries before releasing the doors for evacuation.
        foreach (var turret in run.Turrets)
            if (!TerminatingOrDeleted(turret))
            {
                RemComp<OrganizationPropertyAccessReaderComponent>(turret);
                QueueDel(turret);
            }
        foreach (var door in run.Doors)
            if (!TerminatingOrDeleted(door))
            {
                RemComp<OrganizationPropertyAccessReaderComponent>(door);
                RemComp<OrganizationDoorAccessMaskComponent>(door);
                RemComp<AspisSpaceVaultDoorComponent>(door);
            }
        NotifyQuotaAssignee(run.Claim, run.Claim.LastInspectionReport, reward > fine);
        _adminLog.Add(LogType.Action, LogImpact.Medium, $"Space vault settled: {run.Claim.Code}, saved={saved}, fine={fine}, reward={reward}");
        TryDepartSpaceVault(run);
    }

    private void TryDepartSpaceVault(SpaceVaultRun run)
    {
        if (run.DepartureQueued || TerminatingOrDeleted(run.Grid)) return;
        // Do not delete crew, disconnected characters or visiting docked grids.
        if (ConstructionGridHasCrew(run.Grid) || _constructionDocking.GetDocks(run.Grid).Any(d => d.Comp.Docked)) return;
        run.DepartureQueued = true;
        QueueDel(run.Grid);
        _chat.DispatchGlobalAnnouncement($"Вантажне сховище {run.Claim.Code} залишило сектор.",
            SpaceVaultAnnouncer, announcementSound: SpaceVaultSound, colorOverride: SpaceVaultAccentColor);
    }

    private void RefundOrphanSpaceVaultBonds()
    {
        if (!_store.Available) return;
        foreach (var id in _organizations.Values.Where(o => o.SpaceVaultEscrow > 0).Select(o => o.Id).ToArray())
        {
            if (_spaceVaults.Values.Any(r => r.Claim.Organization == id && !r.Settled) ||
                !_organizations.TryGetValue(id, out var org) || org.Treasury > MaxTreasury - org.SpaceVaultEscrow) continue;
            Commit(() => { org.Treasury += org.SpaceVaultEscrow; org.SpaceVaultEscrow = 0; });
        }
    }

    private void ResetSpaceVaultsForRound()
    {
        // A normal round interruption is neutral; unfinished runs receive no rewards or fines.
        foreach (var run in _spaceVaults.Values.Where(r => r.FinalSaved >= 0 && !r.Settled).ToArray())
            TrySettleSpaceVault(run);
        _spaceVaults.Clear();
        _spaceVaultCargo.Clear();
        _spaceVaultDoors.Clear();
        _nextSpaceVaultScan = TimeSpan.Zero;
        _nextSpaceVaultRecovery = TimeSpan.Zero;
        RefundOrphanSpaceVaultBonds();
    }
}
