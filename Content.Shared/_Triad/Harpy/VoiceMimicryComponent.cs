using Content.Shared.Chat.Prototypes;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Speech;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Triad.Harpy;

/// <summary>
/// Swap it's speech and emote sound with other species.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class VoiceMimicryComponent : Component
{
    /// <summary>
    /// Species that can be mimicked.
    /// </summary>
    [DataField]
    public List<ProtoId<SpeciesPrototype>> Species = new();

    /// <summary>
    /// The entity's own voice. Picking it restores the original sounds.
    /// </summary>
    [DataField]
    public ProtoId<SpeciesPrototype> DefaultVoice = "Human";

    [DataField, AutoNetworkedField]
    public ProtoId<SpeciesPrototype>? Selected;

    [DataField]
    public EntProtoId Action = "ActionVoiceMimicry";

    [DataField]
    public EntityUid? ActionEntity;

    [ViewVariables]
    public ProtoId<SpeechSoundsPrototype>? OriginalSpeechSounds;

    [ViewVariables]
    public Dictionary<Sex, ProtoId<EmoteSoundsPrototype>>? OriginalEmoteSounds;

    [ViewVariables]
    public List<ProtoId<EmotePrototype>>? OriginalAllowedEmotes;
}

// Reference: ToggleClothingUiKey in ToggleableClothingComponent.
[Serializable, NetSerializable]
public enum VoiceMimicryUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class VoiceMimicrySelectMessage(ProtoId<SpeciesPrototype> species) : BoundUserInterfaceMessage
{
    public ProtoId<SpeciesPrototype> Species = species;
}
