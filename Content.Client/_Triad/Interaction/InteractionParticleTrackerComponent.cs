namespace Content.Client._Triad.Interaction;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class InteractionParticleTrackerComponent : Component
{
    [ViewVariables(VVAccess.ReadWrite), AutoPausedField]
    public TimeSpan ExpireTime;
}
