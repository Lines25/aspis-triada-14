using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Content.Server._Triad.Drydock;
using Content.Server._Triad.Shipyard;
using Content.Server.Database;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared._Triad.CCVar;
using Content.Shared._Triad.Drydock;
using Content.Shared._Triad.Shipyard.Save;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    /// <summary>
    /// Asks the client for its local saves
    /// </summary>
    private void RequestImportManifest(EntityUid uid, EntityUid player, Enum uiKey)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled)
            || !_configManager.GetCVar(TriadCCVars.DrydockImportEnabled))
        {
            return;
        }

        _ui.ServerSendUiMessage(uid, uiKey, new ShipyardConsoleImportManifestRequestMessage(), player);
    }

    /// <summary>
    /// Receives the client's list of local saves and offers the valid ones as imports. Never
    /// reports per-file results, so a client can't probe which forgeries pass.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnImportManifestMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleImportManifestMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        var viewer = DrydockViewerOf(component, player);
        viewer.Importables = new();
        viewer.OfferedImports = new();
        viewer.ImportOfferAccount = null;

        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled)
            || !_configManager.GetCVar(TriadCCVars.DrydockImportEnabled))
        {
            RefreshDrydockUi(uid, component, player, (ShipyardConsoleUiKey)args.UiKey);
            return;
        }

        if (!TryGetOperatorAccount(player, out var operatorAccount)
            || DrydockBarsOperator(player, component)
            || !_mind.TryGetMind(player, out _, out var mind)
            || mind.UserId == null)
        {
            RefreshDrydockUi(uid, component, player, (ShipyardConsoleUiKey)args.UiKey);
            return;
        }

        _ = OfferImportsAsync(uid, component, player, operatorAccount, mind.UserId.Value, args.Candidates, (ShipyardConsoleUiKey)args.UiKey);
    }

    /// <summary>
    /// Filters the client's save list and publishes what's left. A player who's out of imports is
    /// offered nothing.
    /// </summary>
    private async Task OfferImportsAsync(
        EntityUid uid,
        ShipyardConsoleComponent component,
        EntityUid player,
        Guid operatorAccount,
        NetUserId userId,
        List<DrydockImportCandidate> candidates,
        ShipyardConsoleUiKey uiKey)
    {
        var enforcing = _tamperPolicy.IsEnforcing();
        var remaining = int.MaxValue;

        if (enforcing && !_configManager.GetCVar(TriadCCVars.DrydockImportUnlimited))
        {
            var budget = _configManager.GetCVar(TriadCCVars.DrydockImportBudget);
            var spent = await _consumedStore.CountForPlayerAsync(operatorAccount, default);
            remaining = Math.Max(0, budget - spent);
        }

        var offered = new List<DrydockImportShipInfo>();
        var accepted = new Dictionary<string, DrydockImportCandidate>();

        foreach (var candidate in candidates)
        {
            if (offered.Count >= remaining)
                break;

            if (string.IsNullOrWhiteSpace(candidate.FileId) || accepted.ContainsKey(candidate.FileId))
                continue;

            if (!_tamperPolicy.ShouldOfferForImport(candidate.PublicKey, userId))
                continue;

            // An already-spent file cannot be filtered out here, because that needs its hash and the
            // manifest carries none. It is refused at import instead. An enforcing server retires the
            // file to backup, which takes it off this list; a permissive one leaves it on the
            // player's disk, so there it stays listed and the refusal is what a second press meets.
            accepted[candidate.FileId] = candidate;
            offered.Add(new DrydockImportShipInfo(candidate.FileId, candidate.Name, candidate.Appraisal));
        }

        // Dropped if the player closed the console meanwhile; the next open sends a fresh manifest.
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player)
            || !component.DrydockViewers.TryGetValue(player, out var viewer))
        {
            return;
        }

        viewer.Importables = offered;
        viewer.OfferedImports = accepted;
        viewer.ImportOfferAccount = operatorAccount;

        RefreshDrydockUi(uid, component, player, uiKey);
    }

    [SubscribeLocalEvent]
    private async void OnImportMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleImportMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        // Taken before the first await and given back however this ends, so a second press while the
        // database is being read is refused rather than run alongside the first.
        if (component.ImportInProgress)
        {
            Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-in-progress"));
            return;
        }

        component.ImportInProgress = true;
        try
        {
            await TryImportLegacyShip(uid, component, player, args.FileId, args.YamlData, (ShipyardConsoleUiKey)args.UiKey);
        }
        catch (Exception e)
        {
            _sawmill.Error($"Legacy import threw {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            // Unconditional: a console left marked busy by a throw would refuse every later import
            // with no way back short of a restart.
            component.ImportInProgress = false;
        }
    }

    /// <summary>
    /// Imports one legacy save: load it, size it, give it a berth and store it. The save's hash is
    /// used up only after the store succeeds, and a berth created for a failed import is removed
    /// again.
    /// </summary>
    internal async Task<bool> TryImportLegacyShip(
        EntityUid uid,
        ShipyardConsoleComponent component,
        EntityUid player,
        string fileId,
        string yamlData,
        ShipyardConsoleUiKey uiKey)
    {
        if (!_configManager.GetCVar(TriadCCVars.DrydockEnabled)
            || !_configManager.GetCVar(TriadCCVars.DrydockImportEnabled))
        {
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-disabled"));
        }

        if (CarrierRulesFor(uid) != null)
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-carrier"));

        if (!TryGetOperatorAccount(player, out var operatorAccount))
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-no-account"));

        if (DrydockBarsOperator(player, component))
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-barred"));

        // The offer is the gate: a file the server did not just list cannot be imported, and a list
        // built for another captain is not this one's to spend.
        if (string.IsNullOrWhiteSpace(fileId)
            || !component.DrydockViewers.TryGetValue(player, out var viewer)
            || viewer.ImportOfferAccount != operatorAccount
            || !viewer.OfferedImports.TryGetValue(fileId, out var candidate))
        {
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-stale-offer"));
        }

        if (!_mind.TryGetMind(player, out _, out var mind) || mind.UserId == null)
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-no-character"));

        if (!_player.TryGetSessionByEntity(player, out var session))
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-no-session"));

        if (string.IsNullOrWhiteSpace(yamlData))
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-empty-file"));

        var envelope = AuthenticatedShipFile.FromShipFile(yamlData);
        var hash = envelope.GetHash();

        // The grid document, unwrapped. The loader takes this and not the file: the envelope wraps
        // it alongside the signature and the appraisal, so handing over the whole file makes the
        // loader look for `meta` at the root and throw. This is what the old load path passed too.
        var shipYaml = envelope.ShipYamlString();

        var shipName = shipYaml is { } yaml ? ExtractShipNameFromYaml(yaml) : null;
        if (string.IsNullOrWhiteSpace(shipName))
            shipName = candidate.Name;
        if (string.IsNullOrWhiteSpace(shipName))
            shipName = $"ImportedShip_{DateTime.Now:yyyyMMdd_HHmmss}";

        // The authority, with the payload finally in hand. The manifest filter only decided what to
        // draw; this is the same call the old load path made.
        LoadDecision decision;
        try
        {
            decision = _tamperPolicy.EvaluateLoad(envelope, mind.UserId.Value, shipName);
        }
        catch (Exception ex)
        {
            _sawmill.Warning($"Import EvaluateLoad threw {ex.GetType().Name}; refusing: {ex.Message}");
            decision = new LoadDecision(false, TriadShipyardEventType.LoadRejectedInvalidSignature, "shipyard-tamper-blocked-invalid-signature");
        }

        if (!decision.Allow)
        {
            _ = _tamperPolicy.RecordLoadAsync(
                envelope, mind.UserId.Value, session.Name, shipName, decision.ResolvedEvent,
                loadTimeAppraisal: null,
                roundId: DrydockRoundId, serverName: null, vesselId: null, mapId: null,
                sourceFilePath: fileId, deedHolderEntity: null);
            // Triad: the tamper policy's own reason, the same key the ordinary load path reads.
            return Refuse(uid, component, player, Loc.GetString(decision.PopupReasonLocId ?? "shipyard-tamper-blocked-invalid-signature"));
        }

        var enforcing = _tamperPolicy.IsEnforcing();

        // Replay protection is not the tamper policy's business. The gate above is: it decides
        // whether a document is trusted enough to load at all. These two decide whether a file that
        // has already bought a ship can buy another, and whether this account has any import
        // allowance left, and both answers hold whatever mode the signature check is in.
        //
        // Gating them behind enforcement is what let a notify-mode server hand out the same hull
        // over and over: the console drops a spent file from its own cache, but the client re-sends
        // its whole manifest every time the UI opens, so the file came straight back and imported
        // again for free. Reported from the 2026-09-07 play test with the same cruiser listed four
        // times over.
        //
        // A test server can switch both off with DrydockImportUnlimited, which then also skips the
        // spend and the local-file retirement below, so a tester can import one save repeatedly.
        var unlimited = _configManager.GetCVar(TriadCCVars.DrydockImportUnlimited);

        if (!unlimited && await _consumedStore.IsConsumedAsync(hash, default))
            return await RefuseAsync(uid, component, player, uiKey, Loc.GetString("shipyard-console-import-error-already-imported"));

        var budget = _configManager.GetCVar(TriadCCVars.DrydockImportBudget);
        if (!unlimited && await _consumedStore.CountForPlayerAsync(operatorAccount, default) >= budget)
            return await RefuseAsync(uid, component, player, uiKey, Loc.GetString("shipyard-console-import-error-budget"));

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return false;

        // Stage it the way a purchase does. This is the only way to learn the hull's size: a class is
        // its built tile count, and nothing in the envelope carries one.
        if (string.IsNullOrWhiteSpace(shipYaml)
            || !TryPurchaseShuttleFromYamlData(uid, shipYaml, out var shuttleUid)
            || shuttleUid is not { } grid)
        {
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-load-failed"));
        }

        if (!TryComp<MapGridComponent>(grid, out var mapGrid))
        {
            QueueDel(grid);
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-invalid-grid"));
        }

        // A file that already carries a drydock identity describes a hull the drydock has filed.
        // Importing it would file a revision onto that row and, for a hull that is out, mark the
        // row stored while the original flies: the duplicate the design refuses outright.
        if (HasComp<DrydockIdentityComponent>(grid))
        {
            QueueDel(grid);
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-already-filed"));
        }

        var ignoreTileCap = _configManager.GetCVar(TriadCCVars.DrydockIgnorePassMaxLimit);
        var exceedsTileCap = _drydock.ExceedsTileCap(grid, out var tiles);

        // Give the player a warning if it exceeds over the limit and ignore tile capacity is enabled
        // Otherwise, just delete the ship and refuse
        if (ignoreTileCap && exceedsTileCap)
        {
            ReportConsoleInfo(player, Loc.GetString("shipyard-console-import-error-too-large-warning", ("tiles", tiles), ("max", _drydock.MaxShipTiles)));
        }
        else if (exceedsTileCap)
        {
            QueueDel(grid);
            return Refuse(uid, component, player, Loc.GetString("shipyard-console-import-error-too-large", ("tiles", tiles), ("max", _drydock.MaxShipTiles)));
        }

        // The file loaded map-initialized, so its first map init happens here, before the store:
        // fills the old writer never saved (door electronics above all) are kept and filed with it.
        _drydock.InitializeImportedShip(grid);

        var sizeClass = _drydockSizes.GetSizeClass((grid, mapGrid));
        var character = _drydock.CharacterOf(player);

        // Check if the player already has a free berth first. If not, give them a new one that fits the hull
        var grant = DrydockBerthResult.Success;
        int? berthId = null;
        var reused = false;
        try
        {
            var hullClass = sizeClass.ToString();
            var slots = await _drydockStore.GetBerths(operatorAccount);
            reused = FittingFreeBerths(
                slots.Where(s => s.Berth.CharacterIndex == null || character == null || s.Berth.CharacterIndex == character).ToList(),
                hullClass).Count > 0;

            if (!reused)
            {
                (grant, berthId) = await _drydockStore.TryAddBerth(
                    operatorAccount, character, sizeClass, DrydockBerthKind.Granted, 0, operatorAccount, DrydockRoundId, DrydockCaps());
            }
        }
        catch (Exception e)
        {
            _sawmill.Error($"Import of '{shipName}': the berth could not be granted: {e.Message}");
            QueueDel(grid);
            return Refuse(uid, component, player, DrydockError(DrydockConsoleVerb.BerthGrant, "drydock-error-berth-grant-failed"));
        }

        var granted = !reused && grant == DrydockBerthResult.Success;

        // A loaded file's permits have no live owner: the owner uid and mind are session-local and
        // never written, so the store's purge would take every one of them. This claims the ones
        // issued to the importer's character and seizes the rest, since a permit follows its person
        // and never a ship file somebody else saved; the store then keeps exactly those.
        _contrabandPermit.InitializePermitItemsOnGrid(grid, player);

        var result = await _drydock.TryStoreShip(grid, operatorAccount, DrydockRoundId, berthId, ownerUid: player, ignoreTileCap: ignoreTileCap);

        if (result.Result != DrydockStoreResult.Success)
        {
            // The store refused, so the grid is still ours to clean up. Only a berth this import
            // granted goes with it; a free one the character already had stays theirs.
            if (!TerminatingOrDeleted(grid))
                QueueDel(grid);
            if (granted && berthId is { } grantedBerth)
                await _drydockStore.TryRemoveBerth(grantedBerth, operatorAccount, DrydockAuditAction.BerthDelete, operatorAccount, DrydockRoundId);

            if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
                return false;

            // Nowhere to reuse either: the limit is the reason, not the empty garage.
            if (!granted && !reused && result.Result is DrydockStoreResult.NoBerth or DrydockStoreResult.BerthTooSmall)
            {
                var hit = grant == DrydockBerthResult.BerthClassLimit ? DrydockBerthLimitHit.Class : DrydockBerthLimitHit.Total;
                return await RefuseAsync(uid, component, player, uiKey, DrydockLimitText(DrydockConsoleVerb.BerthGrant, hit, sizeClass));
            }

            // Triad: chat failure feedback. The store's own reason, not a guess: the enum names why a
            // freshly staged hull could not be filed even though its berth had already been granted.
            var storeReason = result.Result switch
            {
                DrydockStoreResult.NoBerth => "no berth was available",
                DrydockStoreResult.BerthTooSmall => "no berth fit this hull",
                DrydockStoreResult.BerthOccupied => "that berth is occupied",
                DrydockStoreResult.OrganicsAboard => "a crew member was aboard",
                DrydockStoreResult.HazardAboard => "a hazard was aboard",
                DrydockStoreResult.Disabled => "drydock storage is off",
                DrydockStoreResult.InProgress => "that ship was already mid-operation",
                DrydockStoreResult.Cancelled => "the operation was cancelled",
                DrydockStoreResult.TooLarge => "the hull is over the tile limit",
                _ => "the ship would not serialize",
            };
            return await RefuseAsync(uid, component, player, uiKey, Loc.GetString("shipyard-console-import-error-store-failed", ("reason", storeReason)));
        }

        // Filed, so the save is spent, whatever the tamper mode: the ship this produced is real and
        // retrievable, so the file that bought it has to be marked gone. The one exception is a test
        // server running DrydockImportUnlimited, where nothing is spent.
        if (!unlimited
            && !await _consumedStore.TryConsumeAsync(hash, operatorAccount, result.ShipId, shipName, DrydockRoundId, default))
        {
            // Another import of the same file won the race. The ship is already filed under that
            // one, so this is a log line rather than a rollback: the unique index did its job.
            _sawmill.Warning($"Import of '{shipName}' lost the consume race; the hash was already spent.");
        }

        // Retire the local copy the way the old load path did, so the menu stops offering a file
        // that can no longer be imported. Enforcing only, unlike the ledger above: this is the one
        // step that reaches the player's disk, and the same file still has to load on a server that
        // is not draining saves yet. On a permissive server the file stays listed and a second press
        // is refused by the ledger, which is the authority either way. Never under
        // DrydockImportUnlimited, whose point is that the file stays importable.
        if (enforcing && !unlimited && !TerminatingOrDeleted(player))
            RaiseNetworkEvent(new DeleteLocalShipFileMessage(fileId), session);

        _ = _tamperPolicy.RecordLoadAsync(
            envelope, mind.UserId.Value, session.Name, shipName, decision.ResolvedEvent,
            loadTimeAppraisal: null,
            roundId: DrydockRoundId, serverName: null, vesselId: null, mapId: null,
            sourceFilePath: fileId, deedHolderEntity: null);

        // The drydock's own timeline records the import whatever the tamper mode, because the tamper
        // audit stops writing entirely when the check is off and an import must still leave a trace.
        await _drydockStore.WriteAudit(new DrydockAudit
        {
            CreatedAt = DateTime.UtcNow,
            Action = DrydockAuditAction.Imported,
            ShipGuid = result.ShipId,
            ShipName = shipName,
            ActorUserId = operatorAccount,
            BerthId = berthId,
            RoundId = DrydockRoundId,
            Reason = unlimited
                ? "unlimited imports: the save was not spent"
                : enforcing ? null : "tamper check not enforcing",
        });

        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return true;

        // The file is spent, so drop it from the offer before the refresh redraws the list. Under
        // DrydockImportUnlimited it is not, and stays offered for the next press.
        if (!unlimited)
        {
            viewer.OfferedImports.Remove(fileId);
            viewer.Importables = viewer.Importables.Where(i => i.FileId != fileId).ToList();
        }

        if (result.ShipId is { } importedId)
            RecordCaptain(importedId, player);

        PlayConfirmSound(player, uid, component);
        await RefreshDrydockState(uid, component, player, uiKey);
        return true;
    }

    /// <summary>Refuses an import with the deny sound and a chat message.</summary>
    private bool Refuse(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, string reason)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(player))
            return false;

        DenyWithReason(player, uid, component, reason);
        return false;
    }

    /// <summary>Refuses an import and refreshes the console.</summary>
    private async Task<bool> RefuseAsync(EntityUid uid, ShipyardConsoleComponent component, EntityUid player, ShipyardConsoleUiKey uiKey, string reason)
    {
        Refuse(uid, component, player, reason);
        await RefreshAfterRefusal(uid, component, player, uiKey);
        return false;
    }
}
