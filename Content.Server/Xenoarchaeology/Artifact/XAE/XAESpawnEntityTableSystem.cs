using System.Numerics;
using Content.Server.Xenoarchaeology.Artifact.XAE.Components;
using Content.Shared.EntityTable;
using Content.Shared.Xenoarchaeology.Artifact;
using Content.Shared.Xenoarchaeology.Artifact.XAE;
using Robust.Shared.Random;

namespace Content.Server.Xenoarchaeology.Artifact.XAE;

/// <summary>
/// Spawns the configured entity table when an artifact node activates.
/// </summary>
public sealed class XAESpawnEntityTableSystem : BaseXAESystem<XAESpawnEntityTableComponent>
{
    [Dependency] private EntityTableSystem _entityTable = default!;
    [Dependency] private IRobustRandom _random = default!;

    protected override void OnActivated(Entity<XAESpawnEntityTableComponent> ent, ref XenoArtifactNodeActivatedEvent args)
    {
        var offset = ent.Comp.Offset;
        foreach (var prototype in _entityTable.GetSpawns(ent.Comp.Table))
        {
            var coordinates = args.Coordinates.Offset(new Vector2(
                _random.NextFloat(-offset, offset),
                _random.NextFloat(-offset, offset)));
            Spawn(prototype, coordinates);
        }
    }
}
