using Content.Server.Power.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;

namespace Content.Server._Triad.Weapons.Ranged.Systems;

/// <summary>
/// Updates the magazine-fed gun's visuals to sync with its battery magazine while it charges inside it buh
/// </summary>
public sealed partial class MagazineChargeVisualsSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedContainerSystem _container = default!;

    private const string MagazineSlot = "gun_magazine";

    private EntityQuery<MagazineAmmoProviderComponent> _magazineQuery;
    private EntityQuery<AppearanceComponent> _appearanceQuery;

    public override void Initialize()
    {
        base.Initialize();

        _magazineQuery = GetEntityQuery<MagazineAmmoProviderComponent>();
        _appearanceQuery = GetEntityQuery<AppearanceComponent>();
    }

    // Runs after GunSystem so the magazine's shot count is already updated
    [SubscribeLocalEvent(after: [typeof(GunSystem)])]
    private void OnChargeChanged(Entity<BatteryComponent> ent, ref ChargeChangedEvent args)
    {
        // Only batteries loaded in a gun's magazine slot
        if (!_container.TryGetContainingContainer((ent.Owner, null, null), out var container)
            || container.ID != MagazineSlot)
            return;

        // Only magazine-fed guns that have visuals
        var gun = container.Owner;
        if (!_magazineQuery.HasComp(gun)
            || !_appearanceQuery.TryComp(gun, out var appearance))
            return;

        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(ent, ref ammo);

        // If the battery having a no ammo provider, then just skips
        if (ammo.Capacity <= 0)
            return;

        _appearance.SetData(gun, AmmoVisuals.MagLoaded, true, appearance);
        _appearance.SetData(gun, AmmoVisuals.HasAmmo, ammo.Count != 0, appearance);
        _appearance.SetData(gun, AmmoVisuals.AmmoCount, ammo.Count, appearance);
        _appearance.SetData(gun, AmmoVisuals.AmmoMax, ammo.Capacity, appearance);
    }
}
