using Robust.Shared.Serialization;

namespace Content.Shared._NF.Shipyard.Events;

[Serializable, NetSerializable]
public sealed class DrydockImportCandidate
{
    public string FileId = string.Empty;

    public string Name = string.Empty;

    public int? Appraisal;

    /// <summary>Null when the file carries no signature at all, which is a legitimate state to offer.</summary>
    public byte[]? Signature;

    public byte[]? PublicKey;

    public DrydockImportCandidate(string fileId, string name, int? appraisal, byte[]? signature, byte[]? publicKey)
    {
        FileId = fileId;
        Name = name;
        Appraisal = appraisal;
        Signature = signature;
        PublicKey = publicKey;
    }
}

/// <summary>
/// Server msg for the import manifest
/// </summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleImportManifestRequestMessage : BoundUserInterfaceMessage;

/// <summary>
/// The client's inventory of local saves sent to the server
/// </summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleImportManifestMessage : BoundUserInterfaceMessage
{
    public readonly List<DrydockImportCandidate> Candidates;

    public ShipyardConsoleImportManifestMessage(List<DrydockImportCandidate> candidates)
    {
        Candidates = candidates;
    }
}

[Serializable, NetSerializable]
public sealed class ShipyardConsoleImportMessage : BoundUserInterfaceMessage
{
    public readonly string FileId;
    public readonly string YamlData;

    public ShipyardConsoleImportMessage(string fileId, string yamlData)
    {
        FileId = fileId;
        YamlData = yamlData;
    }
}
