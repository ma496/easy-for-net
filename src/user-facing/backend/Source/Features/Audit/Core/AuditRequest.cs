using Backend.Features.Audit.Core.Entities;

namespace Backend.Features.Audit.Core;

/// <summary>What every entry takes from the request it is written in.</summary>
static class AuditRequest
{
    /// <summary>An entry holding where the request came from, and nothing yet about who or what.</summary>
    /// <param name="httpContext">The request being handled.</param>
    /// <param name="action">What the entry says happened.</param>
    /// <param name="createdAt">When it happened.</param>
    public static AuditLog NewEntry(HttpContext httpContext, AuditAction action, DateTime createdAt)
    {
        // The forwarded-headers middleware has already replaced a trusted proxy's address with the visitor's.
        var address = httpContext.Connection.RemoteIpAddress;

        return new AuditLog
        {
            CreatedAt = createdAt,
            Action = action,
            IpAddress = AuditText.ForColumn(
                (address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address)?.ToString(),
                AuditConstants.IpAddressMaxLength),
            UserAgent = AuditText.ForColumn(httpContext.Request.Headers.UserAgent.ToString(), AuditConstants.UserAgentMaxLength)
        };
    }
}
