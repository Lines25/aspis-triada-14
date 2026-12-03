using System;
using Robust.Shared.Serialization;

namespace Content.Shared._Aspis.Organizations;

[Serializable, NetSerializable]
public enum AspisDefenceRelayVisuals : byte
{
    Active
}

[Serializable, NetSerializable]
public enum AspisDefenceRelayVisualLayers : byte
{
    Indicator
}
