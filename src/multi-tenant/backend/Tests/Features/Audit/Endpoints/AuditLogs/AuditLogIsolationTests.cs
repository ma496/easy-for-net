using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Audit.Endpoints.AuditLogs;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Roles;

namespace Backend.Tests.Features.Audit.Endpoints.AuditLogs;

/// <summary>
/// Tests whose entries the <see cref="AuditLogListEndpoint"/> answers with, and that a tenant's log never
/// identifies a platform account by any route: the list, the export, the filters, the search or the total.
/// </summary>
public class AuditLogIsolationTests(App app) : AuditTestsBase(app)
{
    private readonly string _kind = $"Example{Guid.NewGuid():N}";
    private readonly DateTime _start = DateTime.UtcNow.Date.AddDays(-5);

    [Fact]
    public async Task A_Tenant_Sees_Its_Own_Entries_Alone()
    {
        await SignInAsAdministratorAsync();
        var other = await CreateTenantAsync();
        var own = await AddAsync(TenantId, Entry());
        await AddAsync(other.Id, Entry());
        await AddAsync(null, Entry());

        foreach (var all in new[] { false, true })
        {
            var list = await ListAsync(Client, new() { All = all });

            IdsOf(list).Should().Equal(own.Id);
            list.Total.Should().Be(1);
        }
    }

    [Fact]
    public async Task The_Platform_Sees_Its_Own_Entries_And_No_Tenants()
    {
        var tenant = await CreateTenantAsync();
        await SetPlatformAdminAuthTokenAsync();
        await AddAsync(tenant.Id, Entry());
        var older = await AddAsync(null, Entry());
        var newer = await AddAsync(null, Entry(hours: 1));

        foreach (var all in new[] { false, true })
        {
            var list = await ListAsync(Client, new() { All = all });

            IdsOf(list).Should().Equal(newer.Id, older.Id);
            list.Total.Should().Be(2);
        }

        IdsOf(await ListAsync(Client, new() { SortField = "CreatedAt" })).Should().Equal(older.Id, newer.Id);
    }

    /// <summary>
    /// Verifies that the entry stays, says only that a platform account made it, and that neither the page nor
    /// the export holds anything of who that was.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Tenants_Log_Does_Not_Say_Which_Platform_Account_Acted(bool all)
    {
        await SignInAsAdministratorAsync();
        var byPlatform = await AddAsync(TenantId, PlatformEntry());
        var byMember = await AddAsync(TenantId, MemberEntry());

        var body = await Client.GetStringAsync($"api/audit-logs?entityType={_kind}&all={all}", TestContext.Current.CancellationToken);
        var items = (await ListAsync(Client, new() { All = all })).Items;

        body.Should().NotContain(byPlatform.ActorId.ToString()).And.NotContain(byPlatform.ActorName)
            .And.NotContain(byPlatform.IpAddress).And.NotContain(byPlatform.UserAgent);
        var withheld = items.Single(item => item.Id == byPlatform.Id);
        withheld.ActorWithheld.Should().BeTrue();
        withheld.ActorId.Should().BeNull();
        withheld.ActorName.Should().BeNull();
        withheld.IpAddress.Should().BeNull();
        withheld.UserAgent.Should().BeNull();
        withheld.EntityName.Should().Be(byPlatform.EntityName, "what was done is the tenant's to know");

        var shown = items.Single(item => item.Id == byMember.Id);
        shown.ActorWithheld.Should().BeFalse();
        shown.ActorId.Should().Be(byMember.ActorId);
        shown.ActorName.Should().Be(byMember.ActorName);
        shown.IpAddress.Should().Be(byMember.IpAddress);
        shown.UserAgent.Should().Be(byMember.UserAgent);
    }

    /// <summary>
    /// Verifies that guessing the account finds nothing, the total included, while the same questions about a
    /// member are answered.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Platform_Account_Cannot_Be_Guessed_By_Filter_Or_Search(bool all)
    {
        await SignInAsAdministratorAsync();
        var byPlatform = await AddAsync(TenantId, PlatformEntry());
        var byMember = await AddAsync(TenantId, MemberEntry());

        foreach (var guess in new AuditLogListRequest[]
                 {
                     new() { All = all, ActorId = byPlatform.ActorId },
                     new() { All = all, Search = byPlatform.ActorName },
                     new() { All = all, ActorId = byPlatform.ActorId, Search = byPlatform.EntityName }
                 })
        {
            var list = await ListAsync(Client, guess);
            list.Items.Should().BeEmpty();
            list.Total.Should().Be(0);
        }

        IdsOf(await ListAsync(Client, new() { All = all, ActorId = byMember.ActorId })).Should().Equal(byMember.Id);
        IdsOf(await ListAsync(Client, new() { All = all, Search = byMember.ActorName })).Should().Equal(byMember.Id);
        IdsOf(await ListAsync(Client, new() { All = all, Search = byPlatform.EntityName })).Should().Equal(byPlatform.Id);
    }

    [Fact]
    public async Task The_Platforms_Log_Names_Its_Own_Accounts()
    {
        await SetPlatformAdminAuthTokenAsync();
        var entry = await AddAsync(null, PlatformEntry());

        foreach (var request in new AuditLogListRequest[] { new(), new() { ActorId = entry.ActorId }, new() { Search = entry.ActorName } })
        {
            var item = (await ListAsync(Client, request)).Items.Should().ContainSingle().Subject;
            item.ActorWithheld.Should().BeFalse();
            item.ActorId.Should().Be(entry.ActorId);
            item.ActorName.Should().Be(entry.ActorName);
            item.IpAddress.Should().Be(entry.IpAddress);
            item.UserAgent.Should().Be(entry.UserAgent);
        }
    }

    /// <summary>
    /// Verifies with entries the application itself wrote that a platform account working in a tenant it is a
    /// member of leaves nothing there to know it by, whoever reads the log, that account included.
    /// </summary>
    [Fact]
    public async Task What_A_Platform_Member_Really_Does_Leaves_No_Trace_Of_Who_It_Was()
    {
        await SignInAsAdministratorAsync();
        var reader = Client;
        var platformAccount = await CreateAdministratorAsync(TenantId);
        await MarkAsPlatformAccountAsync(platformAccount.Id);
        using var platformClient = await ClientForAsync(platformAccount.Username, TenantId);
        var (created, role) = await platformClient.POSTAsync<RoleCreateEndpoint, RoleCreateRequest, RoleCreateResponse>(
            new() { Name = $"R{Guid.NewGuid():N}" });
        created.StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var client in new[] { reader, platformClient })
        {
            var (response, list) = await client.GETAsync<AuditLogListEndpoint, AuditLogListRequest, AuditLogListResponse>(new() { All = true });
            var body = await client.GetStringAsync("api/audit-logs?all=true", TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            list.Items.Should().ContainSingle(item => item.EntityType == nameof(Role) && item.EntityId == role.Id.ToString())
                .Which.ActorWithheld.Should().BeTrue();
            body.Should().NotContain(platformAccount.Id.ToString()).And.NotContain(platformAccount.Username)
                .And.NotContain(platformAccount.Email);
        }
    }

    private AuditLog Entry(int hours = 0) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = _start.AddHours(hours),
        Action = AuditAction.Updated,
        EntityType = _kind,
        EntityId = Guid.NewGuid().ToString(),
        EntityName = $"Record {Guid.NewGuid():N}"
    };

    private AuditLog PlatformEntry()
    {
        var entry = MemberEntry();
        entry.ActorIsPlatform = true;
        entry.IpAddress = "198.51.100.23";
        entry.UserAgent = "PlatformBrowser/1.0";
        return entry;
    }

    private AuditLog MemberEntry()
    {
        var entry = Entry();
        entry.ActorId = Guid.NewGuid();
        entry.ActorName = $"actor-{Guid.NewGuid():N}";
        entry.IpAddress = ClientAddress;
        entry.UserAgent = Browser;
        return entry;
    }

    /// <summary>Writes an entry to a tenant's log, or the platform's.</summary>
    private async Task<AuditLog> AddAsync(Guid? tenantId, AuditLog entry)
    {
        using var scope = tenantId is { } id ? TenantContext.BeginTenant(id) : TenantContext.BeginPlatformScope();
        DbContext.AuditLogs.Add(entry);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return entry;
    }

    /// <summary>Asks for this test's kind.</summary>
    private async Task<AuditLogListResponse> ListAsync(HttpClient client, AuditLogListRequest request)
    {
        request.EntityType = _kind;
        var (response, list) = await client.GETAsync<AuditLogListEndpoint, AuditLogListRequest, AuditLogListResponse>(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return list;
    }

    private static IEnumerable<Guid> IdsOf(AuditLogListResponse list) => list.Items.Select(item => item.Id);
}
