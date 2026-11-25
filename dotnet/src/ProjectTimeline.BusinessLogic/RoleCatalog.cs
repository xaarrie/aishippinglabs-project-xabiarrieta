namespace ProjectTimeline.BusinessLogic;

/// <summary>Lists the user role codes that can be selected.</summary>
public static class RoleCatalog
{
    /// <summary>The allowed selections, compared with ordinal case-sensitive equality.</summary>
    public static IReadOnlySet<string> SelectableCodes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Admin", "Consultant"
    };
}
