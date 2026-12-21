
using Robust.Shared.Configuration;

namespace Content.Shared._Triad.CCVar;

/// <summary>
/// Configuration variables for Triad features
/// </summary>
[CVarDefs]
public sealed class TriadCCVars
{
    // Triad: tamper protection
    /// <summary>
    /// Tamper check for legacy save imports. "off" skips it, "notify" allows every file and logs
    /// what it found, "enforce" refuses unsigned files without a permit, caps imports at the
    /// account budget and retires imported files. Unknown values act as "notify".
    /// </summary>
    public static readonly CVarDef<string> TamperMode =
        CVarDef.Create("triad.tamper_mode", "notify", CVar.SERVERONLY);

    // Triad: radiator overhaul
    /// <summary>
    /// Whether radiators pushed into the top thermal bucket (white-hot) slowly
    /// take structural damage until they rupture. Off by default: the glow ramp
    /// and the contact burn already telegraph an overloaded fin, so losing the
    /// hardware on top of that is punishment rather than feedback. Turn it on
    /// to force players to spread load across an array.
    /// </summary>
    public static readonly CVarDef<bool> RadiatorOverheatDamage =
        CVarDef.Create("triad.radiator_overheat_damage", false, CVar.SERVERONLY);

    public static readonly CVarDef<bool> UseNightVisionColor =
        CVarDef.Create("triad.use_night_vision_color", false, CVar.CLIENTONLY | CVar.ARCHIVE, "If a custom night vision color should be used instead of the default.");

    public static readonly CVarDef<string> NightVisionColor =
        CVarDef.Create("triad.night_vision_color", "#00FF00", CVar.CLIENTONLY | CVar.ARCHIVE, "The tint/phosphor color of night vision.");

    // Triad: atmos
    /// <summary>
    /// Whether atmos input devices (scrubbers, siphoning vents, passive vents, intakes) may pull gas
    /// out of a map's own atmosphere. Off by default, which limits them to the sector map and ships
    /// in FTL, so expedition planets can no longer be drained for free gas.
    /// </summary>
    public static readonly CVarDef<bool> AllowMapGasExtraction =
        CVarDef.Create("triad.atmos.allow_map_gas_extraction", false, CVar.SERVER | CVar.REPLICATED);

    // Triad: drydock
    /// <summary>Whether the drydock (ship saving) is enabled.</summary>
    public static readonly CVarDef<bool> DrydockEnabled =
        CVarDef.Create("triad.drydock.enabled", true, CVar.SERVERONLY);

    /// <summary>
    /// Read-only mode: retrieves still work, but stores, impounds, the round-end sweep, offer
    /// expiry and re-baking are paused. Use it when a build may be writing bad revisions.
    /// </summary>
    public static readonly CVarDef<bool> DrydockReadOnly =
        CVarDef.Create("triad.drydock.read_only", false, CVar.SERVERONLY);

    /// <summary>
    /// How many revisions keep their saved document. The current revision is always kept. 0 or less
    /// prunes nothing.
    /// </summary>
    public static readonly CVarDef<int> DrydockKeepBlobs =
        CVarDef.Create("triad.drydock.keep_blobs", 3, CVar.SERVERONLY);

    /// <summary>Share of the price returned when a berth is sold. Granted berths return nothing.</summary>
    public static readonly CVarDef<float> DrydockBerthRefund =
        CVarDef.Create("triad.drydock.berth_refund", 0.5f, CVar.SERVERONLY);

    /// <summary>
    /// How many berths one character can own. Shared berths and admin grants don't count. 0 or less
    /// means no limit. Per-class limits are set by maxPerCharacter on drydockBerthClass.
    /// </summary>
    public static readonly CVarDef<int> DrydockBerthLimit =
        CVarDef.Create("triad.drydock.berth_limit", 8, CVar.REPLICATED);

    /// <summary>
    /// The amount of saved ships a player can have out in space at once. 0 means unlimited.
    /// </summary>
    public static readonly CVarDef<int> DrydockMaximumShipsOut =
        CVarDef.Create("triad.drydock.max_ships_out", 2, CVar.REPLICATED);

    /// <summary>
    /// Seconds after a successful retrieve before the same account can retrieve again. 0 disables it.
    /// </summary>
    public static readonly CVarDef<int> DrydockRetrieveCooldownSeconds =
        CVarDef.Create("triad.drydock.retrieve_cooldown_seconds", 900, CVar.SERVERONLY);

    /// <summary>
    /// Most built tiles a ship can have and still be stored or imported. 0 means no limit.
    /// </summary>
    public static readonly CVarDef<int> DrydockMaxShipTiles =
        CVarDef.Create("triad.drydock.max_ship_tiles", 2400, CVar.SERVERONLY);

    /// <summary>Lets imports skip max_ship_tiles. Storing is still capped. This should only be used during legacy importing periods.</summary>
    public static readonly CVarDef<bool> DrydockIgnorePassMaxLimit =
        CVarDef.Create("triad.drydock.ignore_pass_max_limit", false, CVar.REPLICATED);

    /// <summary>How long a transfer offer lasts before it expires. Survives logouts and restarts.</summary>
    public static readonly CVarDef<int> DrydockTransferOfferSeconds =
        CVarDef.Create("triad.drydock.transfer_offer_seconds", 1800, CVar.SERVERONLY);

    /// <summary>Whether ships from the old shipyard save system can be imported.</summary>
    public static readonly CVarDef<bool> DrydockImportEnabled =
        CVarDef.Create("triad.drydock.import_enabled", false, CVar.SERVERONLY);

    /// <summary>
    /// How many legacy ships one account can ever import. Stops several copies of one save becoming
    /// several ships. Only real imports count.
    /// </summary>
    public static readonly CVarDef<int> DrydockImportBudget =
        CVarDef.Create("triad.drydock.import_budget", 1, CVar.SERVERONLY);

    /// <summary>
    /// Test servers only: lets one save be imported any number of times, ignoring the budget and
    /// the spent-file ledger. Never enable on a live server.
    /// </summary>
    public static readonly CVarDef<bool> DrydockImportUnlimited =
        CVarDef.Create("triad.drydock.import_unlimited", false, CVar.SERVERONLY);

    /// <summary>
    /// Main-thread milliseconds a store or retrieve may use per tick. Lower is easier on other
    /// players but slower for the captain. 0 or less turns slicing off and runs the whole job at
    /// once, which is the rollback and what tests use. A tick can still overrun by the longest
    /// engine call that can't be split.
    /// </summary>
    public static readonly CVarDef<int> DrydockTickBudgetMs =
        CVarDef.Create("triad.drydock.tick_budget_ms", 2, CVar.SERVERONLY);

    /// <summary>
    /// Entities a sliced loop processes between clock checks. Lower is safer, higher overshoots the
    /// budget more.
    /// </summary>
    public static readonly CVarDef<int> DrydockSliceStride =
        CVarDef.Create("triad.drydock.slice_stride", 32, CVar.SERVERONLY);

    /// <summary>
    /// Seconds a drydock job may go without progress before it's cancelled. Catches a stuck job in
    /// release builds. Raise it if a slow database trips it; 0 disables it.
    /// </summary>
    public static readonly CVarDef<int> DrydockSliceWatchdogSeconds =
        CVarDef.Create("triad.drydock.slice_watchdog_seconds", 120, CVar.SERVERONLY);

    /// <summary>
    /// Serialize stored ships one entity at a time within the tick budget instead of in one long
    /// engine call, which caused the store's tick spike. Off uses the engine call, the rollback if
    /// the two ever disagree.
    /// </summary>
    public static readonly CVarDef<bool> DrydockSlicedSerialize =
        CVarDef.Create("triad.drydock.sliced_serialize", false, CVar.SERVERONLY);

    /// <summary>
    /// With sliced serialize on, also run the engine serializer on the same ship and log any
    /// differences. Doubles store cost; test servers only.
    /// </summary>
    public static readonly CVarDef<bool> DrydockSerializeShadowCompare =
        CVarDef.Create("triad.drydock.serialize_shadow_compare", false, CVar.SERVERONLY);

    /// <summary>
    /// What a retrieve does with MapInitEvent: "off" skips it, "report" raises it and logs what it
    /// changed, "revert" raises it and undoes field changes and spawned entities. Legacy imports
    /// use it too, but "revert" keeps spawned entities there since old saves lack them.
    /// </summary>
    public static readonly CVarDef<string> DrydockMapInitRefire =
        CVarDef.Create("triad.drydock.mapinit_refire", "revert", CVar.SERVERONLY);

    /// <summary>
    /// Share of a ship's appraisal the round-end sweep charges to reclaim it, 0 to 1. Locked in at
    /// impound time; also the default in the admin impound dialog.
    /// </summary>
    public static readonly CVarDef<float> DrydockImpoundRoundEndFraction =
        CVarDef.Create("triad.drydock.impound_round_end_fraction", 0.5f, CVar.SERVERONLY);

    /// <summary>
    /// Seconds the round-end sweep may delay the restart while still saving ships. Ships not saved
    /// by then stay checked out with a timeline note. 0 delays nothing.
    /// </summary>
    public static readonly CVarDef<int> DrydockImpoundRestartCeilingSeconds =
        CVarDef.Create("triad.drydock.impound_restart_ceiling_seconds", 180, CVar.SERVERONLY);

    /// <summary>
    /// Whether the re-bake sweep runs: it applies migration mappings to every stored ship and files
    /// changed ones as new revisions. Runs once a minute after startup; the drydockrebake command
    /// starts one on demand.
    /// </summary>
    public static readonly CVarDef<bool> DrydockRebakeEnabled =
        CVarDef.Create("triad.drydock.rebake_enabled", true, CVar.SERVERONLY);

    /// <summary>Re-bake sweep speed in ships per minute. 0 or less runs nothing.</summary>
    public static readonly CVarDef<int> DrydockRebakeShipsPerMinute =
        CVarDef.Create("triad.drydock.rebake_ships_per_minute", 30, CVar.SERVERONLY);
    // End Triad
    // Triad: market data
    // The queue knobs mirror the admin log ones, which solve the same problem at production volume
    // on this server: adminlogs.queue_send_delay_seconds, queue_max, pre_round_queue_max and
    // drop_threshold. Defaults are deliberately identical so the two behave alike under load.

    /// <summary>
    /// Master switch. Off means nothing is recorded and no database work happens at all. On its own
    /// this does not create the tables; the migration does that whether or not this is set.
    /// </summary>
    public static readonly CVarDef<bool> MarketDataEnabled =
        CVarDef.Create("triad.market.enabled", false, CVar.SERVERONLY);

    /// <summary>
    /// Whether to record per-item line rows as well as transaction headers. Lines are the entire
    /// input to the price rollup, so turning this off leaves a Grafana-only feature with no in-game
    /// consumer. Separate from the master switch because line capture is the expensive half and
    /// wants to be disableable on its own if a sale on a full pallet ever costs real frame time.
    /// </summary>
    public static readonly CVarDef<bool> MarketDataLinesEnabled =
        CVarDef.Create("triad.market.lines_enabled", true, CVar.SERVERONLY);

    /// <summary>
    /// How long the writer waits between flushes.
    /// </summary>
    public static readonly CVarDef<float> MarketDataQueueSendDelay =
        CVarDef.Create("triad.market.queue_send_delay_seconds", 5f, CVar.SERVERONLY);

    /// <summary>
    /// Queue depth that forces a flush before the delay elapses.
    /// </summary>
    public static readonly CVarDef<int> MarketDataQueueMax =
        CVarDef.Create("triad.market.queue_max", 5000, CVar.SERVERONLY);

    /// <summary>
    /// Cap on the separate pre-round queue. Rows can be created before a round has an id, so they
    /// are held and stamped once it exists; character spawn sits exactly on that boundary.
    /// </summary>
    public static readonly CVarDef<int> MarketDataPreRoundQueueMax =
        CVarDef.Create("triad.market.pre_round_queue_max", 5000, CVar.SERVERONLY);

    /// <summary>
    /// Depth past which rows are dropped rather than queued. Dropping is the correct behaviour for
    /// telemetry: the tick must never stall for it. Drops are counted and logged, never silent.
    /// </summary>
    public static readonly CVarDef<int> MarketDataDropThreshold =
        CVarDef.Create("triad.market.drop_threshold", 20000, CVar.SERVERONLY);

    /// <summary>
    /// How long raw transactions, splits and lines are kept. The daily price rollup is permanent and
    /// unaffected. Zero or less disables the purge entirely and keeps everything.
    /// </summary>
    public static readonly CVarDef<int> MarketDataRetentionDays =
        CVarDef.Create("triad.market.retention_days", 90, CVar.SERVERONLY);

    /// <summary>
    /// Max limit of a person could have for safety boxes.
    /// </summary>
    public static readonly CVarDef<int> SafetyBoxLimit =
        CVarDef.Create("triad.safety_box_limit", 8, CVar.REPLICATED);

    /// <summary>
    /// Length of the round-end countdown in minutes when nothing else sets it. A comms console call
    /// still uses the alert level's time.
    /// </summary>
    public static readonly CVarDef<int> RoundEndCountdownMinutes =
        CVarDef.Create("triad.round_end.countdown_minutes", 10, CVar.SERVERONLY);

    /// <summary>
    /// When the lobby is on, start the round countdown even with nobody connected. False waits for
    /// the first player.
    /// </summary>
    public static readonly CVarDef<bool> LobbyStartWithoutPlayers =
        CVarDef.Create("triad.lobby.start_without_players", false, CVar.SERVERONLY);
}
