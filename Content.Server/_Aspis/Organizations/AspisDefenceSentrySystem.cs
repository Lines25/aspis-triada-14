using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Events;

namespace Content.Server._Aspis.Organizations;

[RegisterComponent]
public sealed partial class AspisDefenceSentryComponent : Component { }

[RegisterComponent]
public sealed partial class AspisDefenceSentryProjectileComponent : Component
{
    public EntityUid? Fortress;
}

/// <summary>Only perimeter sentry bullets are filtered. The filter runs on both
/// physical collision and the server's high-speed projectile raycast path.</summary>
public sealed class AspisDefenceSentrySystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AspisDefenceSentryComponent, AmmoShotEvent>(OnShot);
        SubscribeLocalEvent<AspisDefenceSentryProjectileComponent, PreventCollideEvent>(OnPreventCollide);
    }

    private void OnShot(EntityUid uid, AspisDefenceSentryComponent component, AmmoShotEvent args)
    {
        var grid = Transform(uid).GridUid;
        foreach (var projectile in args.FiredProjectiles)
        {
            if (TerminatingOrDeleted(projectile) || !HasComp<ProjectileComponent>(projectile)) continue;
            EnsureComp<AspisDefenceSentryProjectileComponent>(projectile).Fortress = grid;
        }
    }

    private void OnPreventCollide(EntityUid uid, AspisDefenceSentryProjectileComponent component, ref PreventCollideEvent args)
    {
        var target = args.OtherEntity;
        // Real obstacles still stop bullets; friendly characters, allied sentries and the
        // objective itself do not. Encounter ownership is captured when the bullet is fired.
        if (HasComp<AspisDefenceSentryComponent>(target) || HasComp<AspisDefenceRelayComponent>(target))
        {
            args.Cancelled = true;
            return;
        }
        if (!HasComp<MobStateComponent>(target)) return;
        if (!TryComp<AspisDefenceRaiderComponent>(target, out var raider) || component.Fortress == null || raider.Fortress != component.Fortress)
            args.Cancelled = true;
    }
}
