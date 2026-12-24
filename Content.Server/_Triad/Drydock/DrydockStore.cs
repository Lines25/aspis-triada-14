using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._Triad.Drydock;
using Content.Shared._Triad.ShipSize;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Robust.Shared.IoC;

namespace Content.Server._Triad.Drydock;

/// <summary>
/// All drydock database queries. Runs through RunTriadDbCommand so upstream database files stay
/// untouched.
/// </summary>
public sealed partial class DrydockStore
{
    [Dependency] private IServerDbManager _db = default!;

    /// <summary>Reads the sale price back out of a ShipSold audit reason.</summary>
    private static readonly Regex SoldForPattern = new(@"sold for (\d+)", RegexOptions.Compiled);

    /// <summary>The sale price from a ShipSold audit reason, or null if it has none.</summary>
    private static int? ParseSoldPrice(string? reason)
    {
        if (reason == null)
            return null;

        var match = SoldForPattern.Match(reason);
        return match.Success && int.TryParse(match.Groups[1].Value, out var price) ? price : null;
    }

    /// <summary>
    /// Adds one timeline row. Every audit insert goes through here. createdAt is required so it
    /// matches the state change in the same transaction.
    /// </summary>
    private static void AddAudit(
        ServerDbContext db,
        DrydockAuditAction action,
        DateTime createdAt,
        Guid? shipGuid = null,
        int? berthId = null,
        string? shipName = null,
        Guid? actorUserId = null,
        Guid? subjectUserId = null,
        int? revision = null,
        int? roundId = null,
        string? reason = null)
    {
        db.DrydockAudit.Add(new DrydockAudit
        {
            ShipGuid = shipGuid,
            BerthId = berthId,
            ShipName = shipName,
            Action = action,
            ActorUserId = actorUserId,
            SubjectUserId = subjectUserId,
            Revision = revision,
            RoundId = roundId,
            Reason = reason,
            CreatedAt = createdAt,
        });
    }

    /// <summary>Fewest documents pruning leaves per ship: the current one and one to fall back to.</summary>
    private const int MinimumKeptBlobs = 2;

    /// <summary>
    /// Deletes this ship's old documents, never revisions. Keeps the newest keepBlobs (at least
    /// two) plus any pinned ones; 0 or less prunes nothing. Locks the ship row first so a pin and a
    /// prune of the same ship can't race.
    /// </summary>
    private static async Task PruneBlobs(ServerDbContext db, Guid shipGuid, int keptRevision, int keepBlobs, CancellationToken token)
    {
        if (keepBlobs <= 0)
            return;

        await LockShipRow(db, shipGuid, token);

        var keep = Math.Max(keepBlobs, MinimumKeptBlobs);

        // The oldest already-saved document that stays: the (keep - 1)th newest below the one just
        // filed. Null when fewer than that exist, which is the floor refusing to prune at all.
        var oldestKept = await db.DrydockBlob.AsNoTracking()
            .Where(b => b.ShipGuid == shipGuid && b.Revision < keptRevision)
            .OrderByDescending(b => b.Revision)
            .Select(b => (int?) b.Revision)
            .Skip(keep - 2)
            .FirstOrDefaultAsync(token);

        if (oldestKept is not { } edge)
            return;

        await db.DrydockBlob
            .Where(b => b.ShipGuid == shipGuid
                && b.Revision < edge
                && !db.DrydockRevision.Any(r => r.ShipGuid == b.ShipGuid && r.Revision == b.Revision && r.Pinned))
            .ExecuteDeleteAsync(token);
    }

    /// <summary>
    /// Locks the ship row for the rest of the transaction without changing it. Returns 0 if the
    /// ship doesn't exist.
    /// </summary>
    private static Task<int> LockShipRow(ServerDbContext db, Guid shipGuid, CancellationToken token)
    {
        return db.DrydockShip
            .Where(s => s.ShipGuid == shipGuid)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentRevision, s => s.CurrentRevision), token);
    }

    /// <summary>
    /// Puts a ship back in a berth: state Stored, round cleared, old berth remembered. One
    /// conditional update; returns how many rows moved. Callers handle berth unique-index races
    /// themselves.
    /// </summary>
    private static Task<int> SeatFromState(
        ServerDbContext db,
        Expression<Func<DrydockShip, bool>> predicate,
        int? newBerthId,
        DateTime now,
        CancellationToken token)
    {
        return db.DrydockShip
            .Where(predicate)
            .ExecuteUpdateAsync(set => set
                .SetState(DrydockShipState.Stored, now)
                .ClearRound()
                .SetProperty(s => s.LastBerthId, s => s.BerthId)
                .SetProperty(s => s.BerthId, newBerthId), token);
    }

    /// <summary>
    /// Whether a store keeps the ship's current berth: it has one, no other was named, and it still
    /// fits.
    /// </summary>
    private static async Task<bool> KeepsHeldBerth(ServerDbContext db, int? heldBerthId, int? requestedBerth, string? hullClass, int? character, CancellationToken token)
    {
        if (heldBerthId is not { } held || (requestedBerth != null && requestedBerth != held))
            return false;

        var current = await db.DrydockBerth.AsNoTracking()
            .SingleOrDefaultAsync(b => b.BerthId == held, token);

        return current != null && UsableBy(current.CharacterIndex, character) && ShipSizeRules.Fits(hullClass, current.MaxSizeClass);
    }

    /// <summary>
    /// A character can use its own berths and shared ones. A ship with no character can use any of
    /// the owner's berths.
    /// </summary>
    private static bool UsableBy(int? berthCharacter, int? character)
    {
        return berthCharacter == null || character == null || berthCharacter == character;
    }

    private static IQueryable<DrydockBerth> UsableBerths(ServerDbContext db, Guid ownerUserId, int? character)
    {
        var owned = db.DrydockBerth.AsNoTracking().Where(b => b.OwnerUserId == ownerUserId);
        return character is { } c
            ? owned.Where(b => b.CharacterIndex == null || b.CharacterIndex == c)
            : owned;
    }

    /// <summary>
    /// Whether a character can take another berth of this class, checked inside the caller's
    /// transaction. Locks the owner's row so a double press can't pass twice. Null caps (admin) and
    /// shared berths always pass.
    /// </summary>
    private static async Task<DrydockBerthResult> CheckBerthLimits(
        ServerDbContext db,
        Guid ownerUserId,
        int? character,
        DrydockBerthCaps? caps,
        ShipSizeClass adding,
        ShipSizeClass? removing,
        int? ignoredBerth,
        CancellationToken token)
    {
        if (caps == null || character is not { } c)
            return DrydockBerthResult.Success;

        await db.Player
            .Where(p => p.UserId == ownerUserId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.LastSeenTime, p => p.LastSeenTime), token);

        var owned = await db.DrydockBerth.AsNoTracking()
            .Where(b => b.OwnerUserId == ownerUserId && b.CharacterIndex == c && b.BerthId != ignoredBerth)
            .Select(b => b.MaxSizeClass)
            .ToListAsync(token);

        return DrydockBerthLimits.Check(caps, owned, adding, removing) switch
        {
            DrydockBerthLimitHit.Total => DrydockBerthResult.BerthLimit,
            DrydockBerthLimitHit.Class => DrydockBerthResult.BerthClassLimit,
            _ => DrydockBerthResult.Success,
        };
    }

    /// <summary>
    /// Files a new revision, creating the ship row on its first store. Ship row, revision,
    /// document, pruning and audit all happen in one transaction. Two racing stores get the same
    /// revision number and the second fails on the primary key. Re-bakes use FileRebakeRevision
    /// instead.
    /// </summary>
    public Task<DrydockFileResult> FileRevision(DrydockRevisionRequest request, byte[] blob, int keepBlobs, CancellationToken ct = default)
    {
        if (request.Kind == DrydockRevisionKind.SystemRebake)
            throw new ArgumentException($"A re-bake is filed through {nameof(FileRebakeRevision)}, which checks the ship is still on its source revision.", nameof(request));

        return _db.RunTriadDbCommand(async (db, token) =>
        {
            // A store that picks a berth can lose it to another store committing in the same
            // instant, and the unique index on the ship's berth column is the arbiter. Each attempt
            // is its own transaction against a cleared tracker, the lost berth is excluded from the
            // next pick, and three attempts is more free berths than any real garage has. A ship
            // that kept the berth it already held never retries: a violation there is the revision
            // key, and that one has to stay loud.
            var excluded = new HashSet<int>();
            for (var attempt = 0; attempt < 3; attempt++)
            {
                int? picked = null;
                try
                {
                    return await FileRevisionOnce(db, request, blob, keepBlobs, excluded, id => picked = id, token);
                }
                catch (DbUpdateException e) when (picked is { } lost && IsBerthUniqueViolation(e))
                {
                    db.ChangeTracker.Clear();
                    excluded.Add(lost);
                }
            }

            return new DrydockFileResult(DrydockBerthResult.Conflict, 0, null);
        }, ct);
    }

    /// <summary>
    /// Whether a write failed only on the berth unique index, so retries don't hide unrelated
    /// errors.
    /// </summary>
    internal static bool IsBerthUniqueViolation(Exception e)
    {
        var cause = e is DbUpdateException update ? update.InnerException : e;
        return cause switch
        {
            Npgsql.PostgresException pg => pg.SqlState == "23505"
                && pg.ConstraintName is { } name
                && name.Contains("drydock_ship_berth_id", StringComparison.Ordinal),
            Microsoft.Data.Sqlite.SqliteException sq => sq.SqliteErrorCode == 19
                && sq.Message.Contains("UNIQUE", StringComparison.Ordinal)
                && sq.Message.Contains("drydock_ship.berth_id", StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>
    /// Makes a filed ship retrievable. Called only after the grid is gone, so a refused store never
    /// leaves a retrievable copy behind a live ship.
    /// </summary>
    public Task<bool> MarkStored(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State == DrydockShipState.CheckedOut)
                .ExecuteUpdateAsync(set => set
                    .SetState(DrydockShipState.Stored, now)
                    .ClearRound(), token);

            return moved > 0;
        }, ct);
    }

    /// <summary>
    /// Impounds a ship sitting in a berth: vacates the berth, writes the terms and the audit row in
    /// one transaction. Only works on a Stored ship. The fee comes from the current revision's
    /// appraisal. Returns the outcome and the fee.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, int Fee)> TryImpoundStored(
        Guid shipGuid,
        DrydockImpound impound,
        int? roundId,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, int)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var snapshot = await db.DrydockShip
                .AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.ShipName, s.OwnerUserId, s.CurrentRevision, s.BerthId, s.State })
                .SingleOrDefaultAsync(token);

            if (snapshot == null)
                return (DrydockBerthResult.NotFound, 0);

            if (snapshot.State != DrydockShipState.Stored)
                return (DrydockBerthResult.WrongState, 0);

            var appraisal = await db.DrydockRevision
                .AsNoTracking()
                .Where(r => r.ShipGuid == shipGuid && r.Revision == snapshot.CurrentRevision)
                .Select(r => r.AppraisedValue)
                .SingleOrDefaultAsync(token) ?? 0;

            var fee = impound.FeeAgainst(appraisal);
            var now = DateTime.UtcNow;

            // Optional fixed fee for admins
            if (impound.FixedFee is { } fixedFee)
                fee = fixedFee;

            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State == DrydockShipState.Stored)
                .ExecuteUpdateAsync(set => set
                    .SetState(DrydockShipState.Impounded, now)
                    .SetProperty(s => s.ImpoundFee, fee)
                    .SetProperty(s => s.ImpoundReason, impound.Reason)
                    .SetProperty(s => s.ImpoundRedeemable, impound.Redeemable)
                    .VacateBerth(), token);

            if (moved == 0)
                return (DrydockBerthResult.WrongState, 0);

            AddAudit(db, DrydockAuditAction.Impound, now,
                shipGuid: shipGuid,
                berthId: snapshot.BerthId,
                shipName: snapshot.ShipName,
                actorUserId: impound.ActorUserId,
                subjectUserId: snapshot.OwnerUserId,
                revision: snapshot.CurrentRevision,
                roundId: roundId,
                reason: impound.AuditReason(fee, appraisal, evicted: 0));

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return (DrydockBerthResult.Success, fee);
        }, ct);
    }

    /// <summary>
    /// Marks an impounded ship's row once its grid is gone. Moves from any state, since the ship
    /// was in the world.
    /// </summary>
    public Task<bool> MarkImpounded(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State != DrydockShipState.Impounded)
                .ExecuteUpdateAsync(set => set
                    .SetState(DrydockShipState.Impounded, now)
                    .ClearRound(), token);

            return moved > 0;
        }, ct);
    }

    /// <summary>Ships retrieved in the given round and never stored again, for the round-end sweep.</summary>
    public Task<List<DrydockShip>> GetShipsCheckedOutInRound(int roundId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockShip
            .AsNoTracking()
            .Where(s => s.State == DrydockShipState.CheckedOut && s.CheckedOutRoundId == roundId)
            .OrderBy(s => s.ShipName)
            .ToListAsync(token), ct);
    }

    /// <summary>
    /// Marks a ship that couldn't make it home as Destroyed and frees its berth. Only moves from
    /// CheckedOut. Revisions are kept so an admin can restore it.
    /// </summary>
    public Task<bool> MarkDestroyed(Guid shipGuid, int? roundId, string reason, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var snapshot = await db.DrydockShip
                .AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.ShipName, s.OwnerUserId, s.CurrentRevision, s.BerthId })
                .SingleOrDefaultAsync(token);

            if (snapshot == null)
                return false;

            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State == DrydockShipState.CheckedOut)
                .ExecuteUpdateAsync(set => set
                    .SetState(DrydockShipState.Destroyed, now)
                    .ClearRound()
                    .VacateBerth(), token);

            if (moved == 0)
                return false;

            AddAudit(db, DrydockAuditAction.ShipDestroyed, now,
                shipGuid: shipGuid,
                berthId: snapshot.BerthId,
                shipName: snapshot.ShipName,
                subjectUserId: snapshot.OwnerUserId,
                revision: snapshot.CurrentRevision,
                roundId: roundId,
                reason: reason);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return true;
        }, ct);
    }

    /// <summary>
    /// Admin: releases an impound into a berth for free: the named one, else the last berth if free
    /// and it fits, else the smallest that fits. The impound terms stay on the row.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, int? BerthId)> TryReleaseImpound(
        Guid shipGuid,
        int? berthId,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, int?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.CharacterIndex, s.State, s.SizeClass, s.LastBerthId, s.ShipName, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null)
                return (DrydockBerthResult.NotFound, null);

            if (ship.State != DrydockShipState.Impounded)
                return (DrydockBerthResult.WrongState, null);

            var (seated, pick) = await ResolveBerth(db, shipGuid, ship.OwnerUserId, ship.CharacterIndex, ship.SizeClass, berthId, ship.LastBerthId, token);
            if (seated != DrydockBerthResult.Success)
                return (seated, null);

            // One conditional update on the state the row was read in; the unique index on the
            // berth column is the arbiter when the pick loses a race to another seating.
            var now = DateTime.UtcNow;
            int moved;
            try
            {
                moved = await SeatFromState(db, s => s.ShipGuid == shipGuid && s.State == DrydockShipState.Impounded, pick, now, token);
            }
            catch (Exception e) when (IsBerthUniqueViolation(e))
            {
                return (DrydockBerthResult.BerthOccupied, null);
            }

            if (moved == 0)
                return (DrydockBerthResult.WrongState, null);

            AddAudit(db, DrydockAuditAction.ImpoundReleased, now,
                shipGuid: shipGuid,
                berthId: pick,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: reason);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return (DrydockBerthResult.Success, pick);
        }, ct);
    }

    /// <summary>
    /// The owner pays and takes an impounded ship back into a berth. Refused with Conflict if the
    /// fee changed since it was read; the console refunds on any refusal. Locked impounds are
    /// refused.
    /// </summary>
    public Task<DrydockBerthResult> TryRedeemImpound(
        Guid shipGuid,
        Guid ownerUserId,
        int berthId,
        int paidFee,
        int? roundId,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.CharacterIndex, s.State, s.SizeClass, s.ShipName, s.CurrentRevision, s.ImpoundFee, s.ImpoundRedeemable })
                .SingleOrDefaultAsync(token);

            if (ship == null || ship.OwnerUserId != ownerUserId)
                return DrydockBerthResult.NotFound;

            if (ship.State != DrydockShipState.Impounded || !ship.ImpoundRedeemable)
                return DrydockBerthResult.WrongState;

            if (ship.ImpoundFee != paidFee)
                return DrydockBerthResult.Conflict;

            var (fit, _) = await ResolveBerth(db, shipGuid, ownerUserId, ship.CharacterIndex, ship.SizeClass, berthId, null, token);
            if (fit != DrydockBerthResult.Success)
                return fit;

            var now = DateTime.UtcNow;
            int moved;
            try
            {
                moved = await SeatFromState(db,
                    s => s.ShipGuid == shipGuid
                        && s.State == DrydockShipState.Impounded
                        && s.OwnerUserId == ownerUserId
                        && s.ImpoundRedeemable
                        && s.ImpoundFee == paidFee,
                    berthId, now, token);
            }
            catch (Exception e) when (IsBerthUniqueViolation(e))
            {
                return DrydockBerthResult.BerthOccupied;
            }

            if (moved == 0)
                return DrydockBerthResult.WrongState;

            AddAudit(db, DrydockAuditAction.ImpoundRedeemed, now,
                shipGuid: shipGuid,
                berthId: berthId,
                shipName: ship.ShipName,
                actorUserId: ownerUserId,
                subjectUserId: ownerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: paidFee > 0 ? $"paid {paidFee}" : "no fee");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return DrydockBerthResult.Success;
        }, ct);
    }

    /// <summary>
    /// The owner gives up an impounded ship for nothing. Locked impounds are refused. Revisions are
    /// kept so an admin can undo it.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, string? ShipName)> TryAbandonShip(
        Guid shipGuid,
        Guid ownerUserId,
        int? roundId,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, string?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.ShipName, s.CurrentRevision, s.ImpoundFee, s.ImpoundRedeemable })
                .SingleOrDefaultAsync(token);

            if (ship == null || ship.OwnerUserId != ownerUserId)
                return (DrydockBerthResult.NotFound, null);

            if (ship.State != DrydockShipState.Impounded || !ship.ImpoundRedeemable)
                return (DrydockBerthResult.WrongState, null);

            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid
                    && s.State == DrydockShipState.Impounded
                    && s.OwnerUserId == ownerUserId
                    && s.ImpoundRedeemable)
                .ExecuteUpdateAsync(set => set
                    .SetState(DrydockShipState.Abandoned, now)
                    .ClearRound(), token);

            if (moved == 0)
                return (DrydockBerthResult.WrongState, null);

            AddAudit(db, DrydockAuditAction.ShipAbandoned, now,
                shipGuid: shipGuid,
                shipName: ship.ShipName,
                actorUserId: ownerUserId,
                subjectUserId: ownerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: ship.ImpoundFee > 0 ? $"gave up rather than pay {ship.ImpoundFee}" : "gave up");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return (DrydockBerthResult.Success, ship.ShipName);
        }, ct);
    }

    private static async Task<DrydockFileResult> FileRevisionOnce(
        ServerDbContext db,
        DrydockRevisionRequest request,
        byte[] blob,
        int keepBlobs,
        HashSet<int> excludedBerths,
        Action<int> berthPicked,
        CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);

        var now = DateTime.UtcNow;

        var ship = await db.DrydockShip
            .SingleOrDefaultAsync(s => s.ShipGuid == request.ShipGuid, token);

        if (ship == null)
        {
            // A new hull is out in the world at the moment it is first filed. It becomes stored
            // below only if the caller says so, or by MarkStored once the grid is gone.
            ship = new DrydockShip
            {
                ShipGuid = request.ShipGuid,
                OwnerUserId = request.OwnerUserId,
                CharacterIndex = request.CharacterIndex,
                State = DrydockShipState.CheckedOut,
                StateChangedAt = now,
                CheckedOutRoundId = request.CreatedRoundId,
                CreatedAt = now,
            };
            db.DrydockShip.Add(ship);
        }

        // Display cache, refreshed on every store. Ownership is NOT refreshed here: a transfer
        // is its own operation with its own audit row, and a store must never quietly move a
        // ship to whoever happened to be flying it.
        ship.ShipName = request.ShipName;
        ship.VesselProto = request.VesselProto;
        ship.SizeClass = request.SizeClass;
        ship.UpdatedAt = now;

        // A player store or an import needs somewhere to put the hull. Refusing here rolls the whole
        // transaction back: nothing is filed for a ship with nowhere to go. (A re-bake never reaches
        // this method; FileRevision refuses the kind before it opens a transaction.)
        //
        // An impound is the third case: it has somewhere to go that is not a berth, so it vacates
        // instead of seating. LastBerthId keeps where the hull came from, which is what a release
        // offers as its default and what makes the redemption gate mean something, since a hull
        // still holding its own berth would satisfy "find a free berth" for nothing.
        int? impoundVacated = null;
        if (request.Impound is { } impound)
        {
            if (ship.BerthId is { } vacated)
            {
                ship.LastBerthId = vacated;
                impoundVacated = vacated;
            }

            ship.BerthId = null;
            ship.ImpoundFee = impound.FeeAgainst(request.AppraisedValue ?? 0);
            ship.ImpoundReason = impound.Reason;
            ship.ImpoundRedeemable = impound.Redeemable;
        }
        else if (request.Kind is DrydockRevisionKind.PlayerStore or DrydockRevisionKind.LegacyImport)
        {
            var seated = await SeatShip(db, ship, request.SizeClass, request.BerthId, excludedBerths, berthPicked, token);
            if (seated != DrydockBerthResult.Success)
                return new DrydockFileResult(seated, 0, null);
        }

        var revision = ship.CurrentRevision + 1;

        db.DrydockRevision.Add(new DrydockRevision
        {
            ShipGuid = request.ShipGuid,
            Revision = revision,
            Kind = request.Kind,
            ActorUserId = request.ActorUserId,
            CreatedRoundId = request.CreatedRoundId,
            CreatedAt = now,
            EngineFormatVer = request.EngineFormatVer,
            DrydockFormatVer = request.DrydockFormatVer,
            ProtoFingerprint = request.ProtoFingerprint,
            CapturedKeyHash = request.CapturedKeyHash,
            Checksum = request.Checksum,
            SizeBytes = request.SizeBytes,
            AppraisedValue = request.AppraisedValue,
            TaxValue = request.TaxValue,
            BlueprintValue = request.BlueprintValue,
            Manifest = request.Manifest,
        });

        db.DrydockBlob.Add(new DrydockBlob
        {
            ShipGuid = request.ShipGuid,
            Revision = revision,
            Blob = blob,
        });

        ship.CurrentRevision = revision;

        // An import has no live grid, so it is stored the moment it is filed. A player store is
        // marked stored by the pipeline after the grid is gone, unless the caller asks for it
        // here. Any other kind leaves the state alone.
        if (request.Kind == DrydockRevisionKind.LegacyImport
            || (request.Kind == DrydockRevisionKind.PlayerStore && request.MarkStored))
        {
            ship.State = DrydockShipState.Stored;
            ship.StateChangedAt = now;
            ship.CheckedOutRoundId = null;
        }

        // Prune blobs, never revisions. The revision we just filed is the one a retrieve reads, so
        // it survives whatever keepBlobs says; PruneBlobs carries the floor and the pin exclusion.
        await PruneBlobs(db, request.ShipGuid, revision, keepBlobs, token);

        // An impound's row says which berth was vacated, who took the hull and from whom, and what
        // it cost; a store's says where the hull was seated and who put it there.
        AddAudit(db,
            request.Impound != null
                ? DrydockAuditAction.Impound
                : DrydockAuditAction.Store,
            now,
            shipGuid: request.ShipGuid,
            berthId: request.Impound != null ? impoundVacated : ship.BerthId,
            shipName: request.ShipName,
            actorUserId: request.ActorUserId,
            subjectUserId: request.Impound != null ? ship.OwnerUserId : null,
            revision: revision,
            roundId: request.CreatedRoundId,
            reason: request.Impound?.AuditReason(ship.ImpoundFee, request.AppraisedValue ?? 0, request.Evicted));

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);

        return new DrydockFileResult(DrydockBerthResult.Success, revision, ship.BerthId);
    }

    /// <summary>
    /// Seats a ship during a store: keeps its current berth if it fits, else the named berth, else
    /// picks one. The unique index stops two ships taking the same berth.
    /// </summary>
    private static async Task<DrydockBerthResult> SeatShip(
        ServerDbContext db,
        DrydockShip ship,
        string? hullClass,
        int? requestedBerth,
        HashSet<int> excludedBerths,
        Action<int> berthPicked,
        CancellationToken token)
    {
        if (await KeepsHeldBerth(db, ship.BerthId, requestedBerth, hullClass, ship.CharacterIndex, token))
            return DrydockBerthResult.Success;

        var (outcome, pick) = await ResolveBerth(db, ship.ShipGuid, ship.OwnerUserId, ship.CharacterIndex, hullClass, requestedBerth, ship.LastBerthId, token, excludedBerths);
        if (outcome != DrydockBerthResult.Success)
            return outcome;

        ship.LastBerthId = ship.BerthId;
        ship.BerthId = pick;
        berthPicked(pick!.Value);
        return DrydockBerthResult.Success;
    }

    /// <summary>
    /// The berth a ship would be seated in: the named one after checks (owned, big enough, empty,
    /// usable by the character), else a pick.
    /// </summary>
    private static async Task<(DrydockBerthResult Outcome, int? BerthId)> ResolveBerth(
        ServerDbContext db,
        Guid shipGuid,
        Guid ownerUserId,
        int? character,
        string? hullClass,
        int? requestedBerth,
        int? preferredBerth,
        CancellationToken token,
        IReadOnlySet<int>? excludedBerths = null)
    {
        if (requestedBerth is not { } wanted)
            return await PickFreeBerth(db, ownerUserId, character, hullClass, preferredBerth, token, excludedBerths);

        var named = await db.DrydockBerth.AsNoTracking()
            .SingleOrDefaultAsync(b => b.BerthId == wanted && b.OwnerUserId == ownerUserId, token);

        if (named == null || !UsableBy(named.CharacterIndex, character))
            return (DrydockBerthResult.NotFound, null);

        if (!ShipSizeRules.Fits(hullClass, named.MaxSizeClass))
            return (DrydockBerthResult.BerthTooSmall, null);

        if (await db.DrydockShip.AnyAsync(s => s.BerthId == wanted && s.ShipGuid != shipGuid, token))
            return (DrydockBerthResult.BerthOccupied, null);

        return (DrydockBerthResult.Success, wanted);
    }

    /// <summary>
    /// Picks a free berth for the ship: its last berth first, then the smallest that fits. Only the
    /// character's own and shared berths count. excludedBerths are earlier picks lost to a race.
    /// </summary>
    private static async Task<(DrydockBerthResult Outcome, int? BerthId)> PickFreeBerth(
        ServerDbContext db,
        Guid ownerUserId,
        int? character,
        string? hullClass,
        int? preferredBerth,
        CancellationToken token,
        IReadOnlySet<int>? excludedBerths = null)
    {
        // A hull class that does not parse is a taxonomy the berths cannot answer for. Fail closed.
        if (!ShipSizeRules.TryParseClass(hullClass, out var hull))
            return (DrydockBerthResult.BerthTooSmall, null);

        var free = await UsableBerths(db, ownerUserId, character)
            .Where(b => !db.DrydockShip.Any(s => s.BerthId == b.BerthId))
            .ToListAsync(token);

        if (excludedBerths != null)
            free.RemoveAll(b => excludedBerths.Contains(b.BerthId));

        if (free.Count == 0)
            return (DrydockBerthResult.NoBerth, null);

        var fitting = free
            .Where(b => ShipSizeRules.TryParseClass(b.MaxSizeClass, out var max) && hull <= max)
            .ToList();

        if (fitting.Count == 0)
            return (DrydockBerthResult.BerthTooSmall, null);

        var pick = fitting.FirstOrDefault(b => b.BerthId == preferredBerth)
            ?? ShipSizeRules.OrderByFitPreference(fitting, b => b.MaxSizeClass, b => b.BerthId).First();

        return (DrydockBerthResult.Success, pick.BerthId);
    }

    /// <summary>
    /// Empties the ship's berth, as the last step of a successful retrieve. Remembers the berth for
    /// the next store.
    /// </summary>
    public Task VacateBerth(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.BerthId != null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.LastBerthId, s => s.BerthId)
                    .SetProperty(s => s.BerthId, (int?)null)
                    .SetProperty(s => s.UpdatedAt, DateTime.UtcNow), token);
        }, ct);
    }

    /// <summary>
    /// Whether a store has a berth to go to, checked before the pipeline starts. The filing checks
    /// again.
    /// </summary>
    public Task<DrydockBerthResult> CheckBerthForStore(Guid shipGuid, Guid ownerUserId, string hullClass, int? requestedBerth = null, int? characterIndex = null, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.CharacterIndex, s.BerthId, s.LastBerthId })
                .SingleOrDefaultAsync(token);

            // The row's owner, not the caller's: a store never moves a ship between garages.
            var owner = ship?.OwnerUserId ?? ownerUserId;

            // Likewise the row's character; a first store files under the storing character.
            var character = ship != null ? ship.CharacterIndex : characterIndex;

            if (await KeepsHeldBerth(db, ship?.BerthId, requestedBerth, hullClass, character, token))
                return DrydockBerthResult.Success;

            // The same checks the filing transaction makes for a named or a picked berth, so the
            // player hears "too small" or "occupied" before anything aboard is touched.
            var (outcome, _) = await ResolveBerth(db, shipGuid, owner, character, hullClass, requestedBerth, ship?.LastBerthId, token);
            return outcome;
        }, ct);
    }

    /// <summary>
    /// The ship's current revision and document, or null if unknown or pruned. Null for a live ship
    /// should never happen.
    /// </summary>
    public Task<DrydockLoad?> LoadCurrent(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<DrydockLoad?>((db, token) => LoadJoined(db, shipGuid, null, token), ct);
    }

    /// <summary>One revision and its document, for the retrieve fallback. Null once pruned.</summary>
    public Task<DrydockLoad?> LoadRevision(Guid shipGuid, int revision, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<DrydockLoad?>((db, token) => LoadJoined(db, shipGuid, revision, token), ct);
    }

    /// <summary>Loads the ship, a revision (current if null) and its document in one query.</summary>
    private static Task<DrydockLoad?> LoadJoined(ServerDbContext db, Guid shipGuid, int? revision, CancellationToken token)
    {
        return db.DrydockShip.AsNoTracking()
            .Where(s => s.ShipGuid == shipGuid)
            .Join(db.DrydockRevision.AsNoTracking(),
                s => new { s.ShipGuid, Revision = revision ?? s.CurrentRevision },
                r => new { r.ShipGuid, r.Revision },
                (s, r) => new { Ship = s, Revision = r })
            .Join(db.DrydockBlob.AsNoTracking(),
                sr => new { sr.Revision.ShipGuid, sr.Revision.Revision },
                b => new { b.ShipGuid, b.Revision },
                (sr, b) => new DrydockLoad(sr.Ship, sr.Revision, b.Blob))
            .SingleOrDefaultAsync(token);
    }

    /// <summary>The ship row alone, for ownership and state checks without loading the document.</summary>
    public Task<DrydockShip?> GetShipHeader(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockShip
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.ShipGuid == shipGuid, token), ct);
    }

    /// <summary>An owner's ships, without documents.</summary>
    public Task<List<DrydockShip>> GetShipsByOwner(Guid ownerUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockShip
            .AsNoTracking()
            .Where(s => s.OwnerUserId == ownerUserId)
            .OrderBy(s => s.ShipName)
            .ToListAsync(token), ct);
    }

    /// <summary>
    /// Changes a ship's state with one conditional update and logs it. Doing it in one statement
    /// stops two retrieves from both succeeding. expected is the state it must be in, or null for
    /// admin actions. False if nothing moved.
    /// </summary>
    public Task<bool> TrySetState(
        Guid shipGuid,
        DrydockShipState? expected,
        DrydockShipState state,
        DrydockAuditAction action,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var snapshot = await db.DrydockShip
                .AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.ShipName, s.CurrentRevision, s.BerthId })
                .SingleOrDefaultAsync(token);

            if (snapshot == null)
                return false;

            var now = DateTime.UtcNow;

            // Only a checkout records a round. Every other state clears it, so "checked out in round
            // N and never came back" stays answerable from the row rather than by reading the
            // timeline. An impound clears it too: the hull is always saved before the row can say
            // impounded, so there is no impounded-while-flying for the round to be evidence of.
            var checkedOutRound = state == DrydockShipState.CheckedOut ? roundId : null;

            var query = db.DrydockShip.Where(s => s.ShipGuid == shipGuid && s.State != state);
            if (expected is { } required)
                query = query.Where(s => s.State == required);

            var moved = await query.ExecuteUpdateAsync(setters => setters
                .SetState(state, now)
                .SetProperty(s => s.CheckedOutRoundId, checkedOutRound), token);

            if (moved == 0)
                return false;

            AddAudit(db, action, now,
                shipGuid: shipGuid,
                berthId: snapshot.BerthId,
                shipName: snapshot.ShipName,
                actorUserId: actorUserId,
                revision: snapshot.CurrentRevision,
                roundId: roundId,
                reason: reason);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return true;
        }, ct);
    }

    /// <summary>Writes a timeline row for an action that doesn't change the ship's state.</summary>
    public Task WriteAudit(DrydockAudit entry, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            entry.CreatedAt = DateTime.UtcNow;
            db.DrydockAudit.Add(entry);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    /// <summary>What one account has done, newest first.</summary>
    public Task<List<DrydockAudit>> GetAuditByActor(Guid actorUserId, int limit, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockAudit
            .AsNoTracking()
            .Where(a => a.ActorUserId == actorUserId)
            .OrderByDescending(a => a.CreatedAt)
            .Take(Math.Max(1, limit))
            .ToListAsync(token), ct);
    }

    /// <summary>The ship's timeline, oldest first.</summary>
    public Task<List<DrydockAudit>> GetAudit(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockAudit
            .AsNoTracking()
            .Where(a => a.ShipGuid == shipGuid)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(token), ct);
    }

    /// <summary>Every berth an owner has, with the ship in each.</summary>
    public Task<List<DrydockBerthSlot>> GetBerths(Guid ownerUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var berths = await db.DrydockBerth.AsNoTracking()
                .Where(b => b.OwnerUserId == ownerUserId)
                .OrderBy(b => b.BerthId)
                .ToListAsync(token);

            // Filtering occupants by owner is sound because the composite foreign key guarantees
            // a berth's occupant is its owner's ship.
            var occupants = await db.DrydockShip.AsNoTracking()
                .Where(s => s.OwnerUserId == ownerUserId && s.BerthId != null)
                .ToListAsync(token);

            var byBerth = occupants.ToDictionary(s => s.BerthId!.Value);
            return berths.Select(b => new DrydockBerthSlot(b, byBerth.GetValueOrDefault(b.BerthId))).ToList();
        }, ct);
    }

    /// <summary>
    /// Creates a berth. Grants always record a price of 0. The caller takes the money first and
    /// refunds if this throws.
    /// </summary>
    public async Task<int> AddBerth(
        Guid ownerUserId,
        ShipSizeClass maxSizeClass,
        DrydockBerthKind kind,
        int pricePaid,
        Guid? actorUserId,
        int? roundId,
        int? characterIndex = null,
        CancellationToken ct = default)
    {
        var (_, berthId) = await TryAddBerth(ownerUserId, characterIndex, maxSizeClass, kind, pricePaid, actorUserId, roundId, null, ct);
        return berthId!.Value;
    }

    /// <summary>
    /// AddBerth with one character's limits applied. Null caps is the admin path; a null character
    /// makes a shared berth.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, int? BerthId)> TryAddBerth(
        Guid ownerUserId,
        int? characterIndex,
        ShipSizeClass maxSizeClass,
        DrydockBerthKind kind,
        int pricePaid,
        Guid? actorUserId,
        int? roundId,
        DrydockBerthCaps? caps,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, int?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var limit = await CheckBerthLimits(db, ownerUserId, characterIndex, caps, maxSizeClass, null, null, token);
            if (limit != DrydockBerthResult.Success)
                return (limit, null);

            var now = DateTime.UtcNow;
            var berth = new DrydockBerth
            {
                OwnerUserId = ownerUserId,
                CharacterIndex = characterIndex,
                MaxSizeClass = maxSizeClass.ToString(),
                Kind = kind,
                PricePaid = kind == DrydockBerthKind.Granted ? 0 : Math.Max(0, pricePaid),
                PurchasedAt = now,
                PurchasedRoundId = roundId,
            };

            db.DrydockBerth.Add(berth);
            await db.SaveChangesAsync(token);

            AddAudit(db, kind == DrydockBerthKind.Granted ? DrydockAuditAction.BerthGrant : DrydockAuditAction.BerthPurchase, now,
                berthId: berth.BerthId,
                actorUserId: actorUserId,
                subjectUserId: ownerUserId,
                roundId: roundId,
                reason: $"{maxSizeClass} berth, {berth.PricePaid} paid");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return (DrydockBerthResult.Success, berth.BerthId);
        }, ct);
    }

    /// <summary>
    /// Sells or deletes an empty berth; null requiredOwner is the admin path. Returns the removed
    /// row so the caller can refund what was paid.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, DrydockBerth? Berth)> TryRemoveBerth(
        int berthId,
        Guid? requiredOwner,
        DrydockAuditAction action,
        Guid? actorUserId,
        int? roundId,
        int? requiredCharacter = null,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, DrydockBerth?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var berth = await db.DrydockBerth
                .SingleOrDefaultAsync(b => b.BerthId == berthId && (requiredOwner == null || b.OwnerUserId == requiredOwner), token);

            if (berth == null || !UsableBy(berth.CharacterIndex, requiredCharacter))
                return (DrydockBerthResult.NotFound, null);

            if (await db.DrydockShip.AnyAsync(s => s.BerthId == berthId, token))
                return (DrydockBerthResult.BerthOccupied, null);

            db.DrydockBerth.Remove(berth);

            AddAudit(db, action, DateTime.UtcNow,
                berthId: berthId,
                actorUserId: actorUserId,
                subjectUserId: berth.OwnerUserId,
                roundId: roundId,
                reason: $"{berth.Kind} {berth.MaxSizeClass} berth, {berth.PricePaid} paid");

            try
            {
                await db.SaveChangesAsync(token);
                await tx.CommitAsync(token);
            }
            catch (DbUpdateException)
            {
                return (DrydockBerthResult.BerthOccupied, null);
            }

            return (DrydockBerthResult.Success, berth);
        }, ct);
    }

    /// <summary>
    /// Upgrades a berth in place. The upgrade cost counts toward the refund even on a granted
    /// berth.
    /// </summary>
    public Task<DrydockBerthResult> TryUpgradeBerth(
        int berthId,
        Guid ownerUserId,
        ShipSizeClass newClass,
        int priceDelta,
        Guid? actorUserId,
        int? roundId,
        int? character = null,
        DrydockBerthCaps? caps = null,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var berth = await db.DrydockBerth
                .SingleOrDefaultAsync(b => b.BerthId == berthId && b.OwnerUserId == ownerUserId, token);

            if (berth == null || !UsableBy(berth.CharacterIndex, character))
                return DrydockBerthResult.NotFound;

            if (!ShipSizeRules.TryParseClass(berth.MaxSizeClass, out var current) || newClass <= current)
                return DrydockBerthResult.WrongState;

            var limit = await CheckBerthLimits(db, ownerUserId, berth.CharacterIndex, caps, newClass, current, null, token);
            if (limit != DrydockBerthResult.Success)
                return limit;

            berth.MaxSizeClass = newClass.ToString();
            berth.PricePaid += Math.Max(0, priceDelta);
            if (berth.PricePaid > 0)
                berth.Kind = DrydockBerthKind.Purchased;

            AddAudit(db, DrydockAuditAction.BerthUpgrade, DateTime.UtcNow,
                berthId: berthId,
                actorUserId: actorUserId,
                subjectUserId: ownerUserId,
                roundId: roundId,
                reason: $"{current} to {newClass}, {priceDelta} paid");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return DrydockBerthResult.Success;
        }, ct);
    }

    /// <summary>
    /// Admin: moves a stored ship to another of the owner's berths, or with a null target clears
    /// the berth of a ship that's out. Stored and escrowed ships can't be cleared, only moved. One
    /// conditional update, so it can't overwrite a retrieve.
    /// </summary>
    public Task<DrydockBerthResult> TryMoveShip(
        Guid shipGuid,
        int? targetBerthId,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.CharacterIndex, s.State, s.SizeClass, s.BerthId, s.ShipName, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null)
                return DrydockBerthResult.NotFound;

            var now = DateTime.UtcNow;
            int moved;

            if (targetBerthId is { } target)
            {
                // Seating a ship that is out is a restore, which is a different decision.
                if (ship.State != DrydockShipState.Stored)
                    return DrydockBerthResult.WrongState;

                var (fit, _) = await ResolveBerth(db, shipGuid, ship.OwnerUserId, ship.CharacterIndex, ship.SizeClass, target, null, token);
                if (fit != DrydockBerthResult.Success)
                    return fit;

                try
                {
                    moved = await db.DrydockShip
                        .Where(s => s.ShipGuid == shipGuid && s.State == DrydockShipState.Stored)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(s => s.LastBerthId, s => s.BerthId)
                            .SetProperty(s => s.BerthId, (int?)target)
                            .SetProperty(s => s.UpdatedAt, now), token);
                }
                catch (Exception e) when (IsBerthUniqueViolation(e))
                {
                    return DrydockBerthResult.BerthOccupied;
                }
            }
            else
            {
                if (ship.State is DrydockShipState.Stored or DrydockShipState.InEscrow || ship.BerthId == null)
                    return DrydockBerthResult.WrongState;

                moved = await db.DrydockShip
                    .Where(s => s.ShipGuid == shipGuid
                        && s.State != DrydockShipState.Stored
                        && s.State != DrydockShipState.InEscrow
                        && s.BerthId != null)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(s => s.LastBerthId, s => s.BerthId)
                        .SetProperty(s => s.BerthId, (int?)null)
                        .SetProperty(s => s.UpdatedAt, now), token);
            }

            if (moved == 0)
                return DrydockBerthResult.WrongState;

            AddAudit(db, DrydockAuditAction.BerthMove, now,
                shipGuid: shipGuid,
                berthId: targetBerthId ?? ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: reason);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return DrydockBerthResult.Success;
        }, ct);
    }

    // ---------------------------------------------------------------- Transfers

    /// <summary>
    /// Opens a transfer offer: the ship goes into escrow and keeps its berth. The recipient must
    /// have a free berth that fits now. Only one pending offer per ship.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, DrydockTransfer? Transfer)> TryOfferTransfer(
        Guid shipGuid,
        Guid fromUserId,
        Guid toUserId,
        TimeSpan duration,
        int? roundId,
        int? toCharacter = null,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, DrydockTransfer?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.SizeClass, s.ShipName, s.BerthId, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null || ship.OwnerUserId != fromUserId)
                return (DrydockBerthResult.NotFound, null);

            if (fromUserId == toUserId || ship.State != DrydockShipState.Stored)
                return (DrydockBerthResult.WrongState, null);

            var (fit, _) = await PickFreeBerth(db, toUserId, toCharacter, ship.SizeClass, null, token);
            if (fit != DrydockBerthResult.Success)
                return (fit, null);

            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State == DrydockShipState.Stored && s.OwnerUserId == fromUserId)
                .ExecuteUpdateAsync(set => set.SetState(DrydockShipState.InEscrow, now), token);

            if (moved == 0)
                return (DrydockBerthResult.WrongState, null);

            var transfer = new DrydockTransfer
            {
                ShipGuid = shipGuid,
                FromUserId = fromUserId,
                ToUserId = toUserId,
                CreatedAt = now,
                ExpiresAt = now + duration,
                Resolution = DrydockTransferResolution.Pending,
                RoundId = roundId,
            };
            db.DrydockTransfer.Add(transfer);

            AddAudit(db, DrydockAuditAction.TransferOffered, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: fromUserId,
                subjectUserId: toUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: $"expires {transfer.ExpiresAt:u}");

            try
            {
                await db.SaveChangesAsync(token);
                await tx.CommitAsync(token);
            }
            catch (DbUpdateException)
            {
                return (DrydockBerthResult.Conflict, null);
            }

            return (DrydockBerthResult.Success, transfer);
        }, ct);
    }

    /// <summary>
    /// Ends an offer without moving the ship (declined, cancelled or expired); the ship is stored
    /// again. The actor must be the right party, or null for the sweep. Returns null if the offer
    /// wasn't pending.
    /// </summary>
    public Task<DrydockTransfer?> TryResolveTransfer(
        long transferId,
        DrydockTransferResolution resolution,
        Guid? actorUserId,
        int? roundId,
        CancellationToken ct = default,
        bool adminOverride = false,
        string? reason = null)
    {
        return _db.RunTriadDbCommand<DrydockTransfer?>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var transfer = await db.DrydockTransfer.AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == transferId && t.Resolution == DrydockTransferResolution.Pending, token);
            if (transfer == null)
                return null;

            if (!adminOverride)
            {
                var allowed = resolution switch
                {
                    DrydockTransferResolution.Declined => actorUserId == transfer.ToUserId,
                    DrydockTransferResolution.Cancelled => actorUserId == transfer.FromUserId,
                    DrydockTransferResolution.Expired => actorUserId == null,
                    _ => false,
                };
                if (!allowed)
                    return null;
            }

            var now = DateTime.UtcNow;
            var resolved = await db.DrydockTransfer
                .Where(t => t.Id == transferId && t.Resolution == DrydockTransferResolution.Pending)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(t => t.Resolution, resolution)
                    .SetProperty(t => t.ResolvedAt, (DateTime?)now), token);

            if (resolved == 0)
                return null;

            await db.DrydockShip
                .Where(s => s.ShipGuid == transfer.ShipGuid && s.State == DrydockShipState.InEscrow)
                .ExecuteUpdateAsync(set => set.SetState(DrydockShipState.Stored, now), token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == transfer.ShipGuid)
                .Select(s => new { s.ShipName, s.BerthId, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            AddAudit(db,
                resolution switch
                {
                    DrydockTransferResolution.Declined => DrydockAuditAction.TransferDeclined,
                    DrydockTransferResolution.Cancelled => DrydockAuditAction.TransferCancelled,
                    _ => DrydockAuditAction.TransferExpired,
                },
                now,
                shipGuid: transfer.ShipGuid,
                berthId: ship?.BerthId,
                shipName: ship?.ShipName,
                actorUserId: actorUserId,
                subjectUserId: resolution == DrydockTransferResolution.Cancelled ? transfer.ToUserId : transfer.FromUserId,
                revision: ship?.CurrentRevision,
                roundId: roundId,
                reason: reason);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            transfer.Resolution = resolution;
            transfer.ResolvedAt = now;
            return transfer;
        }, ct);
    }

    /// <summary>The pending offer on a ship, or null.</summary>
    public Task<DrydockTransfer?> GetPendingOfferForShip(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockTransfer.AsNoTracking()
            .SingleOrDefaultAsync(t => t.ShipGuid == shipGuid && t.Resolution == DrydockTransferResolution.Pending, token), ct);
    }

    /// <summary>Pending offers for a set of ships, keyed by ship.</summary>
    public Task<Dictionary<Guid, DrydockTransfer>> GetPendingOffersForShips(IEnumerable<Guid> shipGuids, CancellationToken ct = default)
    {
        var ids = shipGuids.Distinct().ToList();
        if (ids.Count == 0)
            return Task.FromResult(new Dictionary<Guid, DrydockTransfer>());

        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockTransfer.AsNoTracking()
            .Where(t => ids.Contains(t.ShipGuid) && t.Resolution == DrydockTransferResolution.Pending)
            .ToDictionaryAsync(t => t.ShipGuid, token), ct);
    }

    /// <summary>A ship's most recent sale from its timeline, or null if never sold.</summary>
    public Task<(int Price, DateTime At)?> GetLastSale(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(int, DateTime)?>(async (db, token) =>
        {
            var row = await db.DrydockAudit.AsNoTracking()
                .Where(a => a.ShipGuid == shipGuid && a.Action == DrydockAuditAction.ShipSold)
                .OrderByDescending(a => a.CreatedAt)
                .FirstOrDefaultAsync(token);

            if (row == null)
                return null;

            return ParseSoldPrice(row.Reason) is { } price ? (price, row.CreatedAt) : null;
        }, ct);
    }

    /// <summary>The last sale of each ship in a set, keyed by ship.</summary>
    public Task<Dictionary<Guid, (int Price, DateTime At)>> GetLastSales(IEnumerable<Guid> shipGuids, CancellationToken ct = default)
    {
        var ids = shipGuids.Distinct().ToList();
        if (ids.Count == 0)
            return Task.FromResult(new Dictionary<Guid, (int Price, DateTime At)>());

        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var rows = await db.DrydockAudit.AsNoTracking()
                .Where(a => a.ShipGuid != null && ids.Contains(a.ShipGuid.Value) && a.Action == DrydockAuditAction.ShipSold)
                .OrderByDescending(a => a.CreatedAt)
                .Select(a => new { a.ShipGuid, a.Reason, a.CreatedAt })
                .ToListAsync(token);

            // Newest first, so the first row seen for a ship is its last sale.
            var sales = new Dictionary<Guid, (int Price, DateTime At)>();
            foreach (var row in rows)
            {
                if (row.ShipGuid is not { } ship || sales.ContainsKey(ship))
                    continue;

                if (ParseSoldPrice(row.Reason) is { } price)
                    sales[ship] = (price, row.CreatedAt);
            }

            return sales;
        }, ct);
    }

    /// <summary>
    /// When the account's newest successful retrieve within the window happened, or null if none did.
    /// </summary>
    public Task<DateTime?> GetLastRetrieveAt(Guid owner, TimeSpan window, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow - window;

        return _db.RunTriadDbCommand<DateTime?>(async (db, token) =>
        {
            var mine = await db.DrydockAudit.AsNoTracking()
                .Where(a => a.ActorUserId == owner
                    && a.Action == DrydockAuditAction.Retrieve
                    && a.ShipGuid != null
                    && a.CreatedAt >= since)
                .Select(a => new { Ship = a.ShipGuid!.Value, a.CreatedAt })
                .ToListAsync(token);

            if (mine.Count == 0)
                return null;

            var ships = mine.Select(r => r.Ship).Distinct().ToList();
            var claims = await db.DrydockAudit.AsNoTracking()
                .Where(a => a.ShipGuid != null
                    && ships.Contains(a.ShipGuid.Value)
                    && a.CreatedAt >= since
                    && (a.Action == DrydockAuditAction.Retrieve || a.Action == DrydockAuditAction.ClaimReleased))
                .OrderBy(a => a.CreatedAt)
                .ThenBy(a => a.Id)
                .Select(a => new { Ship = a.ShipGuid!.Value, a.Action, a.CreatedAt })
                .ToListAsync(token);

            foreach (var retrieve in mine.OrderByDescending(r => r.CreatedAt))
            {
                var next = claims.FirstOrDefault(c => c.Ship == retrieve.Ship && c.CreatedAt > retrieve.CreatedAt);
                if (next?.Action != DrydockAuditAction.ClaimReleased)
                    return retrieve.CreatedAt;
            }

            return null;
        }, ct);
    }

    /// <summary>
    /// Accepts an offer: owner, character and berth change in one transaction. The berth is picked
    /// now; if none fits, the offer stays open. Races with decline, cancel or expiry resolve
    /// cleanly.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, int? BerthId, string? ShipName)> TryAcceptTransfer(
        long transferId,
        Guid toUserId,
        int? roundId,
        int? toCharacter = null,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, int?, string?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var transfer = await db.DrydockTransfer.AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == transferId && t.Resolution == DrydockTransferResolution.Pending, token);
            if (transfer == null || transfer.ToUserId != toUserId)
                return (DrydockBerthResult.NotFound, null, null);

            var now = DateTime.UtcNow;
            if (transfer.ExpiresAt <= now)
                return (DrydockBerthResult.WrongState, null, null);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == transfer.ShipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.SizeClass, s.ShipName, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null || ship.OwnerUserId != transfer.FromUserId || ship.State != DrydockShipState.InEscrow)
                return (DrydockBerthResult.WrongState, null, null);

            var (outcome, pick) = await PickFreeBerth(db, toUserId, toCharacter, ship.SizeClass, null, token);
            if (outcome != DrydockBerthResult.Success)
                return (outcome, null, null);

            var resolved = await db.DrydockTransfer
                .Where(t => t.Id == transferId && t.Resolution == DrydockTransferResolution.Pending)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(t => t.Resolution, DrydockTransferResolution.Accepted)
                    .SetProperty(t => t.ResolvedAt, (DateTime?)now), token);

            if (resolved == 0)
                return (DrydockBerthResult.WrongState, null, null);

            int moved;
            try
            {
                moved = await db.DrydockShip
                    .Where(s => s.ShipGuid == transfer.ShipGuid && s.State == DrydockShipState.InEscrow && s.OwnerUserId == transfer.FromUserId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(s => s.OwnerUserId, toUserId)
                        .SetProperty(s => s.CharacterIndex, toCharacter)
                        .SetProperty(s => s.BerthId, pick)
                        .SetProperty(s => s.LastBerthId, (int?)null)
                        .SetState(DrydockShipState.Stored, now), token);
            }
            catch (Exception e) when (IsBerthUniqueViolation(e))
            {
                return (DrydockBerthResult.Conflict, null, null);
            }

            if (moved == 0)
                return (DrydockBerthResult.WrongState, null, null);

            AddAudit(db, DrydockAuditAction.Transfer, now,
                shipGuid: transfer.ShipGuid,
                berthId: pick,
                shipName: ship.ShipName,
                actorUserId: transfer.FromUserId,
                subjectUserId: toUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: "offer accepted");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return (DrydockBerthResult.Success, pick, ship.ShipName);
        }, ct);
    }

    /// <summary>
    /// Expires overdue offers and returns the released ships. Runs at boot and periodically.
    /// </summary>
    public async Task<List<Guid>> ExpireTransfers(DateTime now, int? roundId, CancellationToken ct = default)
    {
        var due = await _db.RunTriadDbCommand(async (db, token) => await db.DrydockTransfer
            .AsNoTracking()
            .Where(t => t.Resolution == DrydockTransferResolution.Pending && t.ExpiresAt <= now)
            .Select(t => new { t.Id, t.ShipGuid })
            .ToListAsync(token), ct);

        var released = new List<Guid>();
        foreach (var row in due)
        {
            if (await TryResolveTransfer(row.Id, DrydockTransferResolution.Expired, null, roundId, ct) != null)
                released.Add(row.ShipGuid);
        }

        return released;
    }

    /// <summary>A pending offer and its ship, or null.</summary>
    public Task<(DrydockTransfer Transfer, DrydockShip Ship)?> GetPendingTransfer(long transferId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockTransfer, DrydockShip)?>(async (db, token) =>
        {
            var transfer = await db.DrydockTransfer.AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == transferId && t.Resolution == DrydockTransferResolution.Pending, token);
            if (transfer == null)
                return null;

            var ship = await db.DrydockShip.AsNoTracking().SingleOrDefaultAsync(s => s.ShipGuid == transfer.ShipGuid, token);
            return ship == null ? null : (transfer, ship);
        }, ct);
    }

    /// <summary>Pending offers to an account, with their ships.</summary>
    public Task<List<(DrydockTransfer Transfer, DrydockShip Ship)>> GetPendingOffersFor(Guid toUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var transfers = await db.DrydockTransfer.AsNoTracking()
                .Where(t => t.ToUserId == toUserId && t.Resolution == DrydockTransferResolution.Pending)
                .OrderBy(t => t.ExpiresAt)
                .ToListAsync(token);

            var guids = transfers.Select(t => t.ShipGuid).ToList();
            var ships = await db.DrydockShip.AsNoTracking()
                .Where(s => guids.Contains(s.ShipGuid))
                .ToDictionaryAsync(s => s.ShipGuid, token);

            return transfers
                .Where(t => ships.ContainsKey(t.ShipGuid))
                .Select(t => (t, ships[t.ShipGuid]))
                .ToList();
        }, ct);
    }

    // ---------------------------------------------------------------- Sell, rename, move

    /// <summary>Current appraisal of each of the owner's ships. Null for old revisions without one.</summary>
    public Task<Dictionary<Guid, int?>> GetCurrentAppraisals(Guid ownerUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockShip.AsNoTracking()
            .Where(s => s.OwnerUserId == ownerUserId)
            .Join(db.DrydockRevision.AsNoTracking(),
                s => new { s.ShipGuid, Revision = s.CurrentRevision },
                r => new { r.ShipGuid, r.Revision },
                (s, r) => new { s.ShipGuid, r.AppraisedValue })
            .ToDictionaryAsync(x => x.ShipGuid, x => x.AppraisedValue, token), ct);
    }

    public Task<Dictionary<Guid, int?>> GetCurrentRetrieveTaxes(Guid ownerUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockShip.AsNoTracking()
            .Where(s => s.OwnerUserId == ownerUserId)
            .Join(db.DrydockRevision.AsNoTracking(),
                s => new { s.ShipGuid, Revision = s.CurrentRevision },
                r => new { r.ShipGuid, r.Revision },
                (s, r) => new { s.ShipGuid, r.TaxValue })
            .ToDictionaryAsync(x => x.ShipGuid, x => x.TaxValue, token), ct);
    }

    /// <summary>
    /// Sells a stored ship: marks it Sold and frees its berth. History is kept so an admin can undo
    /// it. The price and appraisal go on the timeline.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, string? ShipName)> TrySellShip(
        Guid shipGuid,
        Guid ownerUserId,
        int price,
        int appraisal,
        int? roundId,
        CancellationToken ct = default)
    {
        return MarkSold(shipGuid, DrydockShipState.Stored, ownerUserId, ownerUserId, price, appraisal, roundId, ct);
    }

    /// <summary>
    /// Updates the row after a live shipyard sale of a ship that was out. The timeline names the
    /// seller and the owner.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, string? ShipName)> TrySellLiveShip(
        Guid shipGuid,
        Guid sellerUserId,
        int price,
        int appraisal,
        int? roundId,
        CancellationToken ct = default)
    {
        return MarkSold(shipGuid, DrydockShipState.CheckedOut, requiredOwner: null, sellerUserId, price, appraisal, roundId, ct);
    }

    /// <summary>
    /// Marks a ship Sold with one conditional update, freeing its berth. The reason keeps the price
    /// for SoldForPattern.
    /// </summary>
    private Task<(DrydockBerthResult Outcome, string? ShipName)> MarkSold(
        Guid shipGuid,
        DrydockShipState from,
        Guid? requiredOwner,
        Guid actorUserId,
        int price,
        int appraisal,
        int? roundId,
        CancellationToken ct)
    {
        var live = from == DrydockShipState.CheckedOut;

        return _db.RunTriadDbCommand<(DrydockBerthResult, string?)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.ShipName, s.BerthId, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null || (requiredOwner is { } owner && ship.OwnerUserId != owner))
                return (DrydockBerthResult.NotFound, null);

            if (ship.State != from)
                return (DrydockBerthResult.WrongState, null);

            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State == from)
                .ExecuteUpdateAsync(set => set
                    .SetState(DrydockShipState.Sold, now)
                    .ClearRound()
                    .VacateBerth(), token);

            if (moved == 0)
                return (DrydockBerthResult.WrongState, null);

            AddAudit(db, DrydockAuditAction.ShipSold, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: live
                    ? $"sold for {price} (appraisal {appraisal}), live at the shipyard"
                    : $"sold for {price} (appraisal {appraisal})");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return (DrydockBerthResult.Success, ship.ShipName);
        }, ct);
    }

    /// <summary>
    /// Renames a stored ship. The new name applies on the next retrieve; old names stay on the
    /// timeline.
    /// </summary>
    public Task<DrydockBerthResult> TryRenameShip(
        Guid shipGuid,
        Guid ownerUserId,
        string newName,
        int? roundId,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.ShipName, s.BerthId, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null || ship.OwnerUserId != ownerUserId)
                return DrydockBerthResult.NotFound;

            if (ship.State != DrydockShipState.Stored)
                return DrydockBerthResult.WrongState;

            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.State == DrydockShipState.Stored && s.OwnerUserId == ownerUserId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.ShipName, newName)
                    .SetProperty(s => s.UpdatedAt, now), token);

            if (moved == 0)
                return DrydockBerthResult.WrongState;

            var oldName = ship.ShipName;
            AddAudit(db, DrydockAuditAction.Renamed, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: oldName,
                actorUserId: ownerUserId,
                subjectUserId: ownerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: $"{oldName} -> {newName}");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return DrydockBerthResult.Success;
        }, ct);
    }

    /// <summary>
    /// Moves a ship to another of the owner's characters. Its berth goes with it, within that
    /// character's limits.
    /// </summary>
    public Task<DrydockBerthResult> TryChangeLocalShipOwner(
        Guid shipGuid,
        Guid ownerUserId,
        int newCharacter,
        int? roundId,
        DrydockBerthCaps? caps = null,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.CharacterIndex, s.BerthId, s.CurrentRevision, s.ShipName })
                .SingleOrDefaultAsync(token);

            if (ship == null || ship.OwnerUserId != ownerUserId)
                return DrydockBerthResult.NotFound;

            if (ship.State is not (DrydockShipState.Stored or DrydockShipState.Impounded))
                return DrydockBerthResult.WrongState;

            var berthMoved = await MoveBerthToCharacter(db, ownerUserId, ship.BerthId, newCharacter, caps, token);
            if (berthMoved != DrydockBerthResult.Success)
                return berthMoved;

            var now = DateTime.UtcNow;
            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid && s.OwnerUserId == ownerUserId && (s.State == DrydockShipState.Stored || s.State == DrydockShipState.Impounded))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CharacterIndex, newCharacter)
                    .SetProperty(s => s.UpdatedAt, now), token);

            if (moved == 0)
                return DrydockBerthResult.WrongState;

            var oldCharacter = ship.CharacterIndex;
            AddAudit(db, DrydockAuditAction.Transfer, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: ownerUserId,
                subjectUserId: ownerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: $"Moved local character own from index {oldCharacter} to index {newCharacter}");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return DrydockBerthResult.Success;
        }, ct);
    }

    /// <summary>
    /// Moves a ship's berth to its new character, within that character's limits. Shared berths
    /// stay shared.
    /// </summary>
    private static async Task<DrydockBerthResult> MoveBerthToCharacter(
        ServerDbContext db,
        Guid ownerUserId,
        int? berthId,
        int newCharacter,
        DrydockBerthCaps? caps,
        CancellationToken token)
    {
        if (berthId is not { } id)
            return DrydockBerthResult.Success;

        var berth = await db.DrydockBerth.SingleOrDefaultAsync(b => b.BerthId == id && b.OwnerUserId == ownerUserId, token);
        if (berth?.CharacterIndex == null || berth.CharacterIndex == newCharacter)
            return DrydockBerthResult.Success;

        if (!ShipSizeRules.TryParseClass(berth.MaxSizeClass, out var sizeClass))
            return DrydockBerthResult.WrongState;

        var limit = await CheckBerthLimits(db, ownerUserId, newCharacter, caps, sizeClass, null, id, token);
        if (limit != DrydockBerthResult.Success)
            return limit;

        berth.CharacterIndex = newCharacter;
        return DrydockBerthResult.Success;
    }

    /// <summary>Pending offers an account has made, keyed by ship.</summary>
    public Task<Dictionary<Guid, DrydockTransfer>> GetPendingOffersFrom(Guid fromUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockTransfer.AsNoTracking()
            .Where(t => t.FromUserId == fromUserId && t.Resolution == DrydockTransferResolution.Pending)
            .ToDictionaryAsync(t => t.ShipGuid, token), ct);
    }

    /// <summary>
    /// Free berth classes per account in one query, for the transfer picker. Each account is read
    /// for its mapped character; a null character reads all.
    /// </summary>
    public Task<Dictionary<Guid, List<string>>> GetFreeBerthClasses(IReadOnlyDictionary<Guid, int?> owners, CancellationToken ct = default)
    {
        var ids = owners.Keys.ToList();
        if (ids.Count == 0)
            return Task.FromResult(new Dictionary<Guid, List<string>>());

        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var free = await db.DrydockBerth.AsNoTracking()
                .Where(b => ids.Contains(b.OwnerUserId) && !db.DrydockShip.Any(s => s.BerthId == b.BerthId))
                .Select(b => new { b.OwnerUserId, b.CharacterIndex, b.MaxSizeClass })
                .ToListAsync(token);

            return free
                .Where(b => UsableBy(b.CharacterIndex, owners[b.OwnerUserId]))
                .GroupBy(b => b.OwnerUserId)
                .ToDictionary(g => g.Key, g => g.Select(b => b.MaxSizeClass).ToList());
        }, ct);
    }

    /// <summary>A filtered page of ships for the admin panel, most recent activity first.</summary>
    public Task<(List<DrydockShip> Rows, int Total)> QueryShips(DrydockShipFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var query = db.DrydockShip.AsNoTracking();

            if (filter.OwnerUserId is { } owner)
                query = query.Where(s => s.OwnerUserId == owner);
            else if (!string.IsNullOrWhiteSpace(filter.OwnerNameContains))
            {
                var needle = filter.OwnerNameContains.ToLowerInvariant();
                query = query.Where(s => s.Owner.LastSeenUserName.ToLower().Contains(needle));
            }

            if (!string.IsNullOrWhiteSpace(filter.ShipNameContains))
            {
                var needle = filter.ShipNameContains.ToLowerInvariant();
                query = query.Where(s => s.ShipName.ToLower().Contains(needle));
            }

            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                var search = filter.Search.Trim();
                if (Guid.TryParse(search, out var id))
                {
                    query = query.Where(s => s.ShipGuid == id || s.OwnerUserId == id);
                }
                else
                {
                    // Past names live on the audit rows as snapshots, so a ship renamed to hide
                    // is still found under the name the complaint was filed with. A character name
                    // in any of the owner's slots finds the account, because an AHelp names the
                    // character rather than the account.
                    var needle = search.ToLowerInvariant();
                    query = query.Where(s => s.ShipName.ToLower().Contains(needle)
                        || s.Owner.LastSeenUserName.ToLower().Contains(needle)
                        || db.Profile.Any(p => p.Preference.UserId == s.OwnerUserId && p.CharacterName.ToLower().Contains(needle))
                        || db.DrydockAudit.Any(a => a.ShipGuid == s.ShipGuid && a.ShipName != null && a.ShipName.ToLower().Contains(needle)));
                }
            }

            if (filter.State is { } state)
                query = query.Where(s => s.State == state);

            // Checked out in a round that is over, or in no round at all: the adjudication list.
            if (filter.StrandedOnly)
            {
                var round = filter.CurrentRoundId;
                query = query.Where(s => s.State == DrydockShipState.CheckedOut
                    && (s.CheckedOutRoundId == null || s.CheckedOutRoundId != round));
            }

            var total = await query.CountAsync(token);
            var rows = await query
                .OrderByDescending(s => s.UpdatedAt)
                .Skip(Math.Max(0, page) * pageSize)
                .Take(pageSize)
                .ToListAsync(token);

            return (rows, total);
        }, ct);
    }

    /// <summary>Every berth of these accounts, and their ships that are still in play.</summary>
    public Task<(List<DrydockBerth> Berths, List<DrydockShip> Ships)> GetFleets(IReadOnlyCollection<Guid> owners, CancellationToken ct = default)
    {
        var ids = owners.Distinct().ToList();
        if (ids.Count == 0)
            return Task.FromResult((new List<DrydockBerth>(), new List<DrydockShip>()));

        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var berths = await db.DrydockBerth.AsNoTracking()
                .Where(b => ids.Contains(b.OwnerUserId))
                .OrderBy(b => b.BerthId)
                .ToListAsync(token);

            var ships = await db.DrydockShip.AsNoTracking()
                .Where(s => ids.Contains(s.OwnerUserId)
                    && (s.State == DrydockShipState.Stored || s.State == DrydockShipState.CheckedOut
                        || s.State == DrydockShipState.InEscrow || s.State == DrydockShipState.Impounded))
                .OrderBy(s => s.ShipName)
                .ToListAsync(token);

            return (berths, ships);
        }, ct);
    }

    /// <summary>Records the ship's captain for the registry. Changes nothing else.</summary>
    public Task SetCaptainName(Guid shipGuid, string captainName, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.CaptainName, captainName), token);
            return true;
        }, ct);
    }

    /// <summary>A ship with its history and timeline for the admin detail view, without manifests.</summary>
    public Task<DrydockShipDetail?> GetShipDetail(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<DrydockShipDetail?>(async (db, token) =>
        {
            var ship = await db.DrydockShip.AsNoTracking()
                .SingleOrDefaultAsync(s => s.ShipGuid == shipGuid, token);

            if (ship == null)
                return null;

            var revisions = await db.DrydockRevision.AsNoTracking()
                .Where(r => r.ShipGuid == shipGuid)
                .OrderByDescending(r => r.Revision)
                .Select(r => new DrydockRevisionSummary(
                    r.Revision,
                    r.Kind,
                    r.CreatedAt,
                    r.CreatedRoundId,
                    r.ActorUserId,
                    r.SizeBytes,
                    r.DerivedFromRevision,
                    r.AppraisedValue))
                .ToListAsync(token);

            var withBlob = await db.DrydockBlob.AsNoTracking()
                .Where(b => b.ShipGuid == shipGuid)
                .Select(b => b.Revision)
                .ToListAsync(token);

            var timeline = await db.DrydockAudit.AsNoTracking()
                .Where(a => a.ShipGuid == shipGuid)
                .OrderByDescending(a => a.CreatedAt)
                .ToListAsync(token);

            return new DrydockShipDetail(ship, revisions, withBlob.ToHashSet(), timeline);
        }, ct);
    }

    /// <summary>Display names for a set of players.</summary>
    public Task<Dictionary<Guid, string>> GetPlayerNames(IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
            return Task.FromResult(new Dictionary<Guid, string>());

        return _db.RunTriadDbCommand(async (db, token) => await db.Player.AsNoTracking()
            .Where(p => ids.Contains(p.UserId))
            .Select(p => new { p.UserId, p.LastSeenUserName })
            .ToDictionaryAsync(p => p.UserId, p => p.LastSeenUserName, token), ct);
    }

    /// <summary>
    /// A page of the timeline across every ship and berth. Searches names, reasons and ids.
    /// </summary>
    public Task<(List<DrydockAudit> Rows, int Total)> QueryTimeline(DrydockTimelineFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        var actions = filter.Actions?.ToList();

        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var query = db.DrydockAudit.AsNoTracking();

            if (actions != null)
                query = query.Where(a => actions.Contains(a.Action));

            if (filter.RoundId is { } round)
                query = query.Where(a => a.RoundId == round);

            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                var search = filter.Search.Trim();
                if (Guid.TryParse(search, out var id))
                {
                    query = query.Where(a => a.ShipGuid == id || a.ActorUserId == id || a.SubjectUserId == id
                        || db.DrydockShip.Any(s => s.ShipGuid == a.ShipGuid && s.OwnerUserId == id));
                }
                else
                {
                    var needle = search.ToLowerInvariant();
                    var users = db.Player.Where(p => p.LastSeenUserName.ToLower().Contains(needle)).Select(p => p.UserId)
                        .Union(db.Profile.Where(p => p.CharacterName.ToLower().Contains(needle)).Select(p => p.Preference.UserId));

                    query = query.Where(a => (a.ShipName != null && a.ShipName.ToLower().Contains(needle))
                        || (a.Reason != null && a.Reason.ToLower().Contains(needle))
                        || (a.ActorUserId != null && users.Contains(a.ActorUserId.Value))
                        || (a.SubjectUserId != null && users.Contains(a.SubjectUserId.Value))
                        || db.DrydockShip.Any(s => s.ShipGuid == a.ShipGuid
                            && (s.ShipName.ToLower().Contains(needle) || users.Contains(s.OwnerUserId))));
                }
            }

            var total = await query.CountAsync(token);
            var ordered = filter.Ascending
                ? query.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
                : query.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id);

            var rows = await ordered
                .Skip(Math.Max(0, page) * pageSize)
                .Take(pageSize)
                .ToListAsync(token);

            return (rows, total);
        }, ct);
    }

    /// <summary>Current owner and character of each ship that still exists.</summary>
    public Task<Dictionary<Guid, DrydockShipHolder>> GetShipHolders(IEnumerable<Guid> shipGuids, CancellationToken ct = default)
    {
        var ids = shipGuids.Distinct().ToList();
        if (ids.Count == 0)
            return Task.FromResult(new Dictionary<Guid, DrydockShipHolder>());

        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var ships = await db.DrydockShip.AsNoTracking()
                .Where(s => ids.Contains(s.ShipGuid))
                .Select(s => new { s.ShipGuid, s.OwnerUserId, s.CharacterIndex })
                .ToListAsync(token);

            var owners = ships.Select(s => s.OwnerUserId).Distinct().ToList();
            var profiles = await db.Profile.AsNoTracking()
                .Where(p => owners.Contains(p.Preference.UserId))
                .Select(p => new { p.Preference.UserId, p.Slot, p.CharacterName })
                .ToListAsync(token);

            return ships.ToDictionary(s => s.ShipGuid, s => new DrydockShipHolder(
                s.OwnerUserId,
                s.CharacterIndex,
                s.CharacterIndex is { } slot
                    ? profiles.FirstOrDefault(p => p.UserId == s.OwnerUserId && p.Slot == slot)?.CharacterName
                    : null));
        }, ct);
    }

    /// <summary>The owner of each berth that still exists.</summary>
    public Task<Dictionary<int, Guid>> GetBerthOwners(IEnumerable<int> berthIds, CancellationToken ct = default)
    {
        var ids = berthIds.Distinct().ToList();
        if (ids.Count == 0)
            return Task.FromResult(new Dictionary<int, Guid>());

        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockBerth.AsNoTracking()
            .Where(b => ids.Contains(b.BerthId))
            .Select(b => new { b.BerthId, b.OwnerUserId })
            .ToDictionaryAsync(b => b.BerthId, b => b.OwnerUserId, token), ct);
    }

    public Task<List<DrydockCharacterRow>> GetOwnerCharacters(Guid ownerUserId, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var profiles = await db.Profile.AsNoTracking()
                .Where(p => p.Preference.UserId == ownerUserId)
                .OrderBy(p => p.Slot)
                .Select(p => new { p.Slot, p.CharacterName })
                .ToListAsync(token);

            var counts = await db.DrydockShip.AsNoTracking()
                .Where(s => s.OwnerUserId == ownerUserId
                    && (s.State == DrydockShipState.Stored || s.State == DrydockShipState.CheckedOut
                        || s.State == DrydockShipState.InEscrow || s.State == DrydockShipState.Impounded))
                .GroupBy(s => s.CharacterIndex)
                .Select(g => new { Slot = g.Key, Count = g.Count() })
                .ToListAsync(token);

            var rows = profiles
                .Select(p => new DrydockCharacterRow(p.Slot, p.CharacterName, counts.FirstOrDefault(c => c.Slot == p.Slot)?.Count ?? 0, false))
                .ToList();

            if (counts.FirstOrDefault(c => c.Slot == null) is { } shared)
                rows.Add(new DrydockCharacterRow(null, null, shared.Count, false));

            foreach (var c in counts)
            {
                if (c.Slot is { } slot && profiles.All(p => p.Slot != slot))
                    rows.Add(new DrydockCharacterRow(slot, null, c.Count, true));
            }

            return rows;
        }, ct);
    }

    public Task<List<DrydockAudit>> GetOwnerTimeline(Guid ownerUserId, int limit, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var shipIds = db.DrydockShip.Where(s => s.OwnerUserId == ownerUserId).Select(s => s.ShipGuid);
            return await db.DrydockAudit.AsNoTracking()
                .Where(a => (a.ShipGuid != null && shipIds.Contains(a.ShipGuid.Value))
                    || a.ActorUserId == ownerUserId
                    || a.SubjectUserId == ownerUserId)
                .OrderByDescending(a => a.CreatedAt)
                .Take(Math.Max(1, limit))
                .ToListAsync(token);
        }, ct);
    }

    public Task<DrydockBerthResult> TryAdminSetShipCharacter(
        Guid shipGuid,
        int? newCharacter,
        Guid adminUserId,
        int? roundId,
        string? reason,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.State, s.CharacterIndex, s.BerthId, s.CurrentRevision, s.ShipName })
                .SingleOrDefaultAsync(token);

            if (ship == null)
                return DrydockBerthResult.NotFound;

            if (ship.State is DrydockShipState.Sold or DrydockShipState.Destroyed or DrydockShipState.Abandoned)
                return DrydockBerthResult.WrongState;

            if (ship.CharacterIndex == newCharacter)
                return DrydockBerthResult.Success;

            await using var tx = await db.Database.BeginTransactionAsync(token);

            var now = DateTime.UtcNow;
            await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CharacterIndex, newCharacter)
                    .SetProperty(s => s.UpdatedAt, now), token);

            // The berth follows its ship, past any limit; a shared one stays shared.
            if (ship.BerthId is { } berthId)
            {
                await db.DrydockBerth
                    .Where(b => b.BerthId == berthId && b.CharacterIndex != null)
                    .ExecuteUpdateAsync(set => set.SetProperty(b => b.CharacterIndex, newCharacter), token);
            }

            var from = ship.CharacterIndex?.ToString() ?? "shared";
            var to = newCharacter?.ToString() ?? "shared";
            AddAudit(db, DrydockAuditAction.Transfer, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: adminUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: string.IsNullOrWhiteSpace(reason)
                    ? $"Admin moved character from {from} to {to}"
                    : $"Admin moved character from {from} to {to}: {reason}");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return DrydockBerthResult.Success;
        }, ct);
    }

    /// <summary>Adds an admin note to a ship's timeline.</summary>
    public Task<bool> AddNote(Guid shipGuid, Guid actorUserId, int? roundId, string text, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.BerthId, s.CurrentRevision, s.ShipName })
                .SingleOrDefaultAsync(token);

            if (ship == null)
                return false;

            AddAudit(db, DrydockAuditAction.Note, DateTime.UtcNow,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: text);

            await db.SaveChangesAsync(token);
            return true;
        }, ct);
    }

    /// <summary>
    /// Admin: makes an older revision current by copying it as a new revision. History is never
    /// rewritten.
    /// </summary>
    public Task<(DrydockBerthResult Outcome, int Revision)> TryPromoteRevision(
        Guid shipGuid,
        int revision,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        int keepBlobs,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand<(DrydockBerthResult, int)>(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.SingleOrDefaultAsync(s => s.ShipGuid == shipGuid, token);
            if (ship == null)
                return (DrydockBerthResult.NotFound, 0);

            var source = await db.DrydockRevision.AsNoTracking()
                .SingleOrDefaultAsync(r => r.ShipGuid == shipGuid && r.Revision == revision, token);

            // Refused before the blob read, so a revision that never existed costs no document.
            if (source == null)
                return (DrydockBerthResult.NotFound, 0);

            var blob = await db.DrydockBlob.AsNoTracking()
                .SingleOrDefaultAsync(b => b.ShipGuid == shipGuid && b.Revision == revision, token);

            // History without a document cannot be promoted; that is what pruning took.
            if (blob == null)
                return (DrydockBerthResult.NotFound, 0);

            var now = DateTime.UtcNow;
            var next = ship.CurrentRevision + 1;

            db.DrydockRevision.Add(new DrydockRevision
            {
                ShipGuid = shipGuid,
                Revision = next,
                Kind = DrydockRevisionKind.AdminRestore,
                DerivedFromRevision = revision,
                RebakeVersion = source.RebakeVersion,
                ActorUserId = actorUserId,
                CreatedRoundId = roundId,
                CreatedAt = now,
                EngineFormatVer = source.EngineFormatVer,
                DrydockFormatVer = source.DrydockFormatVer,
                ProtoFingerprint = source.ProtoFingerprint,
                CapturedKeyHash = source.CapturedKeyHash,
                Checksum = source.Checksum,
                SizeBytes = source.SizeBytes,
                AppraisedValue = source.AppraisedValue,
                TaxValue = source.TaxValue,
                BlueprintValue = source.BlueprintValue,
                Manifest = source.Manifest,
            });

            db.DrydockBlob.Add(new DrydockBlob
            {
                ShipGuid = shipGuid,
                Revision = next,
                Blob = blob.Blob,
            });

            ship.CurrentRevision = next;
            ship.UpdatedAt = now;

            await PruneBlobs(db, shipGuid, next, keepBlobs, token);

            AddAudit(db, DrydockAuditAction.RevisionPromoted, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: next,
                roundId: roundId,
                reason: string.IsNullOrWhiteSpace(reason) ? $"promoted revision {revision}" : $"promoted revision {revision}: {reason}");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return (DrydockBerthResult.Success, next);
        }, ct);
    }

    /// <summary>
    /// Pins a revision so its document is never pruned. Refused if the document is already gone.
    /// Locks the ship row so it can't race a prune.
    /// </summary>
    public Task<DrydockPinResult> TryPinRevision(
        Guid shipGuid,
        int revision,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        CancellationToken ct = default)
    {
        return SetRevisionPinned(shipGuid, revision, pinned: true, actorUserId, roundId, reason, ct);
    }

    /// <summary>
    /// Removes a pin; the document can be pruned again. Works even if the document is already gone.
    /// </summary>
    public Task<DrydockPinResult> TryUnpinRevision(
        Guid shipGuid,
        int revision,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        CancellationToken ct = default)
    {
        return SetRevisionPinned(shipGuid, revision, pinned: false, actorUserId, roundId, reason, ct);
    }

    private Task<DrydockPinResult> SetRevisionPinned(
        Guid shipGuid,
        int revision,
        bool pinned,
        Guid? actorUserId,
        int? roundId,
        string? reason,
        CancellationToken ct)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            // The ship row before the revision row, the order a prune takes them in.
            if (await LockShipRow(db, shipGuid, token) == 0)
                return DrydockPinResult.NotFound;

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.ShipName, s.BerthId, s.OwnerUserId })
                .SingleAsync(token);

            var query = db.DrydockRevision
                .Where(r => r.ShipGuid == shipGuid && r.Revision == revision && r.Pinned != pinned);

            if (pinned)
                query = query.Where(r => db.DrydockBlob.Any(b => b.ShipGuid == r.ShipGuid && b.Revision == r.Revision));

            var moved = await query.ExecuteUpdateAsync(set => set.SetProperty(r => r.Pinned, pinned), token);

            if (moved == 0)
            {
                // Classification only; nothing is written on this branch.
                var current = await db.DrydockRevision.AsNoTracking()
                    .Where(r => r.ShipGuid == shipGuid && r.Revision == revision)
                    .Select(r => (bool?) r.Pinned)
                    .SingleOrDefaultAsync(token);

                return current == pinned ? DrydockPinResult.AlreadyInState : DrydockPinResult.NotFound;
            }

            var verb = pinned ? "pinned" : "unpinned";
            AddAudit(db, pinned ? DrydockAuditAction.RevisionPinned : DrydockAuditAction.RevisionUnpinned, DateTime.UtcNow,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: revision,
                roundId: roundId,
                reason: string.IsNullOrWhiteSpace(reason) ? $"{verb} revision {revision}" : $"{verb} revision {revision}: {reason}");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return DrydockPinResult.Success;
        }, ct);
    }

    /// <summary>
    /// Revisions that still have a document, newest first. The retrieve fallback walks these.
    /// </summary>
    public Task<List<int>> ListRetrievableRevisions(Guid shipGuid, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) => await db.DrydockBlob.AsNoTracking()
            .Where(b => b.ShipGuid == shipGuid)
            .OrderByDescending(b => b.Revision)
            .Select(b => b.Revision)
            .ToListAsync(token), ct);
    }

    /// <summary>
    /// Files a re-bake as a new revision. It only becomes current if the ship is still stored on
    /// the source revision; otherwise nothing is written and the result says why.
    /// </summary>
    public Task<DrydockRebakeFileResult> FileRebakeRevision(DrydockRebakeRequest request, byte[] blob, int keepBlobs, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var shipGuid = request.ShipGuid;
            var sourceRevision = request.SourceRevision;

            var source = await db.DrydockRevision.AsNoTracking()
                .Where(r => r.ShipGuid == shipGuid && r.Revision == sourceRevision)
                .Select(r => new { r.AppraisedValue, r.TaxValue, r.BlueprintValue })
                .SingleOrDefaultAsync(token);

            if (source == null)
                return new DrydockRebakeFileResult(DrydockRebakeResult.NotFound, 0);

            var now = DateTime.UtcNow;
            var next = sourceRevision + 1;

            var moved = await db.DrydockShip
                .Where(s => s.ShipGuid == shipGuid
                    && s.State == DrydockShipState.Stored
                    && s.CurrentRevision == sourceRevision)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CurrentRevision, next)
                    .SetProperty(s => s.UpdatedAt, now), token);

            if (moved == 0)
            {
                // Classification only. The transaction is disposed uncommitted, so nothing lands.
                var state = await db.DrydockShip.AsNoTracking()
                    .Where(s => s.ShipGuid == shipGuid)
                    .Select(s => (DrydockShipState?) s.State)
                    .SingleOrDefaultAsync(token);

                var outcome = state switch
                {
                    null => DrydockRebakeResult.NotFound,
                    not DrydockShipState.Stored => DrydockRebakeResult.WrongState,
                    _ => DrydockRebakeResult.StaleSource,
                };

                return new DrydockRebakeFileResult(outcome, 0);
            }

            // Read after the update, so the snapshot is the row this transaction now holds.
            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.ShipName, s.BerthId, s.OwnerUserId })
                .SingleAsync(token);

            db.DrydockRevision.Add(new DrydockRevision
            {
                ShipGuid = shipGuid,
                Revision = next,
                Kind = DrydockRevisionKind.SystemRebake,
                DerivedFromRevision = sourceRevision,
                RebakeVersion = request.RebakeVersion,
                ActorUserId = null,
                CreatedRoundId = null,
                CreatedAt = now,
                EngineFormatVer = request.EngineFormatVer,
                DrydockFormatVer = request.DrydockFormatVer,
                ProtoFingerprint = request.ProtoFingerprint,
                CapturedKeyHash = request.CapturedKeyHash,
                Checksum = request.Checksum,
                SizeBytes = request.SizeBytes,
                AppraisedValue = source.AppraisedValue,
                TaxValue = source.TaxValue,
                BlueprintValue = source.BlueprintValue,
                Manifest = request.Manifest,
            });

            db.DrydockBlob.Add(new DrydockBlob
            {
                ShipGuid = shipGuid,
                Revision = next,
                Blob = blob,
            });

            await PruneBlobs(db, shipGuid, next, keepBlobs, token);

            AddAudit(db, DrydockAuditAction.Rebake, now,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                subjectUserId: ship.OwnerUserId,
                revision: next,
                reason: $"re-baked revision {sourceRevision} at ladder version {request.RebakeVersion}");

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return new DrydockRebakeFileResult(DrydockRebakeResult.Success, next);
        }, ct);
    }

    /// <summary>
    /// One page of stored ships for the re-bake sweep, paged by ship id. after is the last id of
    /// the previous page.
    /// </summary>
    public Task<List<DrydockRebakeCandidate>> GetRebakeCandidates(Guid? after, int pageSize, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            var ships = db.DrydockShip.AsNoTracking().Where(s => s.State == DrydockShipState.Stored);
            if (after is { } cursor)
                ships = ships.Where(s => s.ShipGuid.CompareTo(cursor) > 0);

            var rows = await ships
                .Join(db.DrydockRevision.AsNoTracking(),
                    s => new { s.ShipGuid, Revision = s.CurrentRevision },
                    r => new { r.ShipGuid, r.Revision },
                    (s, r) => new { s.ShipGuid, s.ShipName, s.CurrentRevision, r.DrydockFormatVer })
                .OrderBy(c => c.ShipGuid)
                .Take(pageSize)
                .ToListAsync(token);

            return rows.Select(c => new DrydockRebakeCandidate(c.ShipGuid, c.ShipName, c.CurrentRevision, c.DrydockFormatVer)).ToList();
        }, ct);
    }

    /// <summary>
    /// Admin: deletes a ship with its revisions and documents. The timeline row is written first
    /// and survives. The berth is left empty.
    /// </summary>
    public Task<DrydockBerthResult> TryDeleteShip(Guid shipGuid, Guid? actorUserId, int? roundId, string? reason, CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.SingleOrDefaultAsync(s => s.ShipGuid == shipGuid, token);
            if (ship == null)
                return DrydockBerthResult.NotFound;

            AddAudit(db, DrydockAuditAction.Delete, DateTime.UtcNow,
                shipGuid: shipGuid,
                berthId: ship.BerthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: reason);

            db.DrydockShip.Remove(ship);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return DrydockBerthResult.Success;
        }, ct);
    }

    /// <summary>
    /// Admin: returns a ship that's out, impounded or terminal to a named berth. Sold ships only
    /// come back through the sale reversal (fromSale). The caller checks no live grid has the ship
    /// first.
    /// </summary>
    public Task<DrydockBerthResult> TryRestoreShip(
        Guid shipGuid,
        int berthId,
        Guid? actorUserId,
        int? roundId,
        string reason,
        bool fromSale = false,
        CancellationToken ct = default)
    {
        return _db.RunTriadDbCommand(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);

            var ship = await db.DrydockShip.AsNoTracking()
                .Where(s => s.ShipGuid == shipGuid)
                .Select(s => new { s.OwnerUserId, s.CharacterIndex, s.State, s.SizeClass, s.ShipName, s.CurrentRevision })
                .SingleOrDefaultAsync(token);

            if (ship == null)
                return DrydockBerthResult.NotFound;

            // The panel hides the verb on both; this is what stops a forged message.
            if (ship.State is DrydockShipState.Stored or DrydockShipState.InEscrow)
                return DrydockBerthResult.WrongState;

            if (ship.State == DrydockShipState.Sold && !fromSale)
                return DrydockBerthResult.WrongState;

            var (fit, _) = await ResolveBerth(db, shipGuid, ship.OwnerUserId, ship.CharacterIndex, ship.SizeClass, berthId, null, token);
            if (fit != DrydockBerthResult.Success)
                return fit;

            var now = DateTime.UtcNow;
            var from = ship.State;
            var action = from switch
            {
                DrydockShipState.Impounded => DrydockAuditAction.ImpoundReleased,
                DrydockShipState.Abandoned => DrydockAuditAction.AbandonReversed,
                _ => DrydockAuditAction.Restore,
            };

            int moved;
            try
            {
                moved = await SeatFromState(db, s => s.ShipGuid == shipGuid && s.State == from, berthId, now, token);
            }
            catch (Exception e) when (IsBerthUniqueViolation(e))
            {
                return DrydockBerthResult.BerthOccupied;
            }

            if (moved == 0)
                return DrydockBerthResult.WrongState;

            AddAudit(db, action, now,
                shipGuid: shipGuid,
                berthId: berthId,
                shipName: ship.ShipName,
                actorUserId: actorUserId,
                subjectUserId: ship.OwnerUserId,
                revision: ship.CurrentRevision,
                roundId: roundId,
                reason: reason);

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);

            return DrydockBerthResult.Success;
        }, ct);
    }
}

/// <summary>Everything FileRevision needs.</summary>
public sealed class DrydockRevisionRequest
{
    public required Guid ShipGuid { get; init; }

    /// <summary>Only used when creating the ship row.</summary>
    public required Guid OwnerUserId { get; init; }

    public int? CharacterIndex { get; init; }

    public required string ShipName { get; init; }

    public string? VesselProto { get; init; }

    public string? SizeClass { get; init; }

    /// <summary>
    /// The berth to file into, or null to pick one. It must be the owner's, free and big enough.
    /// </summary>
    public int? BerthId { get; init; }

    /// <summary>
    /// Mark the ship stored in the same transaction. The pipeline leaves this false; tests with no
    /// live grid set it.
    /// </summary>
    public bool MarkStored { get; init; }

    /// <summary>A player store or an import. Re-bakes use DrydockRebakeRequest.</summary>
    public required DrydockRevisionKind Kind { get; init; }

    /// <summary>Null for the system.</summary>
    public Guid? ActorUserId { get; init; }

    /// <summary>Null when no round is running.</summary>
    public int? CreatedRoundId { get; init; }

    public required int EngineFormatVer { get; init; }

    public int DrydockFormatVer { get; init; } = DrydockFormat.Current;

    public required byte[] ProtoFingerprint { get; init; }

    public required byte[] CapturedKeyHash { get; init; }

    public required byte[] Checksum { get; init; }

    public required int SizeBytes { get; init; }

    /// <summary>The shipyard's appraisal of the live hull, so a sale of the stored ship has a price. Null when nothing appraised it.</summary>
    public int? AppraisedValue { get; init; }

    /// <summary>The retrieve tax value when stored.</summary>
    public int? TaxValue { get; init; }

    /// <summary>Value of the bare hull, used for backups.</summary>
    public int? BlueprintValue { get; init; }

    public required string Manifest { get; init; }

    /// <summary>Files the ship into the impound lot instead of a berth. Null for a normal store.</summary>
    public DrydockImpound? Impound { get; init; }

    /// <summary>Impound only: how many occupants were moved off, for the audit reason.</summary>
    public int Evicted { get; init; }
}

/// <summary>
/// Everything FileRebakeRevision needs. The actor and round are always null and the appraisal is
/// copied from the source.
/// </summary>
public sealed class DrydockRebakeRequest
{
    public required Guid ShipGuid { get; init; }

    /// <summary>
    /// The revision this was re-baked from. The pointer only moves if this is still current.
    /// </summary>
    public required int SourceRevision { get; init; }

    /// <summary>Re-bake generation that produced the document.</summary>
    public required int RebakeVersion { get; init; }

    public required int EngineFormatVer { get; init; }

    public int DrydockFormatVer { get; init; } = DrydockFormat.Current;

    public required byte[] ProtoFingerprint { get; init; }

    public required byte[] CapturedKeyHash { get; init; }

    /// <summary>Checksum of the uncompressed document.</summary>
    public required byte[] Checksum { get; init; }

    public required int SizeBytes { get; init; }

    public required string Manifest { get; init; }
}

/// <summary>A stored ship as the re-bake sweep sees it, without its document.</summary>
public sealed record DrydockRebakeCandidate(Guid ShipGuid, string ShipName, int CurrentRevision, int DrydockFormatVer);

/// <summary>What a retrieve loads: the ship, the revision and its document.</summary>
public sealed record DrydockLoad(DrydockShip Ship, DrydockRevision Revision, byte[] Blob);

/// <summary>Sets State, StateChangedAt and UpdatedAt together for state changes.</summary>
internal static class DrydockShipUpdateExtensions
{
    public static UpdateSettersBuilder<DrydockShip> SetState(
        this UpdateSettersBuilder<DrydockShip> set,
        DrydockShipState state,
        DateTime now)
    {
        return set
            .SetProperty(s => s.State, state)
            .SetProperty(s => s.StateChangedAt, now)
            .SetProperty(s => s.UpdatedAt, now);
    }

    /// <summary>Clears the berth and remembers it, keeping the old memory if there was no berth.</summary>
    public static UpdateSettersBuilder<DrydockShip> VacateBerth(this UpdateSettersBuilder<DrydockShip> set)
    {
        return set
            .SetProperty(s => s.LastBerthId, s => s.BerthId ?? s.LastBerthId)
            .SetProperty(s => s.BerthId, (int?)null);
    }

    /// <summary>Clears the checkout round.</summary>
    public static UpdateSettersBuilder<DrydockShip> ClearRound(this UpdateSettersBuilder<DrydockShip> set)
    {
        return set.SetProperty(s => s.CheckedOutRoundId, (int?)null);
    }
}

public sealed record DrydockCharacterRow(int? Slot, string? Name, int ShipCount, bool Deleted);

public sealed record DrydockShipHolder(Guid OwnerUserId, int? CharacterIndex, string? CharacterName);

/// <summary>The admin timeline filter. Null means any.</summary>
public sealed record DrydockTimelineFilter(string? Search, IReadOnlyCollection<DrydockAuditAction>? Actions, int? RoundId, bool Ascending);

/// <summary>The admin ship list filter. Null or false means any.</summary>
public sealed record DrydockShipFilter(
    Guid? OwnerUserId,
    string? OwnerNameContains,
    string? ShipNameContains,
    DrydockShipState? State,
    bool StrandedOnly,
    int? CurrentRoundId,
    // One box from the admin panel: a ship id or account id when it parses as one, else text
    // matched against the owner's account name, any of the owner's character names, the ship's
    // name, and every name the ship has had.
    string? Search = null);

/// <summary>A ship with its history, timeline and which revisions still have documents.</summary>
public sealed record DrydockShipDetail(
    DrydockShip Ship,
    List<DrydockRevisionSummary> Revisions,
    HashSet<int> RevisionsWithBlob,
    List<DrydockAudit> Timeline);

/// <summary>One history row for the admin panel, without the manifest.</summary>
public sealed record DrydockRevisionSummary(
    int Revision,
    DrydockRevisionKind Kind,
    DateTime CreatedAt,
    int? CreatedRoundId,
    Guid? ActorUserId,
    int SizeBytes,
    int? DerivedFromRevision,
    int? AppraisedValue,
    int? TaxValue = null,
    int? BlueprintValue = null);
