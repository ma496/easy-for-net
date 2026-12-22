using Backend.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace Backend.Tests.Architect;

/// <summary>
/// Holds <see cref="CrossOriginAllowed"/> to what it is for: exempting an endpoint that reads no identity
/// from <see cref="CrossOriginRequestMiddleware"/>. An endpoint that needs a signed-in caller acts on the
/// cookie's session, which is exactly what the check protects, so it must never carry the marker.
/// </summary>
public class CrossOriginAllowedTests(App app) : AppTestsBase(app)
{
    /// <summary>Verifies every endpoint exempt from the cross-origin check admits anonymous callers.</summary>
    [Fact]
    public void Only_Anonymous_Endpoints_Are_Exempt_From_The_Cross_Origin_Check()
    {
        var exempt = App.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<CrossOriginAllowed>() is not null)
            .ToList();

        exempt.Should().NotBeEmpty("the CSP report endpoint carries the marker, so finding none means the lookup is broken");
        exempt.Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Select(endpoint => endpoint.DisplayName)
            .Should().BeEmpty("an endpoint that needs a signed-in caller must not be exempt from the cross-origin check");
    }
}
