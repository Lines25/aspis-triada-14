using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using System.Threading.Tasks;
using Content.Server._Mono.Shuttles.Components;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._Triad.ContrabandPermit;
using Content.Server._NF.Bank;
using Content.Server._NF.Station.Components;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Nuke;
using Content.Server.Database;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Components;
using Content.Server.Station.Systems;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._Triad.CCVar;
using Content.Shared._Triad.ContrabandPermit;
using Content.Shared._Triad.Shipyard.Save.Contraband;
using Content.Shared._Triad.ShipSize;
using Content.Shared.Anomaly.Components;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Components;
using Content.Shared.NodeContainer;
using Content.Shared.Nuke;
using Content.Shared.Shuttles.Components;
using Content.Shared.Singularity.Components;
using Content.Shared.Station.Components;
using Content.Shared.Store.Components;
using Robust.Shared.Configuration;
using Robust.Shared.Physics.Components;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Utility;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using Content.Shared._WF.SafetyDepositBox.Components;
using Robust.Shared.Random;
using Robust.Shared.Prototypes;
using Content.Shared.Coordinates;
using Content.Server.Preferences.Managers;
using Robust.Shared.Player;
using Content.Shared.Mind;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._Triad.Drydock;
using Content.Shared.Paper;
using Content.Server._Triad.Timing;
using Content.Server.Cargo.Systems;
using Content.Server.Construction.Components;
using Content.Server.Power.Components;
using Content.Server.RoundEnd;
using Content.Shared.Anomaly;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Fluids.Components;
using Content.Shared.Stacks;
using Content.Shared.Tag;
using Robust.Shared.Physics;

namespace Content.Server._Triad.Drydock;

/// <summary>
/// Saves a deeded ship into the database and removes it from the map, entirely in memory. The work
/// is spread over many ticks on a paused private map, so one captain waits instead of the whole
/// server stalling.
/// </summary>
public sealed partial class DrydockSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IServerPreferencesManager _prefs = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IDependencyCollection _dependency = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private PaperSystem _paper = default!;
    [Dependency] private RoundEndSystem _roundEndSystem = default!;
    [Dependency] private DrydockStore _store = default!;
    [Dependency] private DrydockFidelitySystem _fidelity = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private ShipSizeSystem _shipSize = default!;
    [Dependency] private SharedAnomalyCoreSystem _anomalyCore = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private PricingSystem _pricing = default!;
    [Dependency] private SharedMindSystem _mind = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private ContrabandPermitSystem _contrabandPermit = default!;

    /// <summary>
    /// Components removed before saving: derived state, or references that break across a reload.
    /// </summary>
    private static readonly Type[] StoreStripList =
    {
        typeof(ShipRepairDataComponent),
        typeof(StationMemberComponent),
        typeof(ShuttleConsoleJobSlotsComponent),
        typeof(ShipGuestAccessComponent),
    };

    /// <summary>Entities with these components are never deleted by ship cleaning.</summary>
    private static readonly Type[] KeepOnShipCleanList =
    {
        typeof(MachineComponent),
        typeof(ShipRepairableComponent),
        typeof(ContrabandPermitItemComponent),
        typeof(ComputerComponent),
        typeof(PowerSupplierComponent),
        typeof(GasCanisterComponent),
        typeof(SafetyDepositStoredComponent),
        typeof(KeepOnShipSaveCleanupComponent)
    };

    private static readonly SerializationOptions DrydockSerializationOptions = SerializationOptions.Default with
    {
        MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
    };

    private static readonly ProtoId<TagPrototype> StructureTag = "Structure";

    /// <summary>Whether the drydock is on and writable. Every write path checks this first.</summary>
    private bool DrydockWritable => _cfg.GetCVar(TriadCCVars.DrydockEnabled) && !_cfg.GetCVar(TriadCCVars.DrydockReadOnly);

    /// <summary>The store tile cap, or 0 for none.</summary>
    public int MaxShipTiles => Math.Max(0, _cfg.GetCVar(TriadCCVars.DrydockMaxShipTiles));

    /// <summary>Whether a grid has more built tiles than the store cap allows.</summary>
    public bool ExceedsTileCap(EntityUid gridUid, out int tiles)
    {
        tiles = TryComp<MapGridComponent>(gridUid, out var map) ? _shipSize.GetBuiltTileCount((gridUid, map)) : 0;
        return MaxShipTiles > 0 && tiles > MaxShipTiles;
    }

    /// <summary>
    /// Stores a ship for its owner: freeze, prepare, serialize, validate, file, then despawn. The
    /// ship is only removed once its document is saved. A ship stored before keeps its id, so a new
    /// revision is filed instead of a duplicate. berthId null lets the store pick a berth;
    /// stationUid is where the ship goes back if the store fails; impound sends it to the impound
    /// lot; inline runs it all at once (round-end sweep); clean removes loose items first.
    /// </summary>
    public async Task<(DrydockStoreResult Result, Guid? ShipId)> TryStoreShip(
        EntityUid gridUid,
        Guid ownerUserId,
        int? roundId,
        int? berthId = null,
        EntityUid? stationUid = null,
        DrydockProgressCallback? onProgress = null,
        DrydockImpound? impound = null,
        bool inline = false,
        EntityUid? ownerUid = null,
        Entity<ShipyardConsoleComponent>? shipyardConsole = null,
        bool clean = false,
        bool ignoreTileCap = false)
    {
        if (!DrydockWritable)
            return (DrydockStoreResult.Disabled, null);

        if (impound == null && !ignoreTileCap && ExceedsTileCap(gridUid, out _))
            return (DrydockStoreResult.TooLarge, null);

        if (HasComp<DrydockInProgressComponent>(gridUid))
            return (DrydockStoreResult.InProgress, null);

        var homeXform = Transform(gridUid);
        if (homeXform.MapUid is { } currentMap && HasComp<DrydockStagingMapComponent>(currentMap))
            return (DrydockStoreResult.InProgress, null);

        EnsureComp<DrydockInProgressComponent>(gridUid);

        var ctx = new DrydockStoreContext
        {
            GridUid = gridUid,
            OwnerUserId = ownerUserId,
            ConsoleUid = shipyardConsole,
            Clean = clean,
            RoundId = roundId,
            BerthId = berthId,
            StationUid = stationUid ?? _station.GetOwningStation(gridUid) ?? EntityUid.Invalid,
            Impound = impound,
            Inline = inline,
            OwnerUid = ownerUid,
            HomeMap = homeXform.MapUid,
            HomePosition = _xform.GetWorldPosition(gridUid),
        };

        // Hoisted so the finally can retire the job and record its meter on every path, the rollback
        // lever included.
        DrydockPipelineJob<DrydockStoreContext, DrydockStoreOutcome>? job = null;

        try
        {
            // A budget of zero or less is the rollback lever on a pipeline whose deploy has no other
            // one: no job, no queue, no queue latency, and the whole store on this caller's own async
            // path, in the order it ran before slicing. It is also what the integration fixtures set,
            // because a sliced store outruns their tick pumps, and what the round-end sweep asks for
            // by name, because nobody is left to protect from a hitch.
            var budget = TickBudgetSeconds;
            if (budget <= 0 || inline)
            {
                var direct = await RunStorePipeline(ctx, new DrydockSyncSlice(DrydockPhases.Store, onProgress));
                return (direct.Result, direct.ShipId);
            }

            job = StartPipelineJob<DrydockStoreContext, DrydockStoreOutcome>(
                ctx, budget, onProgress, DrydockPhases.Store, RunStorePipeline);

            DrydockStoreOutcome? outcome;
            try
            {
                outcome = await job.AsTask;
            }
            catch (OperationCanceledException)
            {
                // A round restart or a shutdown
                return (DrydockStoreResult.Cancelled, null);
            }

            return outcome is null
                ? (DrydockStoreResult.SerializeFailed, null)
                : (outcome.Result, outcome.ShipId);
        }
        finally
        {
            EndPipelineJob(job);

            // Covers a job cancelled before its body ever ran
            if (!TerminatingOrDeleted(gridUid))
                RemCompDeferred<DrydockInProgressComponent>(gridUid);
        }
    }

    /// <summary>
    /// The store pipeline itself, run within the tick budget. Only await on the slice: any other
    /// await hangs the job in release. Every resume is followed by GuardStoreResume.
    /// </summary>
    internal async Task<DrydockStoreOutcome> RunStorePipeline(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var gridUid = ctx.GridUid;
        var ownerUid = ctx.OwnerUid;
        var timer = ctx.Timer;
        var jobId = JobIdOf(slice);

        var mobQuery = GetEntityQuery<MobStateComponent>();
        var xformQuery = GetEntityQuery<TransformComponent>();

        void MarkPhase(DrydockPhase phase) => timer.Mark(DrydockPhases.Mark(phase));

        try
        {
            await slice.Begin(DrydockPhase.Gate, 0);
            GuardStoreResume(ctx);

            var shipId = ResolveOrMintShipId(gridUid);
            ctx.ShipId = shipId;
            var sizeClass = _shipSize.GetSizeClass((gridUid, Comp<MapGridComponent>(gridUid))).ToString();

            // An impound needs no berth: the lot is not one, and requiring a free berth
            // would make the round-end sweep fail for exactly the owners whose garage is full.
            if (ctx.Impound == null)
            {
                var capacity = await slice.Await(
                    _store.CheckBerthForStore(shipId, ctx.OwnerUserId, sizeClass, ctx.BerthId, CharacterOf(ownerUid)));

                if (capacity != DrydockBerthResult.Success)
                    return new DrydockStoreOutcome(BerthRefusal(capacity), null);
            }

            if (TerminatingOrDeleted(gridUid))
                return new DrydockStoreOutcome(DrydockStoreResult.SerializeFailed, null);

            // Delete any hazards aboard
            if (ctx.Impound != null)
                PurgeHazardsAboard(gridUid);

            await PurgeStationAiEntitiesSliced(ctx, slice);

            if (HasHazardAboard(gridUid))
                return new DrydockStoreOutcome(DrydockStoreResult.HazardAboard, null);

            // First check for organics.
            // Impounds move the mobs to a station instead of denying the save request
            if (GateOrganics(ctx, gridUid, mobQuery, xformQuery))
                return new DrydockStoreOutcome(DrydockStoreResult.OrganicsAboard, null);

            MovePreservedToConsole(ctx);

            EnsureComp<DrydockIdentityComponent>(gridUid).ShipId = shipId;
            MarkPhase(DrydockPhase.Gate);

            var shipName = Comp<MetaDataComponent>(gridUid).EntityName;

            var vesselProto = TryComp<StationMemberComponent>(gridUid, out var stationMember)
                              && TryComp<ExtraShuttleInformationComponent>(stationMember.Station, out var vesselInfo)
                              && vesselInfo.Vessel is { } vessel
                ? vessel.Id
                : VesselIdOnGrid(gridUid);

            ctx.ReturnDockTag = PriorityDockTagFor(vesselProto);

            PlayDepartureEffect(gridUid);

            ctx.ReturnTarget = FindDockedPartnerGrid(gridUid);

            // Second organics check to really make sure nobody is on.
            // This is probably unneeded
            if (GateOrganics(ctx, gridUid, mobQuery, xformQuery))
                return new DrydockStoreOutcome(DrydockStoreResult.OrganicsAboard, null);

            ctx.Undocked = true;
            _docking.UndockDocks(gridUid);

            ctx.StagingMap = CreateStagingMap(jobId, DrydockStagingKind.Store, shipId, mapInit: true);
            await FreezeOntoStagingMap(gridUid, ctx.StagingMap.Value, slice);
            ctx.Frozen = true;
            GuardStoreResume(ctx);

            MarkPhase(DrydockPhase.Freeze);

            await PurgeAnomaliesSliced(ctx, slice);
            await PurgeSavingContrabandSliced(ctx, slice);

            var (cleanedItemsSaleRaw, purgedCount) = await PurgeItemsInCleaningProcess(ctx, slice);

            if (cleanedItemsSaleRaw > 0 && ctx.ConsoleUid is { } consoleEnt && ownerUid != null)
            {
                var taxRate = consoleEnt.Comp.CleanSaleTaxCoefficient;
                var cleanTax = (int)(cleanedItemsSaleRaw * taxRate);
                _shipyard.RouteDrydockTaxToAccount(cleanTax);

                var netSale = cleanedItemsSaleRaw - cleanTax;
                _bank.TryBankDeposit(ownerUid.Value, netSale);

                var popupText = Loc.GetString("shipyard-console-clean-sale-payment",
                    ("amount", cleanTax),
                    ("count", purgedCount),
                    ("tax", taxRate));
                _shipyard.ConsolePopup(ownerUid.Value, popupText);
            }

            MarkPhase(DrydockPhase.Purge);

            await slice.Begin(DrydockPhase.Appraise, 0);
            GuardStoreResume(ctx);

            var appraisal = _shipyard.AppraiseHull(gridUid);
            var tax = _shipyard.CalculateRetrieveTax(gridUid, true, out var taxList);

            if (ctx.ConsoleUid is { } console && tax > 0 && ownerUid != null)
                PrintTaxReportSlip(ownerUid.Value, console, shipName, tax, taxList);

            MarkPhase(DrydockPhase.Appraise);

            // Distribute each net's gas across its members by volume.
            await InjectPipeGasSidecarsSliced(ctx, slice);

            // Damage is read-only to the serializer, so a damaged ship would come back pristine.
            await InjectDamageSidecarsSliced(ctx, slice);

            // Capture appearance data.
            await _fidelity.CaptureAppearanceSliced(gridUid, ctx.InjectedAppearance, slice);
            GuardStoreResume(ctx);
            MarkPhase(DrydockPhase.Sidecars);

            await StripListedComponentsSliced(ctx, slice);

            ctx.DeedDetached = true;
            ctx.DeedHolder = _shipyard.DetachGridDeedHolder(gridUid);

            await DetachStoreMapsSliced(ctx, slice);
            GuardStoreResume(ctx);
            MarkPhase(DrydockPhase.Strip);

            ctx.Fidelity = new DrydockFidelityCapture();
            await _fidelity.CaptureAndStripSliced(gridUid, ctx.Fidelity, slice);
            GuardStoreResume(ctx);
            MarkPhase(DrydockPhase.Capture);

            await slice.Begin(DrydockPhase.Prepare, 0);
            GuardStoreResume(ctx);

            RemComp<FTLComponent>(gridUid);

            MarkPhase(DrydockPhase.Prepare);

            string yaml;

            if (_cfg.GetCVar(TriadCCVars.DrydockSlicedSerialize) && !ctx.Inline)
            {
                // Opens its own phase, because it knows the entity count and the bar wants it.
                var sliced = await SerializeGridSliced(ctx, slice, DrydockSerializationOptions);
                GuardStoreResume(ctx);

                if (sliced == null)
                    return new DrydockStoreOutcome(DrydockStoreResult.SerializeFailed, null);

                yaml = sliced;
            }
            else
            {
                await slice.Begin(DrydockPhase.Serialize, 0);
                GuardStoreResume(ctx);

                using var writer = new StringWriter();
                if (!_mapLoader.TrySaveGrid(gridUid, writer, DrydockSerializationOptions))
                    return new DrydockStoreOutcome(DrydockStoreResult.SerializeFailed, null);

                yaml = writer.ToString();
            }

            MarkPhase(DrydockPhase.Serialize);

            // The parse half of the reload can leave the main thread; the build half cannot, so this
            // is now two marks instead of one. See DetectRoundTripMismatch for why.
            await slice.Begin(DrydockPhase.Validate, 0);
            GuardStoreResume(ctx);

            var (mismatch, liveEntities) = await DetectRoundTripMismatch(ctx, slice, yaml);
            if (mismatch)
            {
                DrydockMetrics.ValidationMismatches.Inc();
                return new DrydockStoreOutcome(DrydockStoreResult.ValidationFailed, null);
            }

            MarkPhase(DrydockPhase.Validate);

            // Checksum the uncompressed document, so stored hashes survive a future change of
            // compression.
            await slice.Begin(DrydockPhase.Hash, 0);
            var hashed = await slice.Await(Task.Run(() =>
            {
                var bytes = Encoding.UTF8.GetBytes(yaml);
                return (Bytes: bytes, Checksum: SHA256.HashData(bytes));
            }));

            GuardStoreResume(ctx);
            MarkPhase(DrydockPhase.Hash);

            await slice.Begin(DrydockPhase.Drift, 0);
            var (fingerprint, engineFormat) = await slice.Await(Task.Run(() => ReadDriftMetadata(yaml)));
            GuardStoreResume(ctx);
            MarkPhase(DrydockPhase.Drift);

            yaml = null!;

            // Finish the drydock manifest
            var manifest = new DrydockManifest();
            await BuildManifestSliced(ctx, slice, manifest);
            GuardStoreResume(ctx);

            // Store the character index of the currently selected character
            // We hide ships that are owned by other characters
            var characterIndex = CharacterOf(ownerUid);

            var request = new DrydockRevisionRequest
            {
                ShipGuid = shipId,
                OwnerUserId = ctx.OwnerUserId,
                CharacterIndex = characterIndex,
                ShipName = shipName,
                VesselProto = vesselProto,
                SizeClass = sizeClass,
                BerthId = ctx.BerthId,
                Kind = DrydockRevisionKind.PlayerStore,
                ActorUserId = ctx.Impound != null ? ctx.Impound.ActorUserId : ctx.OwnerUserId,
                CreatedRoundId = ctx.RoundId,
                EngineFormatVer = engineFormat,
                ProtoFingerprint = fingerprint,
                CapturedKeyHash = ctx.Fidelity.ComputeCapturedKeyHash(),
                Checksum = hashed.Checksum,
                SizeBytes = hashed.Bytes.Length,
                AppraisedValue = appraisal,
                TaxValue = tax,
                Manifest = manifest.Serialize(),

                Impound = ctx.Impound,
                Evicted = ctx.Evicted,
            };

            MarkPhase(DrydockPhase.Manifest);

            await slice.Begin(DrydockPhase.Compress, 0);
            var payload = await slice.Await(Task.Run(() => CompressZstd(hashed.Bytes)));
            GuardStoreResume(ctx);
            MarkPhase(DrydockPhase.Compress);

            hashed = default;

            await slice.Begin(DrydockPhase.Commit, 0);
            GuardStoreResume(ctx);

            // Held in a local because the suspension inside slice.Await lands AFTER the transaction
            // commits: Job.WaitAsyncTask awaits the task and only then parks on a resume handle
            // (RobustToolbox Job.cs:92-107), which Job.Run cancels when the job is cancelled.
            // Reading the result off the task is what stops a round restart landing in that gap from
            // throwing out of a store whose revision is already durable.
            var fileTask = _store.FileRevision(request, payload, _cfg.GetCVar(TriadCCVars.DrydockKeepBlobs));

            DrydockFileResult filed;
            try
            {
                filed = await slice.Await(fileTask);
            }
            catch (OperationCanceledException) when (fileTask.IsCompletedSuccessfully)
            {
                filed = await fileTask;
            }

            MarkPhase(DrydockPhase.Commit);

            // The garage filled up between the capacity check and the commit, or this store lost
            // the last berth to another committing in the same instant. The transaction rolled back,
            // so nothing was filed, the ordinary staleness rules still apply, and the unwind below
            // thaws the ship and hands it back to the station.
            if (filed.Outcome != DrydockBerthResult.Success)
            {
                GuardStoreResume(ctx);
                return new DrydockStoreOutcome(BerthRefusal(filed.Outcome), null);
            }

            slice.Progress.BeginPhase(DrydockPhase.Despawn, 0);

            // A no-op when the grid died while the write was in flight, which is the point.
            QueueDel(gridUid);
            ctx.Committed = true;

            if (ctx.StagingMap is { } stagingMap && Exists(stagingMap))
                QueueDel(stagingMap);

            // Queue deletion.
            try
            {
                var marked = ctx.Impound != null
                    ? _store.MarkImpounded(shipId)
                    : _store.MarkStored(shipId);

                if (!await slice.Await(marked))
                    Log.Warning($"Drydock: {shipId} filed revision {filed.Revision} but its row did not move to {(ctx.Impound != null ? "impounded" : "stored")}; it may already be impounded.");
            }
            catch (OperationCanceledException)
            {
                Log.Warning($"Drydock: {shipId} filed revision {filed.Revision} and despawned, but the pipeline "
                            + "was cancelled before its row moved to stored. An admin restore recovers it.");
            }
            catch (Exception e)
            {
                Log.Error($"Drydock: {shipId} filed revision {filed.Revision} but marking it stored failed: {e.Message}. An admin restore recovers it.");
            }

            MarkPhase(DrydockPhase.Despawn);

            var (worstSliceMs, slices) = slice is IDrydockPipelineJob job
                ? (job.WorstSliceMs, job.Slices)
                : (0d, 0);

            Log.Info(timer.Format("store", shipId, liveEntities, worstSliceMs, slices));

            return new DrydockStoreOutcome(DrydockStoreResult.Success, shipId);
        }
        catch (DrydockAbortedException e)
        {
            Log.Warning($"Drydock: store of {ctx.ShipId} aborted: {e.Reason}.");

            return new DrydockStoreOutcome(
                e.GridGone ? DrydockStoreResult.SerializeFailed : DrydockStoreResult.Cancelled,
                null);
        }
        finally
        {
            if (!ctx.Committed)
                UnwindStore(ctx);

            slice.Progress.Finish();
        }
    }

    /// <summary>Log reasons for the two store aborts.</summary>
    private const string AbortGridGone = "the grid was deleted while the pipeline was parked";

    /// <inheritdoc cref="AbortGridGone"/>
    private const string AbortMapGone = "the staging map was deleted while the pipeline was parked";

    /// <summary>
    /// Checks after every resume that the grid and its map still exist. Throws
    /// DrydockAbortedException, which the pipeline turns into an outcome.
    /// </summary>
    private void GuardStoreResume(DrydockStoreContext ctx)
    {
        if (TerminatingOrDeleted(ctx.GridUid))
            throw new DrydockAbortedException(AbortGridGone, gridGone: true);

        if (ctx.StagingMap is { } map && TerminatingOrDeleted(map))
            throw new DrydockAbortedException(AbortMapGone);
    }

    /// <summary>Runs one slice step, then the resume check.</summary>
    private async Task StoreStep(DrydockStoreContext ctx, IDrydockSlice slice, int index)
    {
        await slice.Step(index);
        GuardStoreResume(ctx);
    }

    /// <summary>Shared loop for sliced store walks: open a phase, run the body per item, step.</summary>
    private async Task StoreSweep<T>(
        DrydockStoreContext ctx, IDrydockSlice slice, DrydockPhase phase, IReadOnlyList<T> items, Action<T> body)
    {
        await slice.Begin(phase, items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            body(items[i]);
            await StoreStep(ctx, slice, i);
        }
    }

    /// <summary>
    /// Id of the job driving this slice, or 0 for the synchronous path. Stamped on private maps so
    /// leftovers can be traced to their job.
    /// </summary>
    private static int JobIdOf(IDrydockSlice slice)
    {
        return slice is IDrydockPipelineJob job ? job.JobId : 0;
    }

    /// <summary>
    /// Undoes everything a failed store changed and puts the ship back at the station. Runs on
    /// every path that didn't commit. Synchronous and ignores cancellation so it always finishes,
    /// and tolerates things already being gone.
    /// </summary>
    private void UnwindStore(DrydockStoreContext ctx)
    {
        var gridUid = ctx.GridUid;

        if (!TerminatingOrDeleted(gridUid))
        {
            RemoveInjected<DrydockPipeGasComponent>(ctx.InjectedGas);
            RemoveInjected<DrydockDamageSidecarComponent>(ctx.InjectedDamage);
            RemoveInjected<DrydockAppearanceComponent>(ctx.InjectedAppearance);

            RestoreStrippedComponents(gridUid, ctx.Stripped);

            if (ctx.DeedDetached)
                _shipyard.ReattachGridDeedHolder(gridUid, ctx.DeedHolder);

            ReattachStoreMaps(ctx.StoreMaps);

            // Stripping station membership fired the station system's shutdown handler, which
            // removed this grid from its station's set. Restoring the component brings the
            // reference back but not the set entry, and that set is access-locked to the station
            // system, so the re-add has to go through it. Only after a strip actually happened:
            // the gates above the strip refuse through this same path, and re-booking a grid
            // that never left its station is not a no-op for the station's listeners.
            if (ctx.Stripped.Count > 0
                && TryComp<StationMemberComponent>(gridUid, out var restoredMember)
                && HasComp<StationDataComponent>(restoredMember.Station))
            {
                _station.AddGridToStation(restoredMember.Station, gridUid);
            }

            if (ctx.Fidelity != null)
                _fidelity.RestoreSnapshot(ctx.Fidelity);
        }

        if (ctx.StagingMap is not { } staging)
        {
            // Never frozen, so the ship is still where it was. It may still have been undocked, in
            // the one statement between the undock and the map: re-dock it rather than leaving a
            // ship the player thought was moored drifting alongside the station.
            if (ctx.Undocked && !TerminatingOrDeleted(gridUid))
                ReturnGridToStation(gridUid, ctx.ReturnTarget, ctx.StationUid, ctx.ReturnDockTag);

            return;
        }

        if (TerminatingOrDeleted(gridUid))
        {
            ScrapStagingMap(staging);
            return;
        }

        // The return leg. The dock places the ship on the station's own unpaused map, and that map
        // change thaws the whole subtree inside the engine's own recursive walk, so a successful
        // return needs no per-entity thaw of ours.
        if (ReturnGridToStation(gridUid, ctx.ReturnTarget, ctx.StationUid, ctx.ReturnDockTag))
        {
            ScrapStagingMap(staging);
            return;
        }

        // Nowhere to put it: the remembered docking partner and the station are both gone. The ship
        // stays frozen on its private map, re-kinded so the sweep leaves it alone and an admin can
        // still hand it back. Deleting it is the one thing this whole path exists to prevent, and a
        // budgeted thaw is not available to a synchronous unwind.
        if (TryComp<DrydockStagingMapComponent>(staging, out var stagingMap))
            stagingMap.Kind = DrydockStagingKind.Stranded;

        Log.Error($"Drydock: the unwind for ship {ctx.ShipId} found nowhere to return {ToPrettyString(gridUid)} to. "
                  + $"It is frozen on staging map {ToPrettyString(staging)}, restored and intact, awaiting an admin.");
    }

    /// <summary>Removes a sidecar component from every entity on the list that still exists.</summary>
    private void RemoveInjected<T>(List<EntityUid> injected) where T : IComponent
    {
        foreach (var uid in injected)
        {
            if (!TerminatingOrDeleted(uid))
                RemComp<T>(uid);
        }
    }

    /// <summary>Returns the ship's existing id, or makes a new one if it was never stored.</summary>
    private Guid ResolveOrMintShipId(EntityUid gridUid)
    {
        if (TryComp<DrydockIdentityComponent>(gridUid, out var identity) && identity.ShipId != Guid.Empty)
            return identity.ShipId;

        return Guid.NewGuid();
    }

    /// <summary>
    /// The character slot the player is playing, which owns the berths they can use. Null with no
    /// player.
    /// </summary>
    public int? CharacterOf(EntityUid? player)
    {
        return TryComp<ActorComponent>(player, out var actor) && _prefs.TryGetCachedPreferences(actor.PlayerSession.UserId, out var prefs)
            ? prefs.SelectedCharacterIndex
            : null;
    }

    private static DrydockStoreResult BerthRefusal(DrydockBerthResult outcome)
    {
        return outcome switch
        {
            DrydockBerthResult.BerthTooSmall => DrydockStoreResult.BerthTooSmall,
            DrydockBerthResult.BerthOccupied => DrydockStoreResult.BerthOccupied,
            _ => DrydockStoreResult.NoBerth,
        };
    }

    /// <summary>
    /// Loads the saved document onto an inert scratch map and compares it with the live ship: total
    /// entity count, then a count per prototype. Returns true on mismatch (abort), plus the live
    /// entity count. Parsing runs off-thread; building runs in one tick. Entities that aren't
    /// saved, like playing sounds, are skipped so they don't cause false mismatches.
    /// </summary>
    private async Task<(bool Mismatch, int LiveEntities)> DetectRoundTripMismatch(
        DrydockStoreContext ctx, IDrydockSlice slice, string yaml)
    {
        var gridUid = ctx.GridUid;

        // The parse alone, off-thread: no entity is touched until the data node comes back.
        var data = await slice.Await(Task.Run(() => ParseDocument(yaml)));
        GuardStoreResume(ctx);
        ctx.Timer.Mark("validate_parse");

        if (data == null
            || TryLoadOntoNewPausedMap(data, "drydock/validation", initializeMap: false) is not { } load)
        {
            Log.Warning($"Drydock store validation failed for {ToPrettyString(gridUid)}: the document just written would not reload.");
            return (true, 0);
        }

        var (mapUid, scratchGrid) = load;

        TagStagingMap(mapUid, JobIdOf(slice), DrydockStagingKind.Validation, ctx.ShipId);

        try
        {
            var live = CountChildPrototypes(gridUid);
            var scratch = CountChildPrototypes(scratchGrid);

            var liveCount = live.Values.Sum();
            var scratchCount = scratch.Values.Sum();
            if (liveCount != scratchCount)
            {
                Log.Warning($"Drydock store validation failed for {ToPrettyString(gridUid)}: entity count mismatch (live={liveCount}, scratch={scratchCount}).");
                return (true, liveCount);
            }

            if (!PrototypeCountsMatch(live, scratch, out var detail))
            {
                Log.Warning($"Drydock store validation failed for {ToPrettyString(gridUid)}: composition mismatch ({detail}).");
                return (true, liveCount);
            }

            return (false, liveCount);
        }
        finally
        {
            Del(mapUid);
        }
    }

    /// <summary>
    /// Loads a parsed grid onto a new paused map. Returns the map and grid, or null (with
    /// everything cleaned up) unless exactly one grid loaded. initializeMap is false for the
    /// validation load, true for a retrieve.
    /// </summary>
    private (EntityUid Map, EntityUid Grid)? TryLoadOntoNewPausedMap(MappingDataNode data, string source, bool initializeMap)
    {
        var mapUid = _maps.CreateMap(out var mapId, runMapInit: initializeMap);
        _maps.SetPaused(mapUid, true);

        var loadOptions = new MapLoadOptions
        {
            MergeMap = mapId,
            DeserializationOptions = new DeserializationOptions
            {
                InitializeMaps = initializeMap,
                PauseMaps = true,
            },
            ExpectedCategory = FileCategory.Grid,
        };

        var loaded = _mapLoader.TryLoadGeneric(data, source, out var result, loadOptions);

        if (loaded && result!.Grids.Count == 1)
            return (mapUid, result.Grids.Single().Owner);

        if (result != null)
        {
            foreach (var uid in result.Entities)
            {
                if (Exists(uid))
                    Del(uid);
            }
        }

        Del(mapUid);
        return null;
    }

    /// <summary>
    /// Parses YAML off the main thread. Returns null unless the stream holds exactly one document.
    /// </summary>
    private static MappingDataNode? ParseDocument(string yaml)
    {
        using var reader = new StringReader(yaml);
        var documents = DataNodeParser.ParseYamlStream(reader).ToArray();
        return documents.Length == 1 ? (MappingDataNode) documents[0].Root : null;
    }

    private Dictionary<string, int> CountChildPrototypes(EntityUid gridUid)
    {
        var counts = new Dictionary<string, int>();
        var enumerator = Transform(gridUid).ChildEnumerator;
        while (enumerator.MoveNext(out var child))
        {
            var meta = MetaData(child);

            // The serializer's own gate, mirrored: EntitySerializer.IsSerializable refuses any
            // entity whose prototype declares save: false, so such a child is live but will never
            // be in the document. Counting it refuses the store for content the store was never
            // going to write. A prototype-less entity is serializable and stays counted.
            if (meta.EntityPrototype?.MapSavable == false)
                continue;

            var protoId = meta.EntityPrototype?.ID ?? "<no-prototype>";
            counts.TryGetValue(protoId, out var count);
            counts[protoId] = count + 1;
        }

        return counts;
    }

    private static bool PrototypeCountsMatch(Dictionary<string, int> live, Dictionary<string, int> scratch, out string detail)
    {
        foreach (var (proto, liveCount) in live)
        {
            if (!scratch.TryGetValue(proto, out var scratchCount) || scratchCount != liveCount)
            {
                detail = $"prototype '{proto}': live={liveCount}, scratch={(scratch.TryGetValue(proto, out var sc) ? sc : 0)}";
                return false;
            }
        }

        foreach (var (proto, scratchCount) in scratch)
        {
            if (!live.ContainsKey(proto))
            {
                detail = $"prototype '{proto}': live=0, scratch={scratchCount}";
                return false;
            }
        }

        detail = string.Empty;
        return true;
    }

    /// <summary>
    /// Builds the record of what was aboard. Parents are stored as list indices since entity ids
    /// don't survive a reload. The entity list is fixed before slicing so indices stay correct.
    /// </summary>
    private async Task BuildManifestSliced(DrydockStoreContext ctx, IDrydockSlice slice, DrydockManifest manifest)
    {
        var capturedByEntity = ctx.Fidelity == null
            ? new Dictionary<EntityUid, List<string>>()
            : ctx.Fidelity.Snapshot
                .GroupBy(s => s.Uid)
                .ToDictionary(g => g.Key, g => g.Select(s => $"{s.Comp.GetType().Name}|{s.Member.Name}").ToList());

        var order = new List<(EntityUid Uid, int? Parent)>();
        var stack = new Stack<(EntityUid Uid, int? Parent)>();
        stack.Push((ctx.GridUid, null));

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            order.Add(node);
            var myIndex = order.Count - 1;

            var children = Transform(node.Uid).ChildEnumerator;
            while (children.MoveNext(out var child))
                stack.Push((child, myIndex));
        }

        await StoreSweep(ctx, slice, DrydockPhase.Manifest, order, node =>
        {
            var (uid, parent) = node;
            var entry = new DrydockManifestEntry { Parent = parent };

            // An entry is added for every position in the walk whether or not the entity survived to
            // be read, because the indices above are what the parent links mean.
            if (!TerminatingOrDeleted(uid))
            {
                entry.Proto = MetaData(uid).EntityPrototype?.ID ?? string.Empty;

                if (TryComp<DamageableComponent>(uid, out var damageable))
                    entry.Damage = (float) damageable.TotalDamage;

                if (TryComp<StackComponent>(uid, out var stackComp))
                    entry.Stack = stackComp.Count;

                if (capturedByEntity.TryGetValue(uid, out var keys))
                    entry.CapturedKeys = keys;
            }

            manifest.Entries.Add(entry);
        });
    }

    /// <summary>
    /// Copies each pipe network's gas onto its pipes so the air survives saving. Reads every
    /// network in one tick, since networks can rebuild between slices.
    /// </summary>
    private async Task InjectPipeGasSidecarsSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        // Nets are de-duplicated by node-group identity: a net has many member pipes and its gas
        // must be distributed exactly once. Members are (entity, node name, node), because a
        // two-port device sits in two nets and each node's share has to be filed under its own
        // name, or the last net written wins and the restore leaks it into the other.
        var nets = new Dictionary<object, List<(EntityUid Owner, string Name, PipeNode Pipe)>>();

        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (!TryComp<NodeContainerComponent>(uid, out var nodeContainer))
                continue;

            foreach (var (name, node) in nodeContainer.Nodes)
            {
                if (node is not PipeNode { NodeGroup: { } group } pipe)
                    continue;

                if (!nets.TryGetValue(group, out var members))
                    nets[group] = members = new List<(EntityUid, string, PipeNode)>();

                members.Add((uid, name, pipe));
            }
        }

        var shares = new List<(EntityUid Owner, string Name, Content.Shared.Atmos.GasMixture Share)>();

        foreach (var members in nets.Values)
        {
            var totalVolume = 0f;
            foreach (var (_, _, pipe) in members)
                totalVolume += pipe.Volume;

            if (totalVolume <= 0f)
                continue;

            var netAir = members[0].Pipe.Air;

            foreach (var (owner, name, pipe) in members)
            {
                var share = new Content.Shared.Atmos.GasMixture(netAir) { Volume = pipe.Volume };
                share.Multiply(pipe.Volume / totalVolume);
                shares.Add((owner, name, share));
            }
        }

        await StoreSweep(ctx, slice, DrydockPhase.Sidecars, shares, item =>
        {
            var (owner, name, share) = item;
            if (TerminatingOrDeleted(owner))
                return;

            // One ledger entry per owner, and it goes in before the component does. Asking
            // whether the sidecar was already there beats counting the shares afterwards: an
            // owner with two nodes gets two shares and must still be removed exactly once, and an
            // abort between the two writes must still find it on the ledger.
            if (!HasComp<DrydockPipeGasComponent>(owner))
                ctx.InjectedGas.Add(owner);

            EnsureComp<DrydockPipeGasComponent>(owner).Shares[name] = share;
        });
    }

    private async Task InjectDamageSidecarsSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var damaged = new List<(EntityUid Uid, Dictionary<string, FixedPoint2> Damage)>();

        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (!TryComp<DamageableComponent>(uid, out var damageable) || damageable.TotalDamage <= FixedPoint2.Zero)
                continue;

            damaged.Add((uid, new Dictionary<string, FixedPoint2>(damageable.Damage.DamageDict)));
        }

        await StoreSweep(ctx, slice, DrydockPhase.Sidecars, damaged, item =>
        {
            var (uid, damage) = item;
            if (TerminatingOrDeleted(uid))
                return;

            if (!HasComp<DrydockDamageSidecarComponent>(uid))
                ctx.InjectedDamage.Add(uid);

            EnsureComp<DrydockDamageSidecarComponent>(uid).DamageDict = damage;
        });
    }

    private void PrintTaxReportSlip(EntityUid ownerUid,
        Entity<ShipyardConsoleComponent> console,
        string shipName,
        int totalTax,
        Dictionary<DrydockTaxType, (int ItemAmount, int TotalTax)> taxList)
    {
        var consoleComp = console.Comp;
        var spawnedSlip = SpawnAtPosition(consoleComp.TaxReportPaper, console.Owner.ToCoordinates());
        var paperComp = Comp<PaperComponent>(spawnedSlip);

        var taxReportMsg = new FormattedMessage();

        var count = 0;
        var max = taxList.Count;
        foreach ((var type, var (amount, total)) in taxList)
        {
            count++;

            var typeLoc = Loc.GetString("tfa-paper-ship-tax-type-" + type.ToString());
            var typeText = $"{typeLoc} x{amount}:";

            var totalText = $"[color=darkred]+${total}[/color]";

            var taxListText = $"{typeText,-30} [color=darkred]{totalText}[/color]";
            taxReportMsg.AddMarkupPermissive(taxListText);

            if (count < max)
                taxReportMsg.PushNewline();
        }

        var subtext = Loc.GetString("tfa-paper-ship-tax-next-retrieve", ("total", totalTax), ("ship", shipName));

        var autoCallTime = _roundEndSystem.GetAutoCallTime();
        var sentTime = ServerDateSystem.ServerDate.ToString("MMMM dd, yyyy", CultureInfo.InvariantCulture);
        if (autoCallTime != null)
        {
            var roundEndTime = TimeSpan.FromSeconds(Math.Floor(autoCallTime.Value.TotalSeconds))
                                .Add(TimeSpan.FromMilliseconds(_ticker.RoundStartTimeSpan.Milliseconds));

            var futureTaxDate = ServerDateSystem.ServerDate.AddMinutes(roundEndTime.TotalMinutes);

            var dateString = futureTaxDate.ToString("MMMM dd, yyyy", CultureInfo.InvariantCulture) + " " + roundEndTime.ToString("hh\\:mm");
            subtext = Loc.GetString("tfa-paper-ship-tax-next-cycle", ("total", totalTax), ("ship", shipName), ("date", dateString));

            var cycleTime = _timing.CurTime.Subtract(_ticker.RoundStartTimeSpan).ToString("hh\\:mm");
            sentTime += $" {cycleTime}";
        }

        var taxReportLoc = Loc.GetString(
            consoleComp.TaxReportLoc,
            ("ship", shipName),
            ("time", sentTime),
            ("list", taxReportMsg.ToMarkup()),
            ("name", ownerUid),
            ("total", totalTax),
            ("subtext", subtext)
        );

        _paper.SetContent((spawnedSlip, paperComp), taxReportLoc);
        _audio.PlayPvs(consoleComp.TaxReportPrintSound, console.Owner);
    }

    /// <summary>Removes the listed components, keeping copies so a failed store can restore them.</summary>
    private Task StripListedComponentsSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        return StoreSweep(ctx, slice, DrydockPhase.Strip, StoreStripList, type =>
        {
            if (TerminatingOrDeleted(ctx.GridUid) || !TryComp(ctx.GridUid, type, out var comp))
                return;

            // The copy lands on the ledger before the live component is taken off, so an abort
            // between the two finds the component still on the grid and re-adds a duplicate of
            // it, which is a no-op, rather than finding it gone with no copy to put back.
            ctx.Stripped.Add(_serialization.CreateCopy(comp, notNullableOverride: true));
            RemComp(ctx.GridUid, comp);
        });
    }

    private void RestoreStrippedComponents(EntityUid gridUid, List<IComponent> stripped)
    {
        foreach (var comp in stripped)
        {
#pragma warning disable CS0618 // Owner is obsolete for external callers; this is the component-restore seam.
            comp.Owner = gridUid;
#pragma warning restore CS0618
            AddComp(gridUid, comp, true);
        }
    }

    /// <summary>
    /// Teleports preserve-on-sale items aboard (IDs, PDAs, cash, deposit boxes) onto the given shipyard console
    /// If this action was done by an admin or impound, the preserved items will be deleted.
    /// </summary>
    private void MovePreservedToConsole(DrydockStoreContext ctx)
    {
        if (ctx.ConsoleUid is not { } console || TerminatingOrDeleted(console))
            return;

        var moved = _shipyard.CleanGrid(ctx.GridUid, console.Owner, sale: false);
        if (moved == 0)
            return;

        Log.Info($"Drydock: {ctx.ShipId} store moved {moved} preserved entities to {ToPrettyString(console.Owner)}.");

        if (ctx.OwnerUid is { } ownerUid)
            _shipyard.ConsolePopup(ownerUid, Loc.GetString("shipyard-console-store-preserved-moved", ("count", moved)));
    }

    /// <summary>Deletes contraband aboard, contents included, unless it has a valid permit.</summary>
    private async Task PurgeSavingContrabandSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var doomed = new List<EntityUid>();

        EntityUid? permitHolderMind = null;

        if (ctx.OwnerUid is { } ownerUid)
        {
            if (HasComp<MindComponent>(ownerUid))
                permitHolderMind = ownerUid;
            else if (_mind.TryGetMind(ownerUid, out var operatorMind, out _))
                permitHolderMind = operatorMind;
        }

        // One walk for both rules. A permitted item is judged by its permit alone, whichever way
        // that goes; anything else that is marked goes.
        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (TryComp<ContrabandPermitItemComponent>(uid, out var permit))
            {
                if (!_contrabandPermit.PermitTravelsWith((uid, permit), permitHolderMind, ctx.OwnerUserId))
                    doomed.Add(uid);
            }
            else if (HasComp<SavingContrabandComponent>(uid))
            {
                doomed.Add(uid);
            }
        }

        var count = 0;
        await StoreSweep(ctx, slice, DrydockPhase.Purge, doomed, uid =>
        {
            // A container purged earlier in the list takes its contents with it.
            if (TerminatingOrDeleted(uid))
                return;

            Del(uid);
            count++;
        });

        if (count > 0)
            Log.Info($"Drydock: {ctx.ShipId} store purged {count} entities: saving contraband without a permit, or a permit that is not the holder's.");
    }

    /// <summary>
    /// Deletes items removed by ship cleaning and returns their total sale value and count.
    /// </summary>
    private async Task<(int SalePrice, int PurgedCount)> PurgeItemsInCleaningProcess(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        if (!ctx.Clean)
            return (0, 0);

        var toClear = new List<EntityUid>();

        var soldItemsPrice = 0;
        var purgedCount = 0;
        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (!ShouldCleanItem(uid) || ctx.GridUid == uid)
                continue;

            // Don't include contents because all items are enumerated
            soldItemsPrice += (int)_pricing.GetPrice(uid, false);
            toClear.Add(uid);
            purgedCount++;
        }

        await StoreSweep(ctx, slice, DrydockPhase.Purge, toClear, uid =>
        {
            if (TerminatingOrDeleted(uid))
                return;

            Del(uid);
        });

        return (soldItemsPrice, purgedCount);
    }

    private bool ShouldCleanItem(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid))
            return false;

        // Puddles will die
        if (HasComp<PuddleComponent>(uid))
            return true;

        var xform = Transform(uid);
        if (xform.Anchored)
            return false;

        foreach (var compType in KeepOnShipCleanList)
        {
            if (HasComp(uid, compType))
                return false;
        }

        var inContainer = _containers.IsEntityInContainer(uid);
        if (inContainer)
            return false;

        if (TryComp<PhysicsComponent>(uid, out var physics) && physics.BodyType == BodyType.Static)
            return false;

        if (_tag.HasTag(uid, StructureTag))
            return false;

        return true;
    }

    private async Task PurgeAnomaliesSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var anoms = new List<EntityUid>();

        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (!TryComp<AnomalyComponent>(uid, out var anomaly))
                continue;

            var targetPos = _xform.GetWorldPosition(uid);

            if (anomaly.CorePrototype != null)
            {
                var core = Spawn(anomaly.CorePrototype, uid.ToCoordinates());
                _xform.SetWorldPositionRotation(core, targetPos + _random.NextVector2Box() / 4, _random.NextAngle());
                _xform.AttachToGridOrMap(core);

                if (TryComp<AnomalyCoreComponent>(core, out var coreComp))
                    _anomalyCore.Decay(core, coreComp);
            }

            anoms.Add(uid);
        }

        await StoreSweep(ctx, slice, DrydockPhase.Purge, anoms, uid =>
        {
            if (TerminatingOrDeleted(uid))
                return;

            Del(uid);
        });
    }

    /// <summary>
    /// Clears the starting-map link on stores aboard (mostly PDA uplinks), keeping it so a failed
    /// store can restore it.
    /// </summary>
    private async Task DetachStoreMapsSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var found = new List<(EntityUid Store, EntityUid? Map)>();
        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (!TryComp<StoreComponent>(uid, out var store) || store.StartingMap == null)
                continue;

            found.Add((uid, store.StartingMap));
        }

        await StoreSweep(ctx, slice, DrydockPhase.Strip, found, item =>
        {
            var (uid, map) = item;

            // Ledger first, blank second, so an abort between them re-writes a value that is still
            // there rather than losing one that is already gone.
            if (TryComp<StoreComponent>(uid, out var store) && store.StartingMap != null)
            {
                ctx.StoreMaps.Add((uid, map));
                store.StartingMap = null;
            }
        });
    }

    private void ReattachStoreMaps(List<(EntityUid Store, EntityUid? Map)> detached)
    {
        foreach (var (uid, map) in detached)
        {
            if (TryComp<StoreComponent>(uid, out var store))
                store.StartingMap = map;
        }
    }

    /// <summary>
    /// Refuses the store if anyone is still aboard. Removes ghosts first; an impound also evicts
    /// occupants. Called three times because people can board between database awaits.
    /// </summary>
    private bool GateOrganics(
        DrydockStoreContext ctx,
        EntityUid gridUid,
        EntityQuery<MobStateComponent> mobQuery,
        EntityQuery<TransformComponent> xformQuery)
    {
        // Every store, not only an impound: a ghost never blocks, but one left aboard is deleted with
        // the grid. Asked at each gate for the same reason the organics are, since one can drift aboard.
        EvictGhostsAboard(ctx);

        if (ctx.Impound != null)
        {
            ctx.Evicted += EvictOrganicsAboard(ctx, mobQuery, xformQuery);
            return false;
        }

        return _shipyard.FoundOrganics(gridUid, mobQuery, xformQuery) is not null;
    }

    /// <summary>Whether an armed nuke, active countdown, singularity or anomaly is aboard.</summary>
    private bool HasHazardAboard(EntityUid gridUid) => CollectHazards(gridUid, new List<EntityUid>(), new List<EntityUid>());

    /// <summary>
    /// Finds hazards aboard: armed nukes, active countdowns, singularities and anomalies, including
    /// ones inside containers. Countdowns go to disarm, the rest to doomed. Returns whether any
    /// were found.
    /// </summary>
    private bool CollectHazards(EntityUid gridUid, List<EntityUid> doomed, List<EntityUid> disarm)
    {
        var nukes = AllEntityQuery<NukeComponent, TransformComponent>();
        while (nukes.MoveNext(out var uid, out var nuke, out var xform))
        {
            if (xform.GridUid == gridUid && nuke.Status == NukeStatus.ARMED)
                doomed.Add(uid);
        }

        var timers = AllEntityQuery<ActiveTimerTriggerComponent, TransformComponent>();
        while (timers.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid == gridUid)
                disarm.Add(uid);
        }

        var singularities = AllEntityQuery<SingularityComponent, TransformComponent>();
        while (singularities.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid == gridUid)
                doomed.Add(uid);
        }

        return doomed.Count > 0 || disarm.Count > 0;
    }

    /// <summary>
    /// Reads the document's format version and a hash of the prototype ids it uses, which is the
    /// drift key. Streams the YAML instead of building a tree, which was much slower. Must match
    /// the old tree-based result exactly, since it's compared across stores.
    /// </summary>
    internal static (byte[] Fingerprint, int FormatVersion) ReadDriftMetadata(string yaml)
    {
        var (ids, formatVer) = ReadDriftIds(yaml);
        return (DriftFingerprint(ids), formatVer);
    }

    /// <summary>
    /// The sorted prototype ids and format version, without hashing. Drift detection uses this to
    /// see which ids changed.
    /// </summary>
    internal static (SortedSet<string> Ids, int FormatVersion) ReadDriftIds(string yaml)
    {
        var formatVer = 0;
        var protos = new SortedSet<string>(StringComparer.Ordinal);

        var parser = new Parser(new StringReader(yaml));
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();

        if (!parser.TryConsume<MappingStart>(out _))
            return (protos, formatVer);

        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;

            switch (key)
            {
                case "meta":
                    formatVer = ReadFormat(parser);
                    break;
                case "entities":
                    ReadProtoGroups(parser, protos);
                    break;
                default:
                    parser.SkipThisAndNestedEvents();
                    break;
            }
        }

        return (protos, formatVer);
    }

    /// <summary>
    /// SHA-256 of the sorted ids joined with newlines. Stored and compared across stores, so don't
    /// change it.
    /// </summary>
    internal static byte[] DriftFingerprint(SortedSet<string> ids) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', ids)));

    /// <summary>Reads the format value from the meta section.</summary>
    private static int ReadFormat(IParser parser)
    {
        if (!parser.TryConsume<MappingStart>(out _))
        {
            // Not a mapping, so there is no format to find. The value still has to be consumed or
            // the caller reads this node's contents as its own keys.
            parser.SkipThisAndNestedEvents();
            return 0;
        }

        var formatVer = 0;

        while (!parser.TryConsume<MappingEnd>(out _))
        {
            if (parser.Consume<Scalar>().Value == "format" && parser.TryConsume<Scalar>(out var value))
                int.TryParse(value.Value, out formatVer);
            else
                parser.SkipThisAndNestedEvents();
        }

        return formatVer;
    }

    /// <summary>Collects each prototype group's id, skipping its instances.</summary>
    private static void ReadProtoGroups(IParser parser, SortedSet<string> protos)
    {
        if (!parser.TryConsume<SequenceStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return;
        }

        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            // A non-mapping entry is skipped rather than refused, matching the node-tree read, which
            // filtered the sequence to mappings.
            if (!parser.TryConsume<MappingStart>(out _))
            {
                parser.SkipThisAndNestedEvents();
                continue;
            }

            while (!parser.TryConsume<MappingEnd>(out _))
            {
                if (parser.Consume<Scalar>().Value == "proto"
                    && parser.TryConsume<Scalar>(out var proto))
                {
                    if (proto.Value.Length > 0)
                        protos.Add(proto.Value);
                }
                else
                {
                    parser.SkipThisAndNestedEvents();
                }
            }
        }
    }

    /// <summary>Compression for stored documents. Tests must use these functions, not copies.</summary>
    internal static byte[] CompressZstd(byte[] input)
    {
        using var output = new MemoryStream();
        using (var compress = new ZStdCompressStream(output, ownStream: false))
        {
            compress.Write(input);
        }

        return output.ToArray();
    }
}
