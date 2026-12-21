using Content.Server.Xenoarchaeology.Artifact.XAE;
using Content.Shared.EntityTable.EntitySelectors;

namespace Content.Server.Xenoarchaeology.Artifact.XAE.Components;

[RegisterComponent, Access(typeof(XAESpawnEntityTableSystem))]
public sealed partial class XAESpawnEntityTableComponent : Component
{
    [DataField(required: true)]
    public EntityTableSelector Table = default!;

    [DataField]
    public float Offset = 0.2f;
}
