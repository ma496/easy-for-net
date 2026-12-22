using Backend.Features.Localization.Core;
using Backend.Middleware;

namespace Backend.Features.Localization.Endpoints.Localization;

/// <summary>
/// This endpoint that handles <c>GET /localization/resources/changes</c>, a server-sent-events stream
/// telling a development web app that the shipped locale files changed, so it can fetch
/// <c>resources/{culture}</c> again without a reload. It exists only while the resource store reloads
/// from the source folder (Development); everywhere else - Production, Testing - it answers 404.
/// </summary>
/// <remarks>
/// Anonymous, like <c>resources/{culture}</c>, and the same for every caller: the stream carries the
/// shipped content's version and nothing about the caller, its tenant or its overrides. Left out of the
/// OpenAPI document, since it is a development aid rather than part of the API. The literal route
/// outranks <c>resources/{culture}</c>, so no culture is ever named <c>changes</c>.
/// </remarks>
sealed class ResourceChangesEndpoint(ILocalizationResourceStore resourceStore, IHostApplicationLifetime lifetime)
    : EndpointWithoutRequest
{
    public override void Configure()
    {
        Get("resources/changes");
        Group<LocalizationGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.Public));
        AllowAnonymous();
        Description(builder => builder.ExcludeFromDescription());
    }

    public override async Task HandleAsync(CancellationToken cancellationToken)
    {
        if (resourceStore is not ILocalizationResourceChanges changes)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        // The stream writes the response itself; marking it started tells FastEndpoints not to send one.
        HttpContext.MarkResponseStart();
        await new LocalizationChangeStream(changes).WriteAsync(HttpContext.Response, cancellationToken, lifetime.ApplicationStopping);
    }
}
