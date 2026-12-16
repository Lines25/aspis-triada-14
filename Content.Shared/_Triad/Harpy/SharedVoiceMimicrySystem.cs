using Content.Shared.Speech;
using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.Harpy;

/// <summary>
/// Swaps allowed emotes on both sides, since the client builds the emote radial from them.
/// </summary>
// Reference: EmotesMenu and SharedChatSystem.AllowedToUseEmote, which both filter emotes by AllowedEmotes.
public abstract class SharedVoiceMimicrySystem : EntitySystem
{
    [Dependency] private IPrototypeManager _protoManager = default!;
    [Dependency] private IComponentFactory _componentFactory = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VoiceMimicryComponent, ComponentStartup>(OnStartup);
    }

    private void OnStartup(Entity<VoiceMimicryComponent> ent, ref ComponentStartup args)
    {
        if (TryComp<SpeechComponent>(ent, out var speech))
            ent.Comp.OriginalAllowedEmotes = new(speech.AllowedEmotes);

        UpdateAllowedEmotes(ent);
    }

    // This one will update all the allowed emotes. Get all the VoiceMimicry from yml and set which emotes is allowed.
    protected void UpdateAllowedEmotes(Entity<VoiceMimicryComponent> ent)
    {
        if (ent.Comp.OriginalAllowedEmotes == null || !TryComp<SpeechComponent>(ent, out var speech))
            return;

        var selected = ent.Comp.Selected ?? ent.Comp.DefaultVoice;
        if (selected == ent.Comp.DefaultVoice)
        {
            speech.AllowedEmotes = new(ent.Comp.OriginalAllowedEmotes);
            return;
        }

        if (!_protoManager.TryIndex(selected, out var species)
            || !_protoManager.TryIndex(species.Prototype, out var mob)
            || !mob.TryGetComponent<SpeechComponent>(out var speciesSpeech, _componentFactory))
            return;

        speech.AllowedEmotes = new(speciesSpeech.AllowedEmotes);
    }
}
