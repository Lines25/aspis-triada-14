using Content.Shared._Triad.Drydock;

namespace Content.Shared.Chemistry.Reagent;

public sealed partial class ReagentPrototype
{
    /// <summary>
    /// Whether this reagent is taxed when inside of certain containers when being stored to the drydock.
    /// When null, there is no tax and this reagent is ignored.
    /// </summary>
    [DataField]
    public int? DrydockTaxFeePerUnit;

    /// <summary>
    /// The minimum amount of units that is needed for this reagent to be taxed
    /// </summary>
    [DataField]
    public float DrydockTaxMinQuantity = 2f;

    [DataField]
    public int DrydockMaxTaxFee = 40000; // TODO 80,000. Temp value for onboarding period

    [DataField]
    public DrydockTaxType DrydockTaxType = DrydockTaxType.UnsafeChemStorage;
}
