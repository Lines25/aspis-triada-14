using Content.Client.Resources;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using static Robust.Client.UserInterface.StylesheetHelpers;

namespace Content.Client.Stylesheets;

public sealed partial class StyleNano
{
    public const string ButtonPrimary = "ButtonPrimary";

    public static readonly Color ButtonColorPrimaryDefault = Color.FromHex("#2f4c6f");
    public static readonly Color ButtonColorPrimaryHovered = Color.FromHex("#3d6290");
    public static readonly Color ButtonColorPrimaryPressed = Color.FromHex("#26405e");
    public static readonly Color ButtonColorPrimaryDisabled = Color.FromHex("#1e3149");

    private static IEnumerable<StyleRule> TriadRules(IResourceCache resCache)
    {
        yield return Element<ContainerButton>().Class(ContainerButton.StyleClassButton).Class(ButtonPrimary)
            .Pseudo(ContainerButton.StylePseudoClassNormal)
            .Prop(Control.StylePropertyModulateSelf, ButtonColorPrimaryDefault);

        yield return Element<ContainerButton>().Class(ContainerButton.StyleClassButton).Class(ButtonPrimary)
            .Pseudo(ContainerButton.StylePseudoClassHover)
            .Prop(Control.StylePropertyModulateSelf, ButtonColorPrimaryHovered);

        yield return Element<ContainerButton>().Class(ContainerButton.StyleClassButton).Class(ButtonPrimary)
            .Pseudo(ContainerButton.StylePseudoClassPressed)
            .Prop(Control.StylePropertyModulateSelf, ButtonColorPrimaryPressed);

        yield return Element<ContainerButton>().Class(ContainerButton.StyleClassButton).Class(ButtonPrimary)
            .Pseudo(ContainerButton.StylePseudoClassDisabled)
            .Prop(Control.StylePropertyModulateSelf, ButtonColorPrimaryDisabled);

        yield return Element<TextureRect>().Class("TriadLogo")
            .Prop(TextureRect.StylePropertyTexture, resCache.GetTexture("/Textures/_Triad/Interface/Icons/triad.svg.png"))
            .Prop(Control.StylePropertyModulateSelf, Color.FromHex("#757575"));

        yield return Element<TextureRect>().Class("TriadLongLogo")
            .Prop(TextureRect.StylePropertyTexture, resCache.GetTexture("/Textures/_Triad/Interface/Icons/triadlong.svg.png"))
            .Prop(Control.StylePropertyModulateSelf, Color.FromHex("#757575"));

        yield return Element<TextureRect>().Class("ReztelLogo")
            .Prop(TextureRect.StylePropertyTexture, resCache.GetTexture("/Textures/_Triad/Interface/Icons/reztel.svg.png"))
            .Prop(Control.StylePropertyModulateSelf, Color.FromHex("#757575"));

        yield return Element<TextureRect>().Class("HeliosLogo")
            .Prop(TextureRect.StylePropertyTexture, resCache.GetTexture("/Textures/_Triad/Interface/Icons/helios.svg.png"))
            .Prop(Control.StylePropertyModulateSelf, Color.FromHex("#757575"));

        yield return Element<TextureRect>().Class("MedPlusLogo")
            .Prop(TextureRect.StylePropertyTexture, resCache.GetTexture("/Textures/_Triad/Interface/Icons/medplus.svg.png"))
            .Prop(Control.StylePropertyModulateSelf, Color.FromHex("#757575"));

        yield return Element<TextureRect>().Class("AdvancedEngineeringEnterprisesLogo")
            .Prop(TextureRect.StylePropertyTexture, resCache.GetTexture("/Textures/_Triad/Interface/Icons/aee.svg.png"))
            .Prop(Control.StylePropertyModulateSelf, Color.FromHex("#757575"));
    }
}
