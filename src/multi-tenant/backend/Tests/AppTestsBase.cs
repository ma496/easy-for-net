using System.Text.Json.Nodes;
using Backend.Features.FileManagement.Core;
using Backend.Features.FileManagement.Endpoints.Files;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Settings.Core;
using Backend.Features.Tenancy.Core;
using Backend.Tests.Fakes;

namespace Backend.Tests;

/// <summary>
/// Base class for all integration tests providing common setup, authentication, and helper methods.
/// </summary>
/// <remarks>
/// It derives from the plain <c>TestBase</c> rather than <c>TestBase&lt;App&gt;</c> because
/// <see cref="App"/> is an assembly fixture, not a class fixture - it is built once for the whole
/// run and handed to every test class's constructor. It carries no collection attribute either, so
/// xunit puts each test class in a collection of its own and runs them concurrently; a class that
/// has to be serialised against another names a collection for itself.
/// </remarks>
public abstract class AppTestsBase(App app) : TestBase
{
    protected readonly App App = app;

    private AsyncServiceScope _scope;
    private bool _scopeCreated;
    private HttpClient? _client;
    private readonly List<string> _uploadedFiles = [];

    /// <summary>
    /// The service scope this test acts in - one unit of work, like the one a request would open.
    /// </summary>
    /// <remarks>
    /// It is created on first use rather than in setup so that it cannot be missed by a derived class
    /// that overrides <c>SetupAsync</c> without calling this one. Resolving these services from the
    /// host's root provider instead would hand every test the same <see cref="AppDbContext"/> and the
    /// same <see cref="ITenantContext"/> - one change tracker for the whole run, and one mutable
    /// tenant scope that concurrent tests would take from each other.
    /// </remarks>
    private IServiceProvider Scoped
    {
        get
        {
            if (!_scopeCreated)
            {
                _scope = App.Services.CreateAsyncScope();
                _scopeCreated = true;
            }

            return _scope.ServiceProvider;
        }
    }

    /// <summary>
    /// Resolves a service in this test's scope.
    /// </summary>
    protected T Service<T>() where T : notnull => Scoped.GetRequiredService<T>();

    /// <summary>
    /// This test's own HTTP client. The bearer token set on it belongs to this test and is seen by
    /// no other, which is what lets test classes run at the same time.
    /// </summary>
    protected HttpClient Client => _client ??= App.CreateClient(new ClientOptions());

    protected AppDbContext DbContext => Service<AppDbContext>();

    /// <summary>
    /// The session store the host runs on. Under the Testing environment it is one in-memory store shared by
    /// the whole run, so a session minted by a request is visible here and one deleted here is gone for
    /// the request that follows.
    /// </summary>
    protected ISessionStore SessionStore => Service<ISessionStore>();

    /// <summary>
    /// The stored session an access token names, looked up by the token's own <c>sid</c> claim.
    /// </summary>
    /// <param name="accessToken">The access token a sign-in, refresh or switch issued.</param>
    /// <returns>The stored session, or <see langword="null"/> when it no longer exists.</returns>
    protected async Task<SessionRecord?> SessionOfAsync(string accessToken)
        => await SessionStore.GetAsync(
            TestsHelper.PayloadOf(accessToken)[ClaimConstants.SessionId].GetString()!,
            TestContext.Current.CancellationToken);

    /// <summary>
    /// The tenant scope the current unit of work acts in. Establishing one is what lets a test
    /// arrange tenant-scoped rows directly through <see cref="DbContext"/>, standing in for the
    /// scope a request would have opened.
    /// </summary>
    protected ITenantContext TenantContext => Service<ITenantContext>();

    /// <summary>
    /// Releases this test's client and scope. An override in a derived class must call this one.
    /// </summary>
    protected override async ValueTask TearDownAsync()
    {
        _client?.Dispose();

        await DeleteUploadedFilesAsync();

        if (_scopeCreated)
        {
            await _scope.DisposeAsync();
        }

        await base.TearDownAsync();
    }

    /// <summary>
    /// Records a file this test uploaded so that its content is removed from storage when the test
    /// tears down. Call it straight after the upload, before any assertion, so a failing test cleans
    /// up too; a response that carries no stored name (a refused upload) is ignored.
    /// </summary>
    /// <param name="uploaded">What the upload answered with.</param>
    /// <remarks>
    /// Storage is one directory under the host's content root, shared by every test and every run, so
    /// an upload that is not removed outlives the run. Only the content is removed: its
    /// <c>StoredFile</c> row goes with the database when the run ends. A file the test already deleted
    /// is fine, since <see cref="IStorageProvider.DeleteAsync"/> does nothing for a missing name.
    /// </remarks>
    protected void DeleteAfterTest(FileUploadResponse? uploaded)
    {
        if (!string.IsNullOrWhiteSpace(uploaded?.FileName))
        {
            _uploadedFiles.Add(uploaded.FileName);
        }
    }

    /// <summary>
    /// Removes the content of every file this test recorded with <see cref="DeleteAfterTest"/>.
    /// </summary>
    /// <remarks>
    /// A failure is reported rather than thrown: cleanup must not fail a test that passed, and whatever
    /// is left is removed by <see cref="App"/> when the run ends.
    /// </remarks>
    private async Task DeleteUploadedFilesAsync()
    {
        if (_uploadedFiles.Count == 0)
        {
            return;
        }

        var storageProvider = Service<IStorageProvider>();
        foreach (var fileName in _uploadedFiles)
        {
            try
            {
                await storageProvider.DeleteAsync(fileName);
            }
            catch (Exception exception)
            {
                Console.WriteLine($"The uploaded file {fileName} could not be deleted: {exception.Message}");
            }
        }

        _uploadedFiles.Clear();
    }

    /// <summary>
    /// Authenticates the HTTP client by setting a Bearer token obtained from the token endpoint,
    /// naming the tenant to sign in to when one is given. Sign-in resolves a tenant by itself only
    /// when exactly one active membership stands, and refuses an ordinary account holding none or
    /// several, so a tenant is named here whenever the account holds anything but one. With no
    /// arguments the caller is the bootstrap tenant's administrator, acting in that tenant.
    /// </summary>
    protected async Task SetAuthTokenAsync(string username = TestUsers.TenantAdminUsername, string? password = null, Guid? tenantId = null)
    {
        await TestsHelper.SetNewAuthTokenAsync(Client, username, password, await TenantIdentifierOfAsync(tenantId));
    }

    /// <summary>
    /// The url-safe identifier of a tenant named by its key, which is what sign-in takes. Tests hold
    /// the tenants they create by identity, so the translation happens here once rather than at every
    /// call site.
    /// </summary>
    /// <param name="tenantId">The tenant to name, or <see langword="null"/> to name none.</param>
    /// <returns>The tenant's identifier, or <see langword="null"/> when no tenant was named.</returns>
    protected async Task<string?> TenantIdentifierOfAsync(Guid? tenantId)
        => tenantId is { } id
            ? await DbContext.Tenants
                .AsNoTracking()
                .AcrossAllTenants()
                .Where(tenant => tenant.Id == id)
                .Select(tenant => tenant.Identifier)
                .SingleAsync(TestContext.Current.CancellationToken)
            : null;

    /// <summary>
    /// Authenticates the HTTP client as the seeded platform administrator. The account holds no
    /// membership, so its session acts in no tenant and reaches only what platform administration does.
    /// </summary>
    protected async Task SetPlatformAdminAuthTokenAsync()
    {
        await TestsHelper.SetNewAuthTokenAsync(Client, TestUsers.PlatformAdminUsername, TestUsers.PlatformAdminPassword);
    }

    /// <summary>
    /// Re-establishes the signed-in caller's session in the tenant named, leaving the client
    /// presenting the token that session issued. The account is unchanged - this is the same caller
    /// acting in another tenant, not a second sign-in.
    /// </summary>
    protected async Task SwitchTenantAsync(Guid tenantId)
    {
        await TestsHelper.SwitchTenantAsync(Client, tenantId);
    }

    /// <summary>
    /// Marks an account as belonging to the platform tier, which is what admits it to platform scope.
    /// It still enters a tenant only as a member of it. The tier is a column on the account
    /// rather than anything a role grants, so a test that wants a platform caller sets it here as well
    /// as assigning the platform-scoped role that carries the permissions.
    /// </summary>
    /// <param name="userId">The account to mark.</param>
    protected async Task MarkAsPlatformAccountAsync(Guid userId)
    {
        var account = await DbContext.Users.SingleAsync(candidate => candidate.Id == userId, TestContext.Current.CancellationToken);
        account.IsPlatform = true;
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// The names of the permissions the code-declared catalogue makes exercisable only in platform
    /// scope - the ones a tenant role may never hold and a session acting inside a tenant never
    /// carries. Permissions declared for both scopes are deliberately left out: they are exercisable
    /// in a tenant too, so finding one there proves nothing went wrong.
    /// </summary>
    protected IReadOnlyCollection<string> PlatformOnlyPermissionNames()
        => [.. Service<IPermissionDefinitionService>()
            .GetFlattenedPermissions()
            .Where(permission => permission.Scope == PermissionScope.Platform)
            .Select(permission => permission.Name)];

    /// <summary>
    /// Opens sign-up for every request <paramref name="client"/> sends, by overlaying the platform's
    /// <c>General</c> setting with <c>isSignupEnabled</c> on for that client's requests alone - never by
    /// writing the platform row, which every test running beside this one would see.
    /// </summary>
    /// <remarks>
    /// A client carries one overlay token, so a test that needs other platform <c>General</c> values for
    /// the same requests passes them in <paramref name="generalValues"/> and they are merged into it.
    /// </remarks>
    /// <param name="client">The client whose requests should see sign-up open.</param>
    /// <param name="generalValues">Further platform <c>General</c> overrides for the same requests.</param>
    /// <returns>The same client, for chaining.</returns>
    protected HttpClient AllowSignup(HttpClient client, JsonObject? generalValues = null)
    {
        var values = generalValues is null ? [] : (JsonObject)generalValues.DeepClone();
        values["isSignupEnabled"] = true;

        var token = Guid.NewGuid().ToString("N");
        Service<PlatformSettingOverlays>().ApplyForRequests(token, GeneralSettingsProvider.GeneralSettingName, values);
        client.DefaultRequestHeaders.Remove(PlatformSettingOverlays.RequestHeader);
        client.DefaultRequestHeaders.Add(PlatformSettingOverlays.RequestHeader, token);
        return client;
    }

    /// <summary>
    /// A visitor's client - no token, no cookie - whose requests see sign-up open (<see cref="AllowSignup"/>).
    /// </summary>
    protected HttpClient SignupVisitorClient()
        => AllowSignup(App.CreateClient(new ClientOptions { HandleCookies = false }));

    /// <summary>
    /// Clears the current authentication token from the HTTP client.
    /// </summary>
    protected void ClearAuthToken()
    {
        Client.DefaultRequestHeaders.Authorization = null;
    }

    /// <summary>
    /// Waits until <paramref name="request"/> is held up in the database by the transaction this test has open
    /// on <see cref="DbContext"/>, so what the test commits next lands after everything the request has read.
    /// </summary>
    /// <param name="request">The request expected to wait; finishing first fails the test.</param>
    /// <param name="requests">How many requests are to be waiting, for a test that queues several: one held up by another counts too.</param>
    /// <remarks>
    /// The wait is looked for from a connection of its own with no transaction open, because PostgreSQL's
    /// activity view can stay fixed inside one. Only this test's own transaction is asked about, so tests
    /// running beside it are never mistaken for the request.
    /// </remarks>
    protected async Task WaitUntilBlockedByThisTestAsync(Task request, int requests = 1)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        DbContext.Database.CurrentTransaction.Should().NotBeNull("only an open transaction holds a lock");
        var holder = await DbContext.Database
            .SqlQuery<int>($"""SELECT pg_backend_pid() AS "Value" """)
            .SingleAsync(cancellationToken);

        await using var scope = App.Services.CreateAsyncScope();
        var observer = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await observer
                   .SqlQuery<bool>($"""
                       WITH RECURSIVE waiting(pid) AS (
                           SELECT {holder}
                           UNION
                           SELECT activity.pid FROM pg_stat_activity activity
                           JOIN waiting ON waiting.pid = ANY (pg_blocking_pids(activity.pid))
                           WHERE activity.datname = current_database())
                       SELECT count(*) > {requests} AS "Value" FROM waiting
                       """)
                   .SingleAsync(cancellationToken))
        {
            request.IsCompleted.Should().BeFalse("the request has to wait for the lock this test holds");
            DateTime.UtcNow.Should().BeBefore(deadline, "the request should have reached the lock by now");
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }
    }

    /// <summary>
    /// Creates a new admin user with the specified credentials, assigning the Admin role.
    /// </summary>
    /// <remarks>
    /// The account is created inside the bootstrap tenant's scope, so the role it is granted is that
    /// tenant's administrator role - the one a caller acting there actually holds - and it joins the
    /// bootstrap tenant as its only membership, which keeps sign-in resolving an active tenant for it
    /// exactly as it does for every other seeded account.
    /// </remarks>
    /// <exception cref="Exception">Thrown when the admin role does not exist or the user already exists.</exception>
    protected async Task<User> CreateAdminUserAsync(string username, string password)
    {
        var userService = Service<IUserService>();
        var roleService = Service<IRoleService>();
        var user = await userService.GetByUsernameAsync(username);
        if (user == null)
        {
            using var bootstrapTenant = TenantContext.BeginTenant(TestTenants.BootstrapTenantId);

            user = await userService.CreateAsync(new User
            {
                SystemCreated = true,
                Username = username,
                Email = $"{username}@example.com"
            }, password);
            DbContext.TenantMemberships.Add(new() { UserId = user.Id });
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
            user.NormalizeProperties();
            // Assign admin role to the user
            var adminRole = await roleService.GetByNameAsync("Admin");
            if (adminRole == null)
            {
                throw new Exception("Admin role does not exist. Please ensure it is created before running the tests.");
            }
            await userService.AssignRoleAsync(user.Id, adminRole.Id);
            return user;
        }
        else
            throw new Exception($"Admin user ({username}) already exists. Please choose a different username.");
    }
}
