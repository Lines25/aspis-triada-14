using System;
using Content.Shared._Aspis.Organizations;
using Content.Shared.Examine;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Timing;

namespace Content.Server._Aspis.Organizations;

[RegisterComponent]
public sealed partial class AspisDefenceRelayComponent : Component
{
    public bool Armed;
    public bool Active;
    public TimeSpan ActivateAt;
    public string ClaimCode = string.Empty;
}

[RegisterComponent]
public sealed partial class AspisDefenceRepairHintComponent : Component
{
    [DataField] public string Hint = string.Empty;
}

// The planetary quota controller must arm the relay only after a validated landing.
// This system intentionally never awards quota progress or money by itself.
public sealed class AspisDefenceRelaySystem : EntitySystem
{
    [Dependency] private AspisDefenceEncounterSystem _encounters = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AspisDefenceRelayComponent, GetVerbsEvent<AlternativeVerb>>(OnVerbs);
        SubscribeLocalEvent<AspisDefenceRelayComponent, ExaminedEvent>(OnExamineRelay);
        SubscribeLocalEvent<AspisDefenceRepairHintComponent, ExaminedEvent>(OnExamineRepair);
    }

    public bool TryArmAfterLanding(EntityUid relay, string claimCode)
    {
        if (string.IsNullOrWhiteSpace(claimCode) || !TryComp<AspisDefenceRelayComponent>(relay, out var comp))
            return false;
        if (comp.Armed)
            return string.Equals(comp.ClaimCode, claimCode, StringComparison.Ordinal);
        comp.ClaimCode = claimCode;
        comp.Armed = true;
        comp.ActivateAt = _timing.CurTime + TimeSpan.FromMinutes(5);
        return true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<AspisDefenceRelayComponent>();
        while (query.MoveNext(out var uid, out var relay))
            if (relay.Armed && !relay.Active && _timing.CurTime >= relay.ActivateAt)
                Activate(uid, relay);
    }

    private void OnVerbs(EntityUid uid, AspisDefenceRelayComponent relay, GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !relay.Armed || relay.Active)
            return;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = "Увімкнути передавач",
            Act = () => _encounters.TryManualActivation(args.User, uid, relay.ClaimCode)
        });
    }

    public bool TryActivateAuthorized(EntityUid uid, string validatedClaimCode)
    {
        if (!TryComp<AspisDefenceRelayComponent>(uid, out var relay) || !relay.Armed || relay.Active ||
            !string.Equals(relay.ClaimCode, validatedClaimCode, StringComparison.Ordinal))
            return false;
        Activate(uid, relay);
        return true;
    }

    private void Activate(EntityUid uid, AspisDefenceRelayComponent relay)
    {
        relay.Active = true;
        _appearance.SetData(uid, AspisDefenceRelayVisuals.Active, true);
        _popup.PopupEntity("Ретранслятор активовано.", uid);
    }

    private void OnExamineRelay(EntityUid uid, AspisDefenceRelayComponent relay, ExaminedEvent args)
    {
        if (relay.Active)
            args.PushMarkup("[color=green]Передавач працює.[/color]");
        else if (relay.Armed)
        {
            var seconds = Math.Max(0, (relay.ActivateAt - _timing.CurTime).TotalSeconds);
            args.PushMarkup($"[color=yellow]До активації: {TimeSpan.FromSeconds(seconds):mm\\:ss}.[/color]");
        }
        else
            args.PushMarkup("[color=yellow]Передавач вимкнено.[/color]");
    }

    private void OnExamineRepair(EntityUid uid, AspisDefenceRepairHintComponent comp, ExaminedEvent args)
    {
        args.PushMarkup($"[color=yellow]{comp.Hint}[/color]");
    }
}
