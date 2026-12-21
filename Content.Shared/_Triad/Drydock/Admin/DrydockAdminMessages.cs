using System;
using System.Collections.Generic;
using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._Triad.Drydock.Admin;

/// <summary>Opens the drydock admin panel on a ship, player or berth from a link.</summary>
[Serializable, NetSerializable]
public sealed class DrydockAdminEuiState : EuiStateBase
{
    public List<DrydockAdminAuditDto> Entries { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public bool Ascending { get; set; }
    public int? Round { get; set; }
    public int CurrentRoundId { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminTimelineRequestMessage : EuiMessageBase
{
    /// <summary>Ship, player or character name, reason text, or a ship or account id.</summary>
    public string? Search { get; set; }

    /// <summary>Audit action names to show, or null for all.</summary>
    public List<string>? Actions { get; set; }

    public int? Round { get; set; }
    public bool Ascending { get; set; }
    public int Page { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminOpenShipMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminOpenPlayerMessage : EuiMessageBase
{
    public Guid UserId { get; set; }

    /// <summary>Berth to highlight when the window opens.</summary>
    public int? Berth { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminCloseViewMessage : EuiMessageBase
{
    public Guid? ShipGuid { get; set; }
    public Guid? UserId { get; set; }
}

/// <summary>A ship window's contents. Null means the ship no longer exists.</summary>
[Serializable, NetSerializable]
public sealed class DrydockAdminShipViewMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public DrydockAdminShipViewDto? View { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminPlayerViewMessage : EuiMessageBase
{
    public DrydockAdminPlayerViewDto View { get; set; } = default!;
}

/// <summary>Result of the last action, shown in the window that sent it.</summary>
[Serializable, NetSerializable]
public sealed class DrydockAdminNoticeMessage : EuiMessageBase
{
    public string Notice { get; set; } = string.Empty;
}

[Serializable, NetSerializable]
public sealed record DrydockAdminShipViewDto(
    DrydockAdminShipDto Ship,
    string? CharacterName,
    List<DrydockAdminCharacterDto> Characters,
    List<DrydockAdminRevisionDto> Revisions,
    List<DrydockAdminAuditDto> Timeline,
    List<DrydockAdminNoteDto> Notes,
    DrydockAdminEscrowDto? Escrow,
    DrydockAdminSaleDto? LastSale,
    List<DrydockAdminBerthDto> Berths,
    int ImpoundDefaultPercent);

[Serializable, NetSerializable]
public sealed record DrydockAdminPlayerViewDto(
    Guid UserId,
    string Name,
    bool Online,
    List<DrydockAdminCharacterDto> Characters,
    List<DrydockAdminShipDto> Ships,
    List<DrydockAdminBerthDto> Berths,
    List<DrydockAdminAuditDto> Timeline,
    int? HighlightBerth);

[Serializable, NetSerializable]
public sealed record DrydockAdminCharacterDto(int? Slot, string? Name, int ShipCount, bool Deleted);

[Serializable, NetSerializable]
public sealed record DrydockAdminNoteDto(DateTime At, Guid? AuthorUserId, string? AuthorName, int? RoundId, string Text);

[Serializable, NetSerializable]
public sealed record DrydockAdminShipDto(
    Guid ShipGuid,
    string Name,
    Guid OwnerUserId,
    string? OwnerName,
    string State,
    string? SizeClass,
    string? VesselProto,
    int? BerthId,
    int? LastBerthId,
    int? CheckedOutRoundId,
    DateTime StateChangedAt,
    int CurrentRevision,
    // A grid carrying this hull's id exists in the current round. Restore is refused while true.
    bool LiveThisRound,
    DateTime? EscrowExpiresAt,
    // Meaningful only while Impounded; otherwise the last impound's residue.
    int ImpoundFee = 0,
    string? ImpoundReason = null,
    bool ImpoundRedeemable = false,
    int? LastSalePrice = null,
    // The character slot, or null when every character of the owner sees the ship.
    int? CharacterIndex = null);

[Serializable, NetSerializable]
public sealed record DrydockAdminRevisionDto(
    int Revision,
    string Kind,
    DateTime CreatedAt,
    int? RoundId,
    Guid? ActorUserId,
    string? ActorName,
    int SizeBytes,
    bool HasBlob,
    int? DerivedFromRevision,
    int? AppraisedValue);

[Serializable, NetSerializable]
public sealed record DrydockAdminAuditDto(
    long Id,
    DateTime At,
    string Action,
    Guid? ActorUserId,
    string? ActorName,
    Guid? SubjectUserId,
    string? SubjectName,
    int? Revision,
    int? BerthId,
    int? RoundId,
    string? Reason,
    // The name the ship had when the row was written.
    string? ShipName,
    Guid? ShipGuid = null,
    // The ship's or berth's owner now, for the player link. Null when neither still exists.
    Guid? OwnerUserId = null,
    string? OwnerName = null,
    // The ship's character now, when the ship still has a record. A null slot is Shared; a slot
    // with no name is a deleted character.
    bool HasCharacter = false,
    int? CharacterSlot = null,
    string? CharacterName = null);

[Serializable, NetSerializable]
public sealed record DrydockAdminBerthDto(
    int BerthId,
    string MaxSizeClass,
    string Kind,
    int PricePaid,
    Guid? OccupantShipGuid,
    string? OccupantName,
    string? OccupantSizeClass,
    string? OccupantState,
    int? OccupantCharacter = null,
    // The berth's own character, or null for a shared berth.
    int? CharacterIndex = null);

[Serializable, NetSerializable]
public sealed record DrydockAdminEscrowDto(
    long TransferId,
    Guid FromUserId,
    string? FromName,
    Guid ToUserId,
    string? ToName,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    // The recipient's berth it would land in if accepted now, or null when nothing of theirs fits.
    int? LandsInBerthId);

[Serializable, NetSerializable]
public sealed record DrydockAdminSaleDto(
    int Price,
    DateTime At,
    // The owner's current balance, or null when it could not be read.
    int? OwnerBalance);

[Serializable, NetSerializable]
public sealed class DrydockAdminSetCharacterMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public int? Slot { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Impounds a ship, from its berth or from the world.</summary>
[Serializable, NetSerializable]
public sealed class DrydockAdminImpoundMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }

    /// <summary>Shown to the owner and written to the timeline.</summary>
    public string? Reason { get; set; }

    /// <summary>Fee as a fixed amount.</summary>
    public int FeeAmount { get; set; }

    public bool Redeemable { get; set; } = true;
}

/// <summary>
/// Releases an impound into the ship's last berth if free, otherwise the smallest free berth that
/// fits.
/// </summary>
[Serializable, NetSerializable]
public sealed class DrydockAdminReleaseImpoundMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Adds a note to a ship's timeline.</summary>
[Serializable, NetSerializable]
public sealed class DrydockAdminAddNoteMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public string Text { get; set; } = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockAdminRestoreMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public int BerthId { get; set; }
    public string? Reason { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminRestoreFromSaleMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public int BerthId { get; set; }
    public bool TakeMoneyBack { get; set; }
    public string? Reason { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminCancelOfferMessage : EuiMessageBase
{
    public long TransferId { get; set; }
    public string? Reason { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminMoveMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }

    /// <summary>Null clears the berth a ship that's out is still shown in.</summary>
    public int? BerthId { get; set; }

    public string? Reason { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminGrantBerthMessage : EuiMessageBase
{
    public Guid OwnerUserId { get; set; }

    /// <summary>A ShipSizeClass name.</summary>
    public string MaxSizeClass { get; set; } = string.Empty;

    /// <summary>Character slot the berth is for, or null for shared.</summary>
    public int? CharacterIndex { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminDeleteBerthMessage : EuiMessageBase
{
    public int BerthId { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminPromoteRevisionMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public int Revision { get; set; }
    public string? Reason { get; set; }
}

[Serializable, NetSerializable]
public sealed class DrydockAdminDeleteShipMessage : EuiMessageBase
{
    public Guid ShipGuid { get; set; }
    public string? Reason { get; set; }
}
