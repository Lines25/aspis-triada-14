using System.Numerics;
using Content.Client.UserInterface.Controls;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;

namespace Content.Client._Triad.Shipyard.UI;

/// <summary>
/// A sentence, an optional warning line and two buttons. <see cref="DrydockTextPrompt"/> is the same
/// shape with a field in it.
/// </summary>
public sealed class DrydockConfirmPrompt : FancyWindow
{
    public DrydockConfirmPrompt(string title, string body, string confirmLabel, Action onConfirm, string? warning = null, bool destructive = false)
    {
        Title = title;
        // NaN height measures the contents; a fixed zero would clip them.
        SetSize = new Vector2(430, float.NaN);

        var column = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, Margin = new Thickness(14, 12) };

        var text = new RichTextLabel();
        text.SetMessage(FormattedMessage.FromMarkupPermissive(body));
        column.AddChild(text);

        if (warning != null)
            column.AddChild(new Label { Text = warning, Modulate = DrydockText.Warning, Margin = new Thickness(0, 10, 0, 0) });

        var confirm = new Button { Text = confirmLabel, StyleClasses = { "ButtonSquare" }, MinWidth = 110, HorizontalAlignment = HAlignment.Left };
        if (destructive)
            confirm.StyleClasses.Add("ButtonCaution");
        var cancel = new Button { Text = Loc.GetString("shipyard-console-prompt-cancel"), StyleClasses = { "ButtonSquare" }, MinWidth = 90, HorizontalAlignment = HAlignment.Right };

        confirm.OnPressed += _ =>
        {
            onConfirm();
            Close();
        };
        cancel.OnPressed += _ => Close();

        var buttons = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            Margin = new Thickness(0, 12, 0, 0),
            SeparationOverride = 8,
        };
        buttons.AddChild(confirm);
        buttons.AddChild(cancel);
        column.AddChild(buttons);

        ContentsContainer.AddChild(column);
    }
}
