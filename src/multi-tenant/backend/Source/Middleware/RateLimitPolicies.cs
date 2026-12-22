using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Middleware;

/// <summary>
/// The API's rate limits: the global limit every request is counted in, and the named policies an
/// endpoint opts into with <c>Options(x =&gt; x.RequireRateLimiting(RateLimitPolicies.X))</c>.
/// </summary>
/// <remarks>
/// <para>
/// Every figure is read from configuration and falls back to the default written here. The global limit
/// reads <c>RateLimit:PermitLimit</c> and <c>RateLimit:WindowMinutes</c>; a policy reads the section
/// named after it in PascalCase (<c>RateLimit:AuthStrict:PermitLimit</c>, <c>RateLimit:CspReport:PermitLimit</c>, <c>RateLimit:Upload:TokenLimit</c>,
/// …), PascalCase rather than the policy's own name so the key can be written as an environment variable
/// (<c>RateLimit__AuthStrict__PermitLimit</c>) by any shell.
/// </para>
/// <para>
/// <b>Testing.</b> Under <c>Testing</c> every figure a configuration does not set is effectively no limit,
/// on purpose: permits are counted per identity, and a test suite is one identity making every request it
/// can as fast as it can. Held at the production figures, a suite fast enough to be worth having trips the
/// limiter and reports it as unrelated tests failing with 429. The default lives here rather than in
/// <c>appsettings.Testing.json</c> because that file is not in source control - it is written per machine
/// and per generated project - so a default set there would not be inherited by anybody.
/// </para>
/// <para>
/// <b>Global and named limits together.</b> ASP.NET counts a request in the global limiter <i>and</i> in
/// its endpoint's policy, so a policy can only be stricter than the global limit, never more generous.
/// The <see cref="Public"/> routes are the exception that needs to be more generous - the web server
/// fetches translations and the tenant host for every page it renders - so the global limiter skips them
/// and they are counted by their policy alone: a visitor who has spent their global allowance still gets
/// pages that render.
/// </para>
/// <para>
/// <b>Export.</b> The <c>export</c> limit (<see cref="ExportLimiterKey"/>) is not a policy and is not
/// opted into per endpoint: the global pre-processor
/// <see cref="Processors.ExportRateLimitProcessor"/> counts every bound request that is an
/// <see cref="IListRequestDto"/> asking for every row, against the limiter registered here as a keyed
/// singleton. Every list endpoint, present and future, is covered with no line of its own, and a paged
/// request of the same list is never counted.
/// </para>
/// <para>
/// <b>Email addresses.</b> The <c>email-send</c> policy counts the address a request came from; the address
/// it mails is counted by <see cref="EmailAddressRateLimiter"/>, registered here as a singleton and
/// asked by each mail-sending handler, with its own figures in the same section
/// (<c>RateLimit:EmailSend:AddressPermitLimit</c>, <c>RateLimit:EmailSend:AddressWindowMinutes</c>).
/// </para>
/// <para>
/// <b>Partitions.</b> Each limiter keeps its own partitions, so the same key in two of them is two
/// separate buckets and needs no policy prefix. Keys are <c>u:&lt;userId&gt;</c> or <c>ip:&lt;address&gt;</c>
/// (<see cref="RateLimitPartitionKey"/>); the global limiter's unlimited partition is keyed by the empty
/// string, which no such key can be.
/// </para>
/// </remarks>
public static class RateLimitPolicies
{
    /// <summary>Sign-in and every endpoint redeeming a one-time secret: 10 a minute per address.</summary>
    public const string AuthStrict = "auth-strict";

    /// <summary>
    /// Endpoints that send mail to an address the caller names: 10 per 15 minutes per address the request
    /// came from. Its per-email-address half - 3 per 15 minutes per address mailed, known or not - is
    /// <see cref="EmailAddressRateLimiter"/>, which each such handler asks once the body is read.
    /// </summary>
    public const string EmailSend = "email-send";

    /// <summary>File uploads: a token bucket of 30 per caller, refilled one token every 2 seconds (30 a minute).</summary>
    public const string Upload = "upload";

    /// <summary>
    /// The browser's Content-Security-Policy reports (<c>security/csp-report</c>): 30 a minute per address,
    /// inside the global limit. Each report is logged, so this is what keeps one address from flooding the log.
    /// </summary>
    public const string CspReport = "csp-report";

    /// <summary>
    /// <b>Not a policy</b> - nothing can opt into it with <c>RequireRateLimiting</c>: the service key of the
    /// <c>export</c> limiter, which counts list requests asking for every row (<c>all=true</c>), 5 a minute
    /// per caller. <see cref="Processors.ExportRateLimitProcessor"/> resolves it and applies it to every
    /// list endpoint.
    /// </summary>
    public const string ExportLimiterKey = "export";

    /// <summary>Anonymous reads the web server makes for every page: 600 a minute per address, and exempt from the global limit.</summary>
    public const string Public = "public";

    /// <summary>The configuration section every rate-limit figure lives under.</summary>
    public const string SectionName = "RateLimit";

    /// <summary>
    /// Registers the rate limiter - the global limit, the named policies and the coded 429 every refusal
    /// is answered with - the <c>export</c> limiter its pre-processor counts in (<see cref="ExportLimiterKey"/>),
    /// and the per-address <c>email-send</c> limiter (<see cref="EmailAddressRateLimiter"/>).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration holding the <c>RateLimit</c> section.</param>
    /// <param name="environment">The host environment; under <c>Testing</c> an unset figure is no limit.</param>
    /// <returns>The same service collection.</returns>
    /// <exception cref="InvalidOperationException">A configured figure is zero or negative.</exception>
    public static IServiceCollection AddAppRateLimiter(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var figures = new Figures(configuration.GetSection(SectionName), environment.IsEnvironment("Testing"));

        var global = figures.FixedWindow(null, permitLimit: 300, windowMinutes: 1);
        var authStrict = figures.FixedWindow("AuthStrict", permitLimit: 10, windowMinutes: 1);
        var emailSend = figures.FixedWindow("EmailSend", permitLimit: 10, windowMinutes: 15);
        var emailAddress = figures.FixedWindow("EmailSend", permitLimit: 3, windowMinutes: 15, keyPrefix: "Address");
        var export = figures.FixedWindow("Export", permitLimit: 5, windowMinutes: 1);
        var publicReads = figures.FixedWindow("Public", permitLimit: 600, windowMinutes: 1);
        var cspReport = figures.FixedWindow("CspReport", permitLimit: 30, windowMinutes: 1);
        var upload = figures.TokenBucket("Upload", tokenLimit: 30, tokensPerPeriod: 1, replenishmentPeriodSeconds: 2);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // A refusal is a coded error like any other - 429 `tooManyRequests`, localized, with Retry-After
            // when the limiter knows it - never an empty body the web app cannot explain.
            options.OnRejected = RateLimitRejection.OnRejectedAsync;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => HasPolicy(context, Public)
                ? RateLimitPartition.GetNoLimiter(string.Empty)
                : RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.For(context), _ => global()));

            options.AddPolicy(AuthStrict, context =>
                RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForAddress(context), _ => authStrict()));
            options.AddPolicy(EmailSend, context =>
                RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForAddress(context), _ => emailSend()));
            options.AddPolicy(CspReport, context =>
                RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForAddress(context), _ => cspReport()));
            options.AddPolicy(Upload, context =>
                RateLimitPartition.GetTokenBucketLimiter(RateLimitPartitionKey.For(context), _ => upload()));
            options.AddPolicy(Public, context =>
                RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.ForAddress(context), _ => publicReads()));
        });

        services.AddKeyedSingleton(ExportLimiterKey, (_, _) => PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(RateLimitPartitionKey.For(context), _ => export())));
        services.AddSingleton(_ => new EmailAddressRateLimiter(emailAddress));

        return services;
    }

    /// <summary>Whether the endpoint <paramref name="context"/> is routed to opted into <paramref name="policy"/>.</summary>
    private static bool HasPolicy(HttpContext context, string policy)
        => context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == policy;

    /// <summary>Reads a limiter's figures, each from configuration or else its default.</summary>
    private sealed class Figures(IConfigurationSection section, bool testing)
    {
        /// <summary>A fixed window's figures, each from configuration or else its default.</summary>
        /// <param name="policySection">The policy's section under <c>RateLimit</c>, or null for the global figures.</param>
        /// <param name="permitLimit">The default permits per window.</param>
        /// <param name="windowMinutes">The default window, in minutes.</param>
        /// <param name="keyPrefix">
        /// Prefixed to the key names, for a second limiter in the same section
        /// (<c>Address</c> reads <c>AddressPermitLimit</c> and <c>AddressWindowMinutes</c>).
        /// </param>
        public Func<FixedWindowRateLimiterOptions> FixedWindow(string? policySection, int permitLimit, double windowMinutes, string keyPrefix = "")
        {
            var source = policySection is null ? section : section.GetSection(policySection);
            var permits = Permits(source, keyPrefix + "PermitLimit", permitLimit);
            var window = TimeSpan.FromMinutes(Positive(source, keyPrefix + "WindowMinutes", windowMinutes));
            return () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            };
        }

        public Func<TokenBucketRateLimiterOptions> TokenBucket(string policySection, int tokenLimit, int tokensPerPeriod, double replenishmentPeriodSeconds)
        {
            var source = section.GetSection(policySection);
            var limit = Permits(source, "TokenLimit", tokenLimit);
            var perPeriod = Permits(source, "TokensPerPeriod", tokensPerPeriod);
            var period = TimeSpan.FromSeconds(Positive(source, "ReplenishmentPeriodSeconds", replenishmentPeriodSeconds));
            return () => new TokenBucketRateLimiterOptions
            {
                TokenLimit = limit,
                TokensPerPeriod = perPeriod,
                ReplenishmentPeriod = period,
                QueueLimit = 0,
                AutoReplenishment = true
            };
        }

        /// <summary>A count: the configured one, else no limit under Testing, else the default.</summary>
        private int Permits(IConfigurationSection source, string key, int defaultValue)
        {
            var value = source.GetValue<int?>(key) ?? (testing ? int.MaxValue : defaultValue);
            return value > 0
                ? value
                : throw new InvalidOperationException($"{source.Path}:{key} must be greater than zero.");
        }

        private static double Positive(IConfigurationSection source, string key, double defaultValue)
        {
            var value = source.GetValue<double?>(key) ?? defaultValue;
            return value > 0
                ? value
                : throw new InvalidOperationException($"{source.Path}:{key} must be greater than zero.");
        }
    }
}
