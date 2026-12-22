namespace Backend.Features.Security.Endpoints.Security;

/// <summary>
/// This route group that prefixes the browser-facing security endpoints with the <c>security</c> segment.
/// </summary>
sealed class SecurityGroup : Group
{
    public SecurityGroup()
    {
        Configure("security", ep => {});
    }
}
