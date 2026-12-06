using System;
using System.Linq;
using Content.Shared._Aspis.Organizations;
using Robust.Shared.IoC;

namespace Content.Server._Aspis.Organizations;

public sealed partial class OrganizationSystem
{
    [Dependency] private AspisDefenceEncounterSystem _aspisDefence = default!;

    private static bool IsDefence(SectorQuotaClaim claim) => claim.Scenario.Proof == QuotaProofKind.PlanetaryDefence;

    private SectorQuotaOffer? MakeAspisDefenceOffer(int slot)
    {
        if (!_aspisDefence.Available) return null;
        var robots = _random.Next(0, 2) == 1;
        var waves = AspisDefenceEncounterSystem.Waves(slot);
        var scenario = new QuotaScenarioDefinition(
            robots ? "company.security.planet.robots" : "company.security.planet.xeno",
            OrganizationKind.Company, OrganizationQuotaWorkflow.PlanetaryDefence,
            QuotaProofKind.PlanetaryDefence, slot, slot, 18, 4, 25, 180,
            RewardPercent: 200);
        var work = 18 + waves * 4;
        return new SectorQuotaOffer(waves, work + 25, [waves, 0, 0, 0], 0, scenario, work);
    }

    private bool TryIssueAspisDefenceRoute(EntityUid actor, SectorQuotaClaim claim, out string error)
    {
        return _aspisPlanetaryRoutes.TryIssueDefenceRoute(actor, claim.Code, claim.DifficultySlot,
            claim.Scenario.Id.EndsWith(".robots", StringComparison.Ordinal), out error);
    }

    private SectorQuotaClaim? FindAspisDefence(string code) => _sectorQuotaClaims.Values.FirstOrDefault(c =>
        c.Code == code && IsDefence(c) && !c.Completed && _gameTiming.CurTime < c.Deadline);

    public bool IsAspisDefenceActive(string code) => _store.Available && FindAspisDefence(code) is { } claim &&
        _organizations.TryGetValue(claim.Organization, out var org) &&
        org.InsolvencyState == OrganizationInsolvencyState.Active;

    public bool CanOperateAspisDefence(EntityUid actor, string code)
    {
        if (!IsAspisDefenceActive(code) || FindAspisDefence(code) is not { } claim ||
            !TryGetCharacter(actor, out var key, out _) || !IsOriginalController(actor)) return false;
        return _organizations.TryGetValue(claim.Organization, out var org) && org.Members.ContainsKey(key);
    }

    public void ReportAspisDefenceWave(string code, int cleared)
    {
        if (!IsAspisDefenceActive(code) || FindAspisDefence(code) is not { } claim ||
            cleared != _aspisDefence.ClearedWaves(code) || cleared != claim.DeliveredByPost[0] + 1 || cleared > claim.Units)
            return;
        claim.DeliveredByPost[0] = cleared;
        NotifyQuotaAssignee(claim, $"Оборона: відбито {cleared}/{claim.Units} хвиль.", false);
    }

    public void FailAspisDefence(string code, string reason)
    {
        var found = _sectorQuotaClaims.FirstOrDefault(pair => pair.Value.Code == code && IsDefence(pair.Value));
        if (found.Value is not { } claim || claim.Completed) return;
        NotifyQuotaAssignee(claim, $"Квоту {code} провалено: {reason}", false);
        _sectorQuotaClaims.Remove(found.Key);
        _sectorQuotaOffers.Remove(found.Key);
    }

    public bool TryCompleteAspisDefence(string code, EntityUid relay)
    {
        if (!_aspisDefence.CanSettle(code, relay) || !IsAspisDefenceActive(code)) return false;
        var found = _sectorQuotaClaims.FirstOrDefault(pair => pair.Value.Code == code && IsDefence(pair.Value));
        if (found.Value is not { } claim || claim.Completed || _aspisDefence.ClearedWaves(code) != claim.Units ||
            !_organizations.TryGetValue(claim.Organization, out var org)) return false;
        var proof = "aspis-defence-" + claim.Code;
        if (!_acceptedCargoProofs.Add(proof)) return false;
        claim.ProcessedCargoReferences.Add(proof);
        claim.DeliveredByPost[0] = claim.Units;
        claim.VerifiedQualityTotal = claim.Units * 100;
        claim.Completed = true;
        // Use the standard demand budget and deferred settlement. No separate minting.
        var paid = TryPayVerifiedQuota(org, found.Key.Slot, found.Key.Category, claim.Code, claim.Units);
        claim.SettlementPending = !paid;
        NotifyQuotaAssignee(claim, paid ? "Оборонну квоту виконано. Винагороду зараховано." :
            "Оборонну квоту виконано. Виплата очікує вільного попиту.", paid);
        return true;
    }
}
