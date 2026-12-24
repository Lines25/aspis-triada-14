using Content.Client.UserInterface.Fragments;
using Content.Shared._Triad.CartridgeLoader.Cartridges;
using Robust.Client.UserInterface;

namespace Content.Client._Triad.CartridgeLoader.Cartridges;

public sealed partial class ShuttleStatisticsUi : UIFragment
{
    private ShuttleStatisticsUiFragment? _fragment;

    public override Control GetUIFragmentRoot()
    {
        return _fragment!;
    }

    public override void Setup(BoundUserInterface userInterface, EntityUid? fragmentOwner)
    {
        _fragment = new ShuttleStatisticsUiFragment();
    }

    public override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is ShuttleStatisticsUiState cast)
            _fragment?.UpdateState(cast);
    }
}
