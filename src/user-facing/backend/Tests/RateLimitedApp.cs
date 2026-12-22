using Backend.Tests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Backend.Tests;

/// <summary>
/// A second host of the application, with low rate limits and the account lockout on, for the tests that
/// need the limiter or the lockout to refuse. Its tests derive from <see cref="RateLimitedAppTestsBase"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Its own limiter.</b> Rate-limit state lives in the host's memory, so a separate host is the only
/// way to give these tests low limits without lowering them for the main suite, whose host
/// (<see cref="App"/>) keeps the Testing default of no effective limit. FastEndpoints caches one host
/// per fixture type, so this type is that separate host.
/// </para>
/// <para>
/// <b>The main suite's database, after the main suite.</b> It runs on the database <see cref="App"/>
/// already migrated and seeded, so it applies no migrations, clones no template, writes no test seed and
/// drops nothing at the end. The platform seeder still runs as this host starts, as on every start, and
/// it does more than fill gaps: it deletes permissions and feature values the code does not declare and
/// reconciles the administrator roles' grants - which would remove rows a test running at that moment had
/// just inserted (a test-only permission, a feature value for an unknown feature). So its collection
/// (<see cref="RateLimitedCollection"/>) disables parallelization, and xUnit runs such a collection only
/// after every parallel collection has finished, its classes one after another: this host starts, and
/// its tests run, with nothing else running.
/// </para>
/// <para>
/// <b>Limits.</b> The global limiter allows <see cref="GlobalPermitLimit"/> requests per partition in a
/// window of <see cref="WindowMinutes"/> minutes: low enough to exhaust in a test, and a window long
/// enough never to roll over in the middle of one. Named policies set their low figures here too, in
/// <see cref="ConfigureApp"/>, through <c>UseSetting</c> (configuration a test host sets in code, since
/// <c>appsettings.Testing.json</c> is not in source control); each stays at or below the global figure
/// it shares a request with, or the global limit would refuse first - except <c>public</c>, which the
/// global limit never counts, set above it to show exactly that.
/// </para>
/// <para>
/// <b>Partitions.</b> Every test exhausts a bucket of its own, so no test depends on another's requests:
/// a signed-in test acts as an account it created (<c>u:&lt;id&gt;</c>), and an anonymous one names an
/// address of its own (<see cref="TestClientAddressStartupFilter"/>; a request that names none gets a
/// new address, and so a bucket nobody else counts in). Never sign in here as a seeded account - every
/// test doing so would share its bucket.
/// </para>
/// <para>
/// <b>Database commands.</b> <see cref="DbCommandCounter"/> counts every command this host sends, so a
/// test can show a request path does no database work.
/// </para>
/// </remarks>
public sealed class RateLimitedApp : App
{
    /// <summary>The global limit, per partition and window, this host runs with.</summary>
    public const int GlobalPermitLimit = 20;

    /// <summary>The length of every window this host counts in, in minutes.</summary>
    public const int WindowMinutes = 60;

    /// <summary>The <c>auth-strict</c> limit, per address and window, this host runs with.</summary>
    public const int AuthStrictPermitLimit = 3;

    /// <summary>The <c>email-send</c> limit, per address and window, this host runs with.</summary>
    public const int EmailSendPermitLimit = 3;

    /// <summary>
    /// The per-email-address <c>email-send</c> limit, per address mailed and window, this host runs with
    /// (<c>Backend.Middleware.EmailAddressRateLimiter</c>).
    /// </summary>
    public const int EmailSendAddressPermitLimit = 2;

    /// <summary>The <c>export</c> limit, per caller and window, this host runs with.</summary>
    public const int ExportPermitLimit = 3;

    /// <summary>The <c>upload</c> bucket, per caller, this host runs with; it refills once an hour, so never during a test.</summary>
    public const int UploadTokenLimit = 3;

    /// <summary>
    /// The <c>public</c> limit, per address and window, this host runs with: above the global figure on
    /// purpose, since the public routes are counted by their policy alone and never by the global limit.
    /// </summary>
    public const int PublicPermitLimit = GlobalPermitLimit + 5;

    /// <summary>The <c>csp-report</c> limit, per address and window, this host runs with: below the global figure, so its own refusal is what is seen.</summary>
    public const int CspReportPermitLimit = 4;

    /// <summary>
    /// The account lockout's threshold this host runs with (<c>Auth:Lockout:Threshold</c>), which the main
    /// host leaves at the Testing default of no lockout. The lockout tests run here because this collection
    /// runs alone, so a burst they send is the only one the account sees.
    /// </summary>
    public const int LockoutThreshold = 5;

    /// <summary>The first lockout's length, in minutes, this host runs with.</summary>
    public const int LockoutFirstBackoffMinutes = 1;

    /// <summary>The longest lockout, in minutes, this host runs with.</summary>
    public const int LockoutMaxBackoffMinutes = 15;

    /// <summary>Nothing to restore: the database is the one <see cref="App"/> prepared.</summary>
    protected override ValueTask PreSetupAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// The Testing host <see cref="App"/> configures, with low limits and no migrations on start.
    /// </summary>
    protected override void ConfigureApp(IWebHostBuilder a)
    {
        base.ConfigureApp(a);
        a.UseSetting("Database:ApplyMigrationsOnStartup", "false");
        a.UseSetting("RateLimit:PermitLimit", Invariant(GlobalPermitLimit));
        a.UseSetting("RateLimit:WindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:AuthStrict:PermitLimit", Invariant(AuthStrictPermitLimit));
        a.UseSetting("RateLimit:AuthStrict:WindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:EmailSend:PermitLimit", Invariant(EmailSendPermitLimit));
        a.UseSetting("RateLimit:EmailSend:WindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:EmailSend:AddressPermitLimit", Invariant(EmailSendAddressPermitLimit));
        a.UseSetting("RateLimit:EmailSend:AddressWindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:Export:PermitLimit", Invariant(ExportPermitLimit));
        a.UseSetting("RateLimit:Export:WindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:Public:PermitLimit", Invariant(PublicPermitLimit));
        a.UseSetting("RateLimit:Public:WindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:CspReport:PermitLimit", Invariant(CspReportPermitLimit));
        a.UseSetting("RateLimit:CspReport:WindowMinutes", Invariant(WindowMinutes));
        a.UseSetting("RateLimit:Upload:TokenLimit", Invariant(UploadTokenLimit));
        a.UseSetting("RateLimit:Upload:TokensPerPeriod", Invariant(1));
        a.UseSetting("RateLimit:Upload:ReplenishmentPeriodSeconds", Invariant(WindowMinutes * 60));
        a.UseSetting("Auth:Lockout:Threshold", Invariant(LockoutThreshold));
        a.UseSetting("Auth:Lockout:FirstBackoffMinutes", Invariant(LockoutFirstBackoffMinutes));
        a.UseSetting("Auth:Lockout:MaxBackoffMinutes", Invariant(LockoutMaxBackoffMinutes));
    }

    /// <summary>
    /// The test doubles <see cref="App"/> registers, a client address for every request and a count of
    /// the database commands sent.
    /// </summary>
    protected override void ConfigureServices(IServiceCollection s)
    {
        base.ConfigureServices(s);
        s.AddTransient<IStartupFilter, TestClientAddressStartupFilter>();
        s.AddSingleton<DbCommandCounter>();
        s.AddSingleton<IInterceptor>(provider => provider.GetRequiredService<DbCommandCounter>());
    }

    private static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Nothing to seed: <see cref="App"/> seeded the database this host shares.</summary>
    protected override ValueTask SetupAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// Removes what this host's tests uploaded and left behind, and leaves the database to
    /// <see cref="App"/>, which drops it when the run ends.
    /// </summary>
    protected override async ValueTask TearDownAsync() => await DeleteLeftoverUploadsAsync();
}

/// <summary>
/// The collection every test on <see cref="RateLimitedApp"/> belongs to, which builds that host once.
/// It disables parallelization, so xUnit runs it after every parallel collection has finished, its
/// classes one after another - see <see cref="RateLimitedApp"/> for why.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RateLimitedCollection : ICollectionFixture<RateLimitedApp>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "RateLimited";
}
