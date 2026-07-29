namespace AS9100.Api.Domain;

/// <summary>Type discriminator, set once at registration and immutable thereafter (spec §3.2).</summary>
public enum ItemType
{
    Document,
    Part,
}

/// <summary>Revision lifecycle states (spec §10).</summary>
public enum RevisionStatus
{
    Draft,
    UnderReview,
    Approved,
    Obsolete,
}

public static class ItemTypeExtensions
{
    /// <summary>ID prefix per spec §4.</summary>
    public static string Prefix(this ItemType itemType) => itemType switch
    {
        ItemType.Document => "DOC",
        ItemType.Part => "PRT",
        _ => throw new ArgumentOutOfRangeException(nameof(itemType), itemType, "Unknown item type."),
    };

    /// <summary><c>DOC-000123</c> / <c>PRT-000001</c>.</summary>
    public static string FormatControlledId(this ItemType itemType, int sequence) => $"{itemType.Prefix()}-{sequence:D6}";
}
