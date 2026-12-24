namespace Content.Shared._Mono.Shipyard;

public sealed class ShipyardShuttlePurchaseEvent(EntityUid shuttle, EntityUid purchaser, bool shouldBuyBerth = false)
{
    public EntityUid Shuttle { get;  } = shuttle;
    public EntityUid Purchaser { get; } = purchaser;
    public bool ShouldBuyBerth = shouldBuyBerth;
}
