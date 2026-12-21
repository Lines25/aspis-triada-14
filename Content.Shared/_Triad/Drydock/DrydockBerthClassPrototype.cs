using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.Drydock;

/// <summary>Price and limits for one berth size class. The id must match a ShipSizeClass name.</summary>
[Prototype]
public sealed partial class DrydockBerthClassPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>Purchase price. Upgrades charge the difference.</summary>
    [DataField(required: true)]
    public int Price;

    /// <summary>Most berths of this class one character can own. Null means no limit.</summary>
    [DataField]
    public int? MaxPerCharacter;
}
