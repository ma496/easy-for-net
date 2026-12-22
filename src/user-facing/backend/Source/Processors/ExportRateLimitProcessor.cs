using System.Threading.RateLimiting;
using Backend.Middleware;

namespace Backend.Processors;

/// <summary>
/// Global FastEndpoints pre-processor that counts every list request asking for every row
/// (<see cref="IListRequestDto.All"/>) against the <c>export</c> limit, per
/// caller, and refuses one past it with the same 429 <c>tooManyRequests</c> the rate limiter answers.
/// </summary>
/// <remarks>
/// <para>
/// It is a pre-processor rather than an endpoint policy for two reasons. Every list endpoint is covered,
/// present and future, with no line of its own, and an endpoint keeps its one policy slot for something
/// else. And it reads the <i>bound</i> request: FastEndpoints binds <c>all</c> from the query string or a
/// JSON body alike, so a limiter in the middleware reading only the query string could be stepped around
/// by sending the flag in a body. A paged request of the same list is never counted.
/// </para>
/// <para>
/// The limiter is the keyed singleton <see cref="RateLimitPolicies.AddAppRateLimiter"/> registers under
/// <see cref="RateLimitPolicies.ExportLimiterKey"/>, resolved from the request's services because a global
/// processor is built once. A refusal does no database work (<see cref="RateLimitRejection.RefuseAsync"/>),
/// and the response is marked started whatever the write did, so FastEndpoints never runs the handler.
/// </para>
/// </remarks>
public sealed class ExportRateLimitProcessor : IGlobalPreProcessor
{
    /// <summary>
    /// Counts the request when it asks for every row, and answers 429 when the caller's allowance is spent.
    /// </summary>
    public async Task PreProcessAsync(IPreProcessorContext context, CancellationToken ct)
    {
        if (context.Request is not IListRequestDto { All: true } || context.HttpContext.ResponseStarted())
        {
            return;
        }

        var limiter = context.HttpContext.RequestServices
            .GetRequiredKeyedService<PartitionedRateLimiter<HttpContext>>(RateLimitPolicies.ExportLimiterKey);
        using var lease = limiter.AttemptAcquire(context.HttpContext);
        if (lease.IsAcquired)
        {
            return;
        }

        // Marks the response started whatever the write did, so FastEndpoints never runs the handler of a
        // refused export - not even when the body could not be written.
        await RateLimitRejection.RefuseAsync(context.HttpContext, lease, ct);
    }
}
