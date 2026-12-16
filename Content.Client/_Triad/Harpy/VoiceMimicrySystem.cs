using Content.Shared._Triad.Harpy;

namespace Content.Client._Triad.Harpy;

public sealed partial class VoiceMimicrySystem : SharedVoiceMimicrySystem
{
    [SubscribeLocalEvent]
    private void OnHandleState(Entity<VoiceMimicryComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        UpdateAllowedEmotes(ent);
    }
}
