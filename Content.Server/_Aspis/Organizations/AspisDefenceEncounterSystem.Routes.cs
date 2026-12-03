using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Destructible;
using Content.Server.NPC.Components;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._Aspis.Organizations;

public sealed partial class AspisDefenceEncounterSystem
{
    // One reverse Dijkstra field per encounter, rather than a path search per attacker.
    // World tiles cover the authored fortress and the surrounding approach ring.
    private const int RouteRadius = 25;
    private const int Impassable = 1000000;
    private static readonly (int X, int Y)[] Directions = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private sealed class RouteCell
    {
        public int Cost = 1;
        public readonly List<(EntityUid Uid, int Cost, bool Turret)> Blockers = new();
    }

    private static (int X, int Y) Cell(Vector2 point) => ((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y));
    private static Vector2 Center((int X, int Y) cell) => new(cell.X + 0.5f, cell.Y + 0.5f);

    private int ObstacleCost(EntityUid uid)
    {
        if (HasComp<GodmodeComponent>(uid) || !HasComp<DestructibleComponent>(uid)) return Impassable;
        if (HasComp<AspisDefenceSentryComponent>(uid)) return 4;
        var id = MetaData(uid).EntityPrototype?.ID ?? string.Empty;
        if (id.StartsWith("Wall", StringComparison.OrdinalIgnoreCase)) return 45;
        if (id.Contains("Window", StringComparison.OrdinalIgnoreCase)) return 22;
        if (id.Contains("Airlock", StringComparison.OrdinalIgnoreCase) || id.Contains("Firelock", StringComparison.OrdinalIgnoreCase)) return 13;
        if (id.Contains("Barricade", StringComparison.OrdinalIgnoreCase) || id.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("Table", StringComparison.OrdinalIgnoreCase) || id.Contains("Railing", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("Grille", StringComparison.OrdinalIgnoreCase) || id.Contains("Fence", StringComparison.OrdinalIgnoreCase)) return 3;
        return 8;
    }

    private void RebuildRoutes(Encounter e)
    {
        e.Cells.Clear();
        e.Next.Clear();
        var goal = Cell(Transform(e.Relay).WorldPosition);
        foreach (var candidate in _lookup.GetEntitiesInRange<PhysicsComponent>(_transforms.GetMapCoordinates(e.Relay), RouteRadius + 3f))
        {
            var uid = candidate.Owner;
            if (uid == e.Relay || uid == e.Grid || uid == e.Surface || TerminatingOrDeleted(uid) ||
                HasComp<MapGridComponent>(uid) || HasComp<MapComponent>(uid) || HasComp<MobStateComponent>(uid) ||
                !candidate.Comp.Hard || !candidate.Comp.CanCollide ||
                (candidate.Comp.CollisionLayer & (int)CollisionGroup.MobMask) == 0 || Transform(uid).MapUid != e.Surface)
                continue;
            var cell = Cell(Transform(uid).WorldPosition);
            if (Math.Abs(cell.X - goal.X) > RouteRadius || Math.Abs(cell.Y - goal.Y) > RouteRadius) continue;
            if (!e.Cells.TryGetValue(cell, out var entry)) e.Cells[cell] = entry = new RouteCell();
            var cost = ObstacleCost(uid);
            entry.Cost = Math.Min(Impassable, entry.Cost + cost);
            entry.Blockers.Add((uid, cost, HasComp<AspisDefenceSentryComponent>(uid)));
        }

        var distances = new Dictionary<(int X, int Y), int> { [goal] = 0 };
        var queue = new PriorityQueue<(int X, int Y), int>();
        queue.Enqueue(goal, 0);
        while (queue.TryDequeue(out var current, out var dist))
        {
            if (distances[current] != dist) continue;
            var enterCost = e.Cells.TryGetValue(current, out var cell) ? cell.Cost : 1;
            if (enterCost >= Impassable) continue;
            foreach (var direction in Directions)
            {
                var next = (X: current.X + direction.X, Y: current.Y + direction.Y);
                if (Math.Abs(next.X - goal.X) > RouteRadius || Math.Abs(next.Y - goal.Y) > RouteRadius) continue;
                if (e.Cells.TryGetValue(next, out var blocked) && blocked.Cost >= Impassable) continue;
                var estimate = dist + enterCost;
                if (distances.TryGetValue(next, out var old) && old <= estimate) continue;
                distances[next] = estimate;
                e.Next[next] = current;
                queue.Enqueue(next, estimate);
            }
        }
    }

    // After the objective is destroyed, survivors can fight nearby living defenders.
    // No further waves, no route field centered on a deleted tower, no cross-map pursuit.
    private void DriveSurvivor(Encounter e, EntityUid enemy)
    {
        if (!TryComp<MobStateComponent>(enemy, out var state) || state.CurrentState != MobState.Alive ||
            !_melee.TryGetWeapon(enemy, out var weaponUid, out var weapon)) return;
        var origin = Transform(enemy).WorldPosition;
        EntityUid? target = null;
        var nearest = 6f * 6f;
        foreach (var candidate in _lookup.GetEntitiesInRange<MobStateComponent>(_transforms.GetMapCoordinates(enemy), 6f))
        {
            var uid = candidate.Owner;
            if (uid == enemy || candidate.Comp.CurrentState != MobState.Alive || !HasComp<MindContainerComponent>(uid) ||
                HasComp<AspisDefenceRaiderComponent>(uid) || Transform(uid).MapUid != e.Surface || HasComp<GodmodeComponent>(uid)) continue;
            var distance = Vector2.DistanceSquared(origin, Transform(uid).WorldPosition);
            if (distance >= nearest) continue;
            nearest = distance;
            target = uid;
        }
        if (target is not { } defender)
        {
            if (TryComp<NPCSteeringComponent>(enemy, out _)) _steering.Unregister(enemy);
            return;
        }
        var steering = _steering.Register(enemy, new EntityCoordinates(defender, Vector2.Zero));
        steering.DirectMove = true;
        steering.Range = Math.Max(0.35f, weapon.Range * 0.8f);
        if (steering.Status == SteeringStatus.NoPath)
        {
            steering.FailedPathCount = 0;
            steering.Status = SteeringStatus.Moving;
        }
        if (TryComp<CombatModeComponent>(enemy, out var combat))
        {
            _combat.SetInCombatMode(enemy, true, combat);
            if (nearest <= weapon.Range * weapon.Range && weapon.NextAttack <= _timing.CurTime)
                _melee.AttemptLightAttack(enemy, weaponUid, weapon, defender);
        }
    }

    private void DriveRaider(Encounter e, EntityUid enemy)
    {
        if (!TryComp<MobStateComponent>(enemy, out var state) || state.CurrentState != MobState.Alive ||
            !_melee.TryGetWeapon(enemy, out var weaponUid, out var weapon) ||
            !TryComp<AspisDefenceRaiderComponent>(enemy, out var raider)) return;
        var origin = Transform(enemy).WorldPosition;
        var goal = Transform(e.Relay).WorldPosition;
        var here = Cell(origin);
        var targetCell = e.Next.TryGetValue(here, out var next) ? next : here;
        EntityUid? target = null;

        // A sentry in the selected approach has priority over the lighter obstacle in front of it,
        // but never charge through a wall just to get to a nearby turret.
        if (e.Cells.TryGetValue(targetCell, out var entry))
            target = entry.Blockers.Where(b => !TerminatingOrDeleted(b.Uid) && b.Cost < Impassable &&
                    HasComp<DestructibleComponent>(b.Uid) && !HasComp<GodmodeComponent>(b.Uid))
                .OrderByDescending(b => b.Turret).ThenBy(b => Vector2.DistanceSquared(origin, Transform(b.Uid).WorldPosition))
                .Select(b => (EntityUid?)b.Uid).FirstOrDefault();

        // Continue an already selected lightweight breach while it is in reach. Avoid changing
        // routes on every steering update simply because a different route became marginally cheaper.
        if (target is { } primary && HasComp<AspisDefenceSentryComponent>(primary))
            raider.LightBreach = null;
        else if (raider.LightBreach is { } breach && !TerminatingOrDeleted(breach) &&
            Transform(breach).MapUid == e.Surface && !HasComp<GodmodeComponent>(breach) &&
            TryComp<PhysicsComponent>(breach, out var obstacle) && obstacle.Hard && obstacle.CanCollide &&
            Vector2.DistanceSquared(origin, Transform(breach).WorldPosition) <= 4f)
            target = breach;
        else
            raider.LightBreach = null;

        if (target is { } selected && ObstacleCost(selected) <= 3 &&
            Vector2.DistanceSquared(origin, Transform(selected).WorldPosition) <= 4f)
            raider.LightBreach = selected;

        // Fight defenders who actually engage the raider at melee range, without losing the
        // objective or starting a chase across the map. Tower remains the final destination.
        if (target == null && Vector2.Distance(origin, goal) <= weapon.Range)
            target = e.Relay;
        if (target == null)
        {
            foreach (var candidate in _lookup.GetEntitiesInRange<MobStateComponent>(_transforms.GetMapCoordinates(enemy), weapon.Range))
            {
                var uid = candidate.Owner;
                if (uid == enemy || candidate.Comp.CurrentState != MobState.Alive || !HasComp<MindContainerComponent>(uid) ||
                    HasComp<AspisDefenceRaiderComponent>(uid) || Transform(uid).MapUid != e.Surface || HasComp<GodmodeComponent>(uid)) continue;
                if (Vector2.Distance(origin, Transform(uid).WorldPosition) > weapon.Range) continue;
                target = uid;
                break;
            }
        }

        // A route can be temporarily unavailable if a protected object blocks the approach.
        // Do not revert to blindly smashing the nearest walls: retry on the next field update.
        if (target == null && targetCell == here)
        {
            if (TryComp<NPCSteeringComponent>(enemy, out _)) _steering.Unregister(enemy);
            return;
        }
        var destination = target is { } ent ? new EntityCoordinates(ent, Vector2.Zero) : new EntityCoordinates(e.Surface, Center(targetCell));
        var steering = _steering.Register(enemy, destination);
        steering.DirectMove = true;
        steering.Range = target != null ? Math.Max(0.35f, weapon.Range * 0.8f) : 0.18f;
        if (steering.Status == SteeringStatus.NoPath)
        {
            steering.FailedPathCount = 0;
            steering.Status = SteeringStatus.Moving;
        }
        if (target is not { } attack || TerminatingOrDeleted(attack)) return;
        if (!TryComp<CombatModeComponent>(enemy, out var combat)) return;
        _combat.SetInCombatMode(enemy, true, combat);
        if (Vector2.Distance(origin, Transform(attack).WorldPosition) <= weapon.Range && weapon.NextAttack <= _timing.CurTime)
            _melee.AttemptLightAttack(enemy, weaponUid, weapon, attack);
    }
}
