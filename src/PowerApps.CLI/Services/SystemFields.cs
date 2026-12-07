using System.Collections.Frozen;

namespace PowerApps.CLI.Services;

/// <summary>
/// The default Dataverse system fields that refdata-compare and refdata-migrate leave out
/// unless a table's includeFields names them explicitly.
/// </summary>
public static class SystemFields
{
    /// <summary>
    /// Default system fields, matched case-insensitively. Immutable.
    /// </summary>
    public static IReadOnlySet<string> Default { get; } = new[]
    {
        "createdby", "createdon", "createdonbehalfby",
        "modifiedby", "modifiedon", "modifiedonbehalfby",
        "ownerid", "owninguser", "owningteam", "owningbusinessunit",
        "versionnumber", "importsequencenumber", "overriddencreatedon",
        "timezoneruleversionnumber", "utcconversiontimezonecode"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
