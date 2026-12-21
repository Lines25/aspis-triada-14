using Content.Shared._ES.Sparks.Components;
using Content.Shared.Damage; // Triad - DamageChangedEvent lives here
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Projectiles;
using Robust.Shared.Spawners;

namespace Content.Shared._ES.Sparks;

public sealed partial class ESSparksSystem
{
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ESSparkOnHitComponent, DamageChangedEvent>(OnDamaged);
        SubscribeLocalEvent<ESSparkOnItemToggleComponent, ItemToggledEvent>(OnItemToggled);
        SubscribeLocalEvent<ESSparkOnProjectileHitComponent, ProjectileHitEvent>(OnProjectileHit);
        SubscribeLocalEvent<ESSparkOnDespawnComponent, TimedDespawnEvent>(OnDespawn);
        // Triad - TriggerEvent is server-only here; see Content.Server/_ES/Sparks/ESSparkOnTriggerSystem.cs
    }

    private void OnDamaged(EntityUid uid, ESSparkOnHitComponent comp, DamageChangedEvent args) // Triad - class event, not by-ref
    {
        var ent = new Entity<ESSparkOnHitComponent>(uid, comp);
        if (args.DamageDelta is null)
            return;

        if (args.DamageDelta.GetTotal() < ent.Comp.Threshold)
            return;

        DoSparks(ent, user: args.Origin);
    }

    private void OnItemToggled(Entity<ESSparkOnItemToggleComponent> ent, ref ItemToggledEvent args)
    {
        if (args.Activated != ent.Comp.ActivatedSpark)
            return;
        DoSparks(ent, user: args.User);
    }

    private void OnProjectileHit(Entity<ESSparkOnProjectileHitComponent> ent, ref ProjectileHitEvent args)
    {
        DoSparks(ent, args.Shooter);
    }

    private void OnDespawn(Entity<ESSparkOnDespawnComponent> ent, ref TimedDespawnEvent args)
    {
        DoSparks(ent);
    }
}
