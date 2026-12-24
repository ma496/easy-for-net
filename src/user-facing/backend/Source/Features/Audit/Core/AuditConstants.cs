namespace Backend.Features.Audit.Core;

/// <summary>
/// The column lengths of the <c>Audit</c> slice. Text copied into an entry is cut to them.
/// </summary>
public static class AuditConstants
{
    public const int ActionMaxLength = 64;
    public const int EntityTypeMaxLength = 128;
    public const int EntityIdMaxLength = 128;
    public const int EntityNameMaxLength = 256;
    public const int ActorNameMaxLength = 256;
    public const int IpAddressMaxLength = 64;
    public const int UserAgentMaxLength = 512;

    /// <summary>The kind of an event about an account: the name of its entity type, which this slice may not refer to.</summary>
    public const string AccountEntityType = "User";

    /// <summary>What stands between the parts of a record's name when it takes several.</summary>
    public const string EntityNameSeparator = " | ";
}
