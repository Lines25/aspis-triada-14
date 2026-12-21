using Content.Server.Explosion.EntitySystems;
using Content.Shared._ES.Sparks;
using Content.Shared._ES.Sparks.Components;

namespace Content.Server._Triad.Sparks;

public sealed partial class SparkOnTriggerSystem : EntitySystem
{
    [Dependency] private ESSparksSystem _sparks = default!;

    [SubscribeLocalEvent]
    private void OnTrigger(EntityUid uid, ESSparkOnTriggerComponent comp, TriggerEvent args)
    {
        _sparks.DoSparks(new Entity<ESSparkOnTriggerComponent>(uid, comp));
    }
}
