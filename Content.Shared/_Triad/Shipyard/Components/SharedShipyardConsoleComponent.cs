using Content.Shared.Whitelist;
using Content.Shared._NF.Shipyard.BUI;
using Robust.Shared.Prototypes;
using Robust.Shared.Audio;
using Content.Shared.Paper;

namespace Content.Shared._NF.Shipyard.Components;

public sealed partial class ShipyardConsoleComponent
{
    [DataField]
    public bool ShowRenameButton = false;

    /// <summary>Who can use this console's drydock?</summary>
    [DataField]
    public EntityWhitelist? ShipSaveWhitelist;

    /// <summary>Who is barred from this console's drydock?</summary>
    [DataField]
    public EntityWhitelist? ShipSaveBlacklist;

    [DataField]
    public EntProtoId<PaperComponent> TaxReportPaper = "PaperTfaTaxReport";

    [DataField]
    public LocId TaxReportLoc = "tfa-paper-ship-tax-text";

    /// <summary>Tax taken from the sale value of items deleted by ship cleaning. 0.35 is 35%.</summary>
    [DataField]
    public float CleanSaleTaxCoefficient = 0.35f;

    [DataField]
    public SoundSpecifier TaxReportPrintSound = new SoundPathSpecifier("/Audio/Machines/printer.ogg");

    /// <summary>
    /// This is so different players can't see your drydock tab or imports
    /// </summary>
    public Dictionary<EntityUid, DrydockViewer> DrydockViewers = new();

    /// <summary>Progress of the store or retrieve running here, or null.</summary>
    public int? DrydockProgressPercent;

    /// <summary>
    /// Whether an import is running on this console. Blocks a double press from importing one save
    /// twice.
    /// </summary>
    public bool ImportInProgress;
}

/// <summary>One player's drydock data at a shipyard console.</summary>
public sealed class DrydockViewer
{
    public DrydockTabState Tab = DrydockTabState.Empty;

    /// <summary>
    /// Account and character the tab was read for, so a purchase never checks limits against a
    /// stale read.
    /// </summary>
    public (Guid Account, int? Character)? For;

    /// <summary>Legacy saves this player can import.</summary>
    public List<DrydockImportShipInfo> Importables = new();

    /// <summary>
    /// The saves behind the import list, keyed by the client's file id. An import must name one of
    /// these and match its hash, so a client can't swap in other bytes.
    /// </summary>
    public Dictionary<string, Events.DrydockImportCandidate> OfferedImports = new();

    /// <summary>Account the import list was built for.</summary>
    public Guid? ImportOfferAccount;

    /// <summary>Bumped by every refresh, so one that finishes after a newer one is dropped.</summary>
    public int Generation;
}
