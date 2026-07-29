namespace AS9100.Api.Domain;

/// <summary>
/// Monotonic revision labels (spec §3.5). The spec writes them as A, B, C…; we use bijective
/// base-26 so the sequence keeps going past Z (Z → AA → AB …) instead of running out at 26
/// revisions. Labels are strictly increasing per item and never reused.
/// </summary>
public static class RevisionLabel
{
    public const string First = "A";

    /// <summary>The label following <paramref name="previous"/>; <c>"A"</c> when there is none.</summary>
    public static string Next(string? previous) =>
        string.IsNullOrEmpty(previous) ? First : FromOrdinal(ToOrdinal(previous) + 1);

    /// <summary>1-based position of a label, so labels can be compared and sorted.</summary>
    public static int ToOrdinal(string label)
    {
        if (string.IsNullOrEmpty(label))
            throw new ArgumentException("Revision label must not be empty.", nameof(label));

        var ordinal = 0;
        foreach (var character in label)
        {
            if (character is < 'A' or > 'Z')
                throw new ArgumentException($"Revision label '{label}' must be uppercase A-Z.", nameof(label));

            ordinal = (ordinal * 26) + (character - 'A' + 1);
        }

        return ordinal;
    }

    public static string FromOrdinal(int ordinal)
    {
        if (ordinal < 1)
            throw new ArgumentOutOfRangeException(nameof(ordinal), ordinal, "Revision ordinals are 1-based.");

        var buffer = new Stack<char>();
        while (ordinal > 0)
        {
            ordinal--;
            buffer.Push((char)('A' + (ordinal % 26)));
            ordinal /= 26;
        }

        return new string([.. buffer]);
    }
}
