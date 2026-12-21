using Content.Server.Power.Components;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server.Power.EntitySystems;

internal sealed partial class ChargerSystem
{
    // Handles guns with a charger comp could resume charging their battery after firing
    [SubscribeLocalEvent]
    private void OnGunShot(Entity<ChargerComponent> ent, ref GunShotEvent args)
    {
        // Get the gun's charging slot, skip if it has none
        if (!_container.TryGetContainer(ent, ent.Comp.SlotId, out var container))
            return;

        // Find each battery in the slot and restart charging it, full or EMP'd batteries are skipped
        foreach (var contained in container.ContainedEntities)
        {
            if (!SearchForBattery(contained, out var battery, out _))
                continue;

            StartChargingBattery(ent, ent.Comp, battery.Value);
        }
    }
}
