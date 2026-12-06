using System;
using Content.Shared._Aspis.Organizations;
using Content.Shared.Access.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Content.Client._Aspis.Organizations;

/// <summary>Predict ordinary corporate doors without changing server authority.</summary>
public sealed class OrganizationAccessPredictionSystem : EntitySystem
{
    [Dependency] private AccessReaderSystem _reader = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<OrganizationPropertyAccessReaderComponent, OrganizationPropertyAccessCheckEvent>(OnCheck);
    }

    private void OnCheck(EntityUid uid, OrganizationPropertyAccessReaderComponent reader,
        OrganizationPropertyAccessCheckEvent args)
    {
        var organization = reader.Organization;
        if (organization == Guid.Empty)
            return;
        // Membership affiliation is replicated already. It is not sufficient on
        // its own: a matching physical ID must also be present in the normal
        // hands / ID slot / PDA access search.
        if (!TryComp<OrganizationAffiliationComponent>(args.User, out var affiliation) ||
            !Guid.TryParse(affiliation.OrganizationId, out var memberOrg) || memberOrg != organization)
            return;
        var mask = reader.PredictionMask & 31;
        if (mask == 0 && reader.RequiredSlot is >= 1 and <= OrganizationAccessPricing.MaxSlots)
            mask = 1 << (reader.RequiredSlot - 1);
        if (mask == 0)
            return;
        foreach (var item in _reader.FindPotentialAccessItems(args.User))
        {
            if (!TryComp<OrganizationAccessCardComponent>(item, out var card) ||
                card.Organization != organization || (card.AccessMask & mask) == 0)
                continue;
            args.Authorized = true;
            return;
        }
    }
}
