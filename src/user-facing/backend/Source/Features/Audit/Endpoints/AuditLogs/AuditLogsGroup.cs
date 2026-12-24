namespace Backend.Features.Audit.Endpoints.AuditLogs;

/// <summary>
/// This route group that prefixes all audit log endpoints with the <c>audit-logs</c> segment.
/// </summary>
sealed class AuditLogsGroup : Group
{
    public AuditLogsGroup()
    {
        Configure("audit-logs", ep => {});
    }
}
