using Robust.Client.UserInterface.Controls;

namespace Content.Client._Triad.Shipyard.UI;

/// <summary>A pickable list row, framed like a berth row on the shipyard console.</summary>
[Virtual]
public class DrydockSelectRow : ContainerButton
{
    private bool _selected;

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            UpdateFrame();
        }
    }

    protected override void DrawModeChanged()
    {
        base.DrawModeChanged();
        UpdateFrame();
    }

    private void UpdateFrame()
    {
        StyleBoxOverride = _selected ? DrydockBerthRow.SelectedFrame
            : DrawMode == DrawModeEnum.Normal ? DrydockBerthRow.RestFrame
            : DrydockBerthRow.HoverFrame;
    }
}
