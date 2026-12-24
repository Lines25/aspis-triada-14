using Content.Shared._Triad.Harpy;
using Robust.Client.UserInterface;
using Robust.Shared.Prototypes;

namespace Content.Client._Triad.Harpy;

// Reference: ToggleableClothingBoundUserInterface.
public sealed class VoiceMimicryBoundUserInterface : BoundUserInterface
{
    [Dependency] private IPrototypeManager _proto = default!;

    private VoiceMimicryWindow? _window;

    public VoiceMimicryBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<VoiceMimicryWindow>();
        _window.OnSpeciesSelected += species => SendMessage(new VoiceMimicrySelectMessage(species));

        if (EntMan.TryGetComponent<VoiceMimicryComponent>(Owner, out var comp))
            _window.Populate(_proto, comp);
    }
}
