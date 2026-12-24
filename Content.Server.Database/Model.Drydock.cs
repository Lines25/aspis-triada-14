using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

// ReSharper disable EntityFramework.ModelValidation.UnlimitedStringLength

namespace Content.Server.Database;

//
// Triad: the drydock, a database-backed replacement for client-held ship save files.
// Kept in its own file rather than in Model.cs so a merge from upstream conflicts on two lines
// there instead of on a hundred here. Schema is locked; see the Drydock System Design wiki page
// before changing a column, because a persisted schema is the one artifact that cannot be cheaply
// changed once real ships exist.
//

internal static class ModelDrydock
{
    public static void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Explicit: the key is named for what it is rather than "Id", so convention will not find it.
        modelBuilder.Entity<DrydockShip>()
            .HasKey(s => s.ShipGuid);

        modelBuilder.Entity<DrydockShip>()
            .HasOne(s => s.Owner)
            .WithMany()
            .HasForeignKey(s => s.OwnerUserId)
            .HasPrincipalKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        // The stored-ship list and every admin query start from an owner.
        modelBuilder.Entity<DrydockShip>()
            .HasIndex(s => s.OwnerUserId);

        // "Which ships are checked out and never came back" is the adjudication question, and it
        // wants to be an index scan rather than a table scan once the fleet is large.
        modelBuilder.Entity<DrydockShip>()
            .HasIndex(s => new { s.State, s.StateChangedAt });

        modelBuilder.Entity<DrydockRevision>()
            .HasKey(r => new { r.ShipGuid, r.Revision });

        modelBuilder.Entity<DrydockRevision>()
            .HasOne(r => r.Ship)
            .WithMany(s => s.Revisions)
            .HasForeignKey(r => r.ShipGuid)
            .OnDelete(DeleteBehavior.Cascade);

        // Null on system re-bakes, and set null rather than cascade if the player row ever goes:
        // losing who stored a revision must never take the revision with it.
        modelBuilder.Entity<DrydockRevision>()
            .HasOne(r => r.Actor)
            .WithMany()
            .HasForeignKey(r => r.ActorUserId)
            .HasPrincipalKey(p => p.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<DrydockBlob>()
            .HasKey(b => new { b.ShipGuid, b.Revision });

        modelBuilder.Entity<DrydockBlob>()
            .HasOne(b => b.RevisionRow)
            .WithOne(r => r.Blob)
            .HasForeignKey<DrydockBlob>(b => new { b.ShipGuid, b.Revision })
            .OnDelete(DeleteBehavior.Cascade);

        // The timeline read: one ship, oldest to newest.
        modelBuilder.Entity<DrydockAudit>()
            .HasIndex(a => new { a.ShipGuid, a.CreatedAt });

        modelBuilder.Entity<DrydockAudit>()
            .HasIndex(a => a.ActorUserId);

        // "Every ship this player has ever owned" walks transfer rows by recipient.
        modelBuilder.Entity<DrydockAudit>()
            .HasIndex(a => a.SubjectUserId);

        // Berths. Explicit key for the same reason as the ship.
        modelBuilder.Entity<DrydockBerth>()
            .HasKey(b => b.BerthId);

        modelBuilder.Entity<DrydockBerth>()
            .HasOne(b => b.Owner)
            .WithMany()
            .HasForeignKey(b => b.OwnerUserId)
            .HasPrincipalKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Every player-facing berth query starts from the owner.
        modelBuilder.Entity<DrydockBerth>()
            .HasIndex(b => b.OwnerUserId);

        // The principal for the ship's composite foreign key below. Redundant with the primary
        // key as a uniqueness fact, but a foreign key needs a key to point at, and pointing at
        // (berth, owner) rather than (berth) is what makes ownership a database invariant.
        modelBuilder.Entity<DrydockBerth>()
            .HasAlternateKey(b => new { b.BerthId, b.OwnerUserId });

        // A ship can sit only in a berth its own owner owns. A transfer that moves the owner but
        // not the berth, or a move into another player's berth, fails here rather than surfacing a
        // round trip later. Restrict on delete: an occupied berth cannot be deleted, move first.
        modelBuilder.Entity<DrydockShip>()
            .HasOne(s => s.Berth)
            .WithMany()
            .HasForeignKey(s => new { s.BerthId, s.OwnerUserId })
            .HasPrincipalKey(b => new { b.BerthId, b.OwnerUserId })
            .OnDelete(DeleteBehavior.Restrict);

        // One hull per berth. Nulls are distinct on both providers, so every ship that is out in
        // the world coexists with every other. This is also the index the free-berth anti-join
        // reads, and the arbiter when two stores race for the last free berth.
        modelBuilder.Entity<DrydockShip>()
            .HasIndex(s => s.BerthId)
            .IsUnique();

        // A hint, never a claim, so it may point at a berth that has since been deleted.
        modelBuilder.Entity<DrydockShip>()
            .HasOne(s => s.LastBerth)
            .WithMany()
            .HasForeignKey(s => s.LastBerthId)
            .OnDelete(DeleteBehavior.SetNull);

        // Transfers. A ship in escrow has exactly one pending offer, and the database says so:
        // the filtered unique index refuses a second while the first stands, whatever the code
        // thinks. Resolved offers stay as history beside the audit row that resolved them.
        modelBuilder.Entity<DrydockTransfer>()
            .HasOne(t => t.Ship)
            .WithMany()
            .HasForeignKey(t => t.ShipGuid)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DrydockTransfer>()
            .HasIndex(t => t.ShipGuid)
            .IsUnique()
            .HasFilter("resolution = 0");

        // The recipient's alert: every pending offer addressed to an account.
        modelBuilder.Entity<DrydockTransfer>()
            .HasIndex(t => new { t.ToUserId, t.Resolution });

        // The expiry sweep walks pending offers by their deadline.
        modelBuilder.Entity<DrydockTransfer>()
            .HasIndex(t => new { t.Resolution, t.ExpiresAt });
    }
}

/// <summary>A transfer offer to one account, saved so a restart can't leave a ship stuck in escrow.</summary>
public sealed class DrydockTransfer
{
    public long Id { get; set; }

    public Guid ShipGuid { get; set; }

    public DrydockShip Ship { get; set; } = default!;

    /// <summary>Who made the offer. Not a foreign key.</summary>
    public Guid FromUserId { get; set; }

    /// <summary>Who the offer is for.</summary>
    public Guid ToUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DrydockTransferResolution Resolution { get; set; }

    public DateTime? ResolvedAt { get; set; }

    public int? RoundId { get; set; }
}

public enum DrydockTransferResolution
{
    /// <summary>
    /// Waiting for an answer; the ship is in escrow. Must stay 0, the unique index uses it.
    /// </summary>
    Pending = 0,

    Accepted = 1,
    Declined = 2,

    /// <summary>Withdrawn by the owner.</summary>
    Cancelled = 3,

    /// <summary>Timed out.</summary>
    Expired = 4,
}

/// <summary>
/// One row per ship, never deleted. Holds identity and ownership; each save is a DrydockRevision.
/// </summary>
public sealed class DrydockShip
{
    /// <summary>The ship's id, also on its deed. Stays the same across stores and retrieves.</summary>
    public Guid ShipGuid { get; set; }

    /// <summary>The owning account. A transfer changes this and writes an audit row.</summary>
    public Guid OwnerUserId { get; set; }

    public Player Owner { get; set; } = default!;

    /// <summary>
    /// The owner's character slot, or null if every character can see it. Not a foreign key, so
    /// deleting a character doesn't delete ships.
    /// </summary>
    public int? CharacterIndex { get; set; }

    /// <summary>Ship name for the list, updated on every store.</summary>
    public string ShipName { get; set; } = default!;

    /// <summary>The captain character's name, for display. Null until a console records one.</summary>
    public string? CaptainName { get; set; }

    /// <summary>
    /// For display only. A ship stays retrievable even if its vessel prototype is renamed or
    /// removed.
    /// </summary>
    public string? VesselProto { get; set; }

    /// <summary>Size class for display, stored as text so class changes can't break rows.</summary>
    public string? SizeClass { get; set; }

    public DrydockShipState State { get; set; }

    public DateTime StateChangedAt { get; set; }

    /// <summary>The round the ship was retrieved in.</summary>
    public int? CheckedOutRoundId { get; set; }

    public Round? CheckedOutRound { get; set; }

    public string? AdminNotes { get; set; }

    //
    // The impound fields. None of the three is cleared when the ship leaves the lot, and
    // that is a rule rather than an oversight: the next impound overwrites them, so a reversal has
    // something to restore to and the timeline can still say what the hull was taken for. Read them
    // only against <see cref="DrydockShipState.Impounded"/>; on any other state they are the last
    // impound's residue.
    //

    /// <summary>Credits to reclaim it from the impound, fixed at impound time. 0 means free.</summary>
    public int ImpoundFee { get; set; }

    /// <summary>Why it was impounded, shown to the owner. Null if no reason was given.</summary>
    public string? ImpoundReason { get; set; }

    /// <summary>
    /// Whether the owner can reclaim or abandon the impound. A locked impound can't be acted on at
    /// any price.
    /// </summary>
    public bool ImpoundRedeemable { get; set; }

    /// <summary>The current revision number. 0 means nothing saved yet.</summary>
    public int CurrentRevision { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>The berth the ship is stored in, or null while it's out.</summary>
    public int? BerthId { get; set; }

    public DrydockBerth? Berth { get; set; }

    /// <summary>
    /// The berth it was last in, used as the default when storing or restoring. Not reserved.
    /// </summary>
    public int? LastBerthId { get; set; }

    public DrydockBerth? LastBerth { get; set; }

    public List<DrydockRevision> Revisions { get; set; } = default!;
}

/// <summary>One berth, holding at most one ship. A player's drydock is the berths they own.</summary>
public sealed class DrydockBerth
{
    /// <summary>Database id.</summary>
    public int BerthId { get; set; }

    public Guid OwnerUserId { get; set; }

    public Player Owner { get; set; } = default!;

    /// <summary>
    /// Character slot the berth belongs to. Null is shared by all the owner's characters (legacy
    /// rows and admin grants).
    /// </summary>
    public int? CharacterIndex { get; set; }

    /// <summary>
    /// Largest ship class this berth takes, stored as text so class changes can't break rows.
    /// </summary>
    public string MaxSizeClass { get; set; } = default!;

    public DrydockBerthKind Kind { get; set; }

    /// <summary>Price paid, used for the sell refund. 0 for a grant.</summary>
    public int PricePaid { get; set; }

    public DateTime PurchasedAt { get; set; }

    public int? PurchasedRoundId { get; set; }

    public Round? PurchasedRound { get; set; }
}

public enum DrydockBerthKind
{
    /// <summary>Bought by the player.</summary>
    Purchased = 0,

    /// <summary>Given by import, a starter grant or an admin. Sells for nothing.</summary>
    Granted = 1,
}

public enum DrydockShipState
{
    /// <summary>In the drydock and retrievable.</summary>
    Stored = 0,

    /// <summary>Out in a round. A second retrieve is refused.</summary>
    CheckedOut = 1,

    /// <summary>Held by an admin. Can't be retrieved; the impound fields say why and what it costs.</summary>
    Impounded = 2,

    /// <summary>
    /// Offered to another player. Keeps its berth and can't be retrieved, sold, renamed or moved
    /// until the offer ends.
    /// </summary>
    InEscrow = 3,

    /// <summary>
    /// Sold by its owner; the berth is freed. Its data is kept, so an admin can undo the sale.
    /// </summary>
    Sold = 4,

    /// <summary>
    /// Couldn't make it home (no pilot console or nothing to dock with). Holds no berth; an admin
    /// can restore it.
    /// </summary>
    Destroyed = 5,

    /// <summary>The owner gave up an impounded ship for nothing. Holds no berth.</summary>
    Abandoned = 6,
}

/// <summary>One row per saved revision, kept forever. Pruning removes the document, never this row.</summary>
public sealed class DrydockRevision
{
    public Guid ShipGuid { get; set; }

    public DrydockShip Ship { get; set; } = default!;

    /// <summary>Counts up per ship from 1.</summary>
    public int Revision { get; set; }

    public DrydockRevisionKind Kind { get; set; }

    /// <summary>The revision a re-bake or promote came from. Null for a player store or import.</summary>
    public int? DerivedFromRevision { get; set; }

    /// <summary>Re-bake generation that produced this. 0 for a player store.</summary>
    public int RebakeVersion { get; set; }

    /// <summary>
    /// When set, the document is never pruned. Change only through DrydockStore.TryPinRevision and
    /// TryUnpinRevision, which log it.
    /// </summary>
    public bool Pinned { get; set; }

    /// <summary>Who stored it, null for the system. Keeps history correct after a transfer.</summary>
    public Guid? ActorUserId { get; set; }

    public Player? Actor { get; set; }

    /// <summary>The round it was stored in. Null for a re-bake, which runs between rounds.</summary>
    public int? CreatedRoundId { get; set; }

    public Round? CreatedRound { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>The engine's map format version.</summary>
    public int EngineFormatVer { get; set; }

    /// <summary>The drydock's own sidecar and manifest format version.</summary>
    public int DrydockFormatVer { get; set; }

    /// <summary>
    /// Hash of the prototype ids the document uses, to detect prototype drift. The re-bake sweep
    /// fixes this kind.
    /// </summary>
    public byte[] ProtoFingerprint { get; set; } = Array.Empty<byte>();

    /// <summary>Hash of the captured-state keys, to detect keys orphaned by code renames.</summary>
    public byte[] CapturedKeyHash { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// Checksum of the uncompressed document, to tell storage faults from serializer faults.
    /// </summary>
    public byte[] Checksum { get; set; } = Array.Empty<byte>();

    /// <summary>Uncompressed document size.</summary>
    public int SizeBytes { get; set; }

    /// <summary>The ship's appraisal when this revision was saved. Null if not appraised.</summary>
    public int? AppraisedValue { get; set; }

    /// <summary>The retrieve tax for this revision.</summary>
    public int? TaxValue { get; set; }

    /// <summary>Value of the bare hull without gear, used for backups and insurance.</summary>
    public int? BlueprintValue { get; set; }

    /// <summary>
    /// What was aboard, as minified JSON. Not read anywhere yet and not indexed, to keep stores
    /// cheap.
    /// </summary>
    public string Manifest { get; set; } = default!;

    public DrydockBlob? Blob { get; set; }
}

public enum DrydockRevisionKind
{
    /// <summary>A player stored their ship.</summary>
    PlayerStore = 0,

    /// <summary>A re-bake updated an older revision to current content.</summary>
    SystemRebake = 1,

    /// <summary>Imported from a legacy ship save.</summary>
    LegacyImport = 2,

    /// <summary>An admin made an older revision current, filed as a new revision.</summary>
    AdminRestore = 3,
}

/// <summary>The saved document, separate from the revision so pruning keeps the history.</summary>
public sealed class DrydockBlob
{
    public Guid ShipGuid { get; set; }

    public int Revision { get; set; }

    public DrydockRevision RevisionRow { get; set; } = default!;

    /// <summary>Compressed by the game server. On Postgres the column skips TOAST compression.</summary>
    public byte[] Blob { get; set; } = Array.Empty<byte>();
}

/// <summary>The drydock timeline: every store, retrieve and notable event.</summary>
public sealed class DrydockAudit
{
    public long Id { get; set; }

    /// <summary>
    /// Not a foreign key, so the history survives a deleted ship. Null for berth events with no
    /// ship.
    /// </summary>
    public Guid? ShipGuid { get; set; }

    /// <summary>The berth involved. Not a foreign key.</summary>
    public int? BerthId { get; set; }

    /// <summary>The ship's name at the time, since the ship row may be gone.</summary>
    public string? ShipName { get; set; }

    public DrydockAuditAction Action { get; set; }

    /// <summary>Who acted, null for the system. Not a foreign key.</summary>
    public Guid? ActorUserId { get; set; }

    /// <summary>Transfer recipient or restore beneficiary.</summary>
    public Guid? SubjectUserId { get; set; }

    public int? Revision { get; set; }

    public int? RoundId { get; set; }

    /// <summary>Free text; for admin decisions, the reasoning.</summary>
    public string? Reason { get; set; }

    /// <summary>Always UTC. Write DateTime.UtcNow; anything else throws on Postgres.</summary>
    public DateTime CreatedAt { get; set; }
}

public enum DrydockAuditAction
{
    Store = 0,
    Retrieve = 1,

    /// <summary>An admin rebuilt a ship judged lost.</summary>
    Restore = 2,

    Transfer = 3,
    Delete = 4,

    /// <summary>A re-bake was filed as the current revision. The reason names its source revision.</summary>
    Rebake = 5,

    /// <summary>
    /// Sent to the impound lot by an admin, or by the round-end sweep (null actor). The reason
    /// holds the fee, whether it's reclaimable and how many occupants were moved off.
    /// </summary>
    Impound = 6,

    /// <summary>An admin released an impound into one of the owner's berths, free of charge.</summary>
    ImpoundReleased = 7,

    BerthPurchase = 8,
    BerthSale = 9,
    BerthGrant = 10,
    BerthUpgrade = 11,

    /// <summary>An admin moved a ship between two of the owner's berths.</summary>
    BerthMove = 12,

    BerthDelete = 13,

    /// <summary>A retrieve fell back to an older revision.</summary>
    Fallback = 14,

    /// <summary>
    /// Someone sent a drydock request for a ship or berth they don't own. Points to a modified
    /// client or a stolen card.
    /// </summary>
    AccessRefused = 17,

    /// <summary>The owner offered the ship to someone; the subject is the recipient.</summary>
    TransferOffered = 18,

    /// <summary>The recipient turned the offer down.</summary>
    TransferDeclined = 19,

    /// <summary>The owner withdrew the offer.</summary>
    TransferCancelled = 20,

    /// <summary>The offer timed out.</summary>
    TransferExpired = 21,

    /// <summary>The owner sold the ship; the reason has the price and appraisal.</summary>
    ShipSold = 22,

    /// <summary>The owner renamed the ship; the reason has old and new names.</summary>
    Renamed = 23,

    /// <summary>An admin undid a sale; the reason says if the money was returned.</summary>
    SaleReversed = 24,

    /// <summary>
    /// A ship was imported from the old save system. Always written, whatever the tamper mode.
    /// </summary>
    Imported = 25,

    /// <summary>The owner paid the fee and got the ship back.</summary>
    ImpoundRedeemed = 26,

    /// <summary>The owner gave up an impounded ship for nothing.</summary>
    ShipAbandoned = 27,

    /// <summary>An admin undid an abandon.</summary>
    AbandonReversed = 28,

    /// <summary>The round-end sweep found the ship couldn't make it home.</summary>
    ShipDestroyed = 29,

    /// <summary>The round-end sweep couldn't save the ship.</summary>
    ShipStranded = 30,

    /// <summary>A failed retrieve was rolled back.</summary>
    ClaimReleased = 31,

    /// <summary>An admin made an older revision current.</summary>
    RevisionPromoted = 32,

    /// <summary>A revision was pinned so it's never pruned.</summary>
    RevisionPinned = 33,

    /// <summary>A pin was removed; the document can be pruned again.</summary>
    RevisionUnpinned = 34,

    /// <summary>
    /// A retrieve was refused because the document uses content that no longer exists. The reason
    /// lists up to ten missing ids.
    /// </summary>
    DriftRefused = 35,

    /// <summary>
    /// A retrieved ship had saved state or appearance keys that no longer apply. The reason lists
    /// up to twenty.
    /// </summary>
    StateSkipped = 36,

    /// <summary>An admin note on a ship.</summary>
    Note = 37,
}
