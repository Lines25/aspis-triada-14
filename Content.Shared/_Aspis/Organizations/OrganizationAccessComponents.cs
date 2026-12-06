using System;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;

namespace Content.Shared._Aspis.Organizations;

/// <summary>
/// Reader for organization-owned property. Networked fields are used only for
/// client prediction; the server always checks the live registry and the ID.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class OrganizationPropertyAccessReaderComponent : Component
{
    [DataField("organization"), AutoNetworkedField] public string OrganizationKey = string.Empty;
    public Guid Organization
    {
        get => Guid.TryParse(OrganizationKey, out var id) ? id : Guid.Empty;
        set => OrganizationKey = value == Guid.Empty ? string.Empty : value.ToString("D");
    }
    [DataField, AutoNetworkedField] public int RequiredSlot = 1;
    // Derived from the existing server-side saved access mask. Zero means
    // legacy single-slot fallback until the first authoritative refresh.
    [AutoNetworkedField] public int PredictionMask;
}

/// <summary>
/// Physical organization-issued card. Corporate access is independent of stock
/// station access tags; these replicated fields do not authorize a server action.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class OrganizationAccessCardComponent : Component
{
    [AutoNetworkedField] public string OrganizationKey = string.Empty;
    public Guid Organization
    {
        get => Guid.TryParse(OrganizationKey, out var id) ? id : Guid.Empty;
        set => OrganizationKey = value == Guid.Empty ? string.Empty : value.ToString("D");
    }
    [DataField, AutoNetworkedField] public int AccessMask;
    [DataField, AutoNetworkedField] public int PrimarySlot = 1;
    [DataField, AutoNetworkedField] public string IssuedForRole = string.Empty;
    [DataField, AutoNetworkedField] public string OrganizationName = string.Empty;
}

public sealed class OrganizationPropertyAccessCheckEvent(EntityUid user) : EntityEventArgs
{
    public EntityUid User = user;
    public bool Authorized;
}

/// <summary>
/// Progressive price for the NEXT company-local access slot. Slot numbers
/// are labels; the price is based on how many profiles have been purchased.
/// Kept in Shared so the UI never advertises a different price than the server.
/// </summary>
public static class OrganizationAccessPricing
{
    public const int MaxSlots = 5;
    public const long PrintedCardPrice = 10_000;

    public static long NextSlotPrice(int purchasedCount) => purchasedCount switch
    {
        <= 0 => 100_000,
        1 => 240_000,
        2 => 520_000,
        3 => 810_000,
        4 => 1_100_000,
        _ => 0
    };
}
