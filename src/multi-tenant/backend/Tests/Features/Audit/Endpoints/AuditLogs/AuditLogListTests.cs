using System.Text.Json;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Audit.Endpoints.AuditLogs;

namespace Backend.Tests.Features.Audit.Endpoints.AuditLogs;

/// <summary>
/// Tests for the <see cref="AuditLogListEndpoint"/>: its permission, filters, search, order, validation and
/// export.
/// <see cref="AuditLogIsolationTests"/> covers whose entries it answers with.
/// </summary>
/// <remarks>
/// Each test's entries share a kind of its own, so no other entry of the log is ever counted. None is older
/// than the shortest retention period, whose tests delete what is.
/// </remarks>
public class AuditLogListTests(App app) : AuditTestsBase(app)
{
    private readonly string _kind = $"Example{Guid.NewGuid():N}";
    private readonly DateTime _start = DateTime.UtcNow.Date.AddDays(-5);

    [Fact]
    public async Task Reading_The_Log_Needs_Its_Permission()
    {
        var tenant = await CreateTenantAsync();
        var without = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.User_View, Allow.Settings_View));
        var with = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.AuditLog_View));
        await SignInAsAsync(without.Username, tenant.Id);

        var (refused, problem) = await Client.GETAsync<AuditLogListEndpoint, AuditLogListRequest, ProblemDetails>(new());

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        problem.Errors.Should().Contain(error => error.Code == ErrorCodes.PermissionDenied.Value);

        await SignInAsAsync(with.Username, tenant.Id);
        var (allowed, _) = await Client.GETAsync<AuditLogListEndpoint, AuditLogListRequest, AuditLogListResponse>(new());

        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_Entry_Carries_Everything_Recorded()
    {
        await SignInAsAdministratorAsync();
        var entry = Entry(0);
        entry.Action = AuditAction.SignInFailed;
        entry.EntityId = "42";
        entry.EntityName = "bob";
        entry.ActorId = Guid.NewGuid();
        entry.ActorName = "alice";
        entry.IpAddress = ClientAddress;
        entry.UserAgent = Browser;
        await AddAsync(entry);

        var item = (await ListAsync(new())).Items.Should().ContainSingle().Subject;

        item.Should().BeEquivalentTo(new
        {
            entry.Id, entry.CreatedAt, entry.Action, entry.EntityType, entry.EntityId, entry.EntityName,
            entry.ActorId, entry.ActorName, entry.IpAddress, entry.UserAgent
        });
        item.Changes.Should().BeNull();
    }

    /// <summary>
    /// Verifies the shape the web app reads: the changes are an object rather than text, a value keeps its JSON
    /// type, and what does not apply to a field is absent from it.
    /// </summary>
    [Fact]
    public async Task Changes_Are_A_Json_Object()
    {
        await SignInAsAdministratorAsync();
        var entry = Entry(0);
        entry.Changes = new AuditChanges
        {
            Reason = "wrongPassword",
            Fields =
            [
                AuditFieldChange.Value("smtpPort", 25, 587),
                AuditFieldChange.Withheld("smtpPassword"),
                AuditFieldChange.Names("roles", ["Editor"], [])
            ]
        }.ToJson();
        await AddAsync(entry);

        var body = await Client.GetStringAsync($"api/audit-logs?entityType={_kind}", TestContext.Current.CancellationToken);

        using var json = JsonDocument.Parse(body);
        var item = json.RootElement.GetProperty("items")[0];
        item.GetProperty("action").GetString().Should().Be("Created");
        item.GetProperty("changes").GetRawText().Should().Be(
            """{"fields":[{"name":"smtpPort","old":25,"new":587},{"name":"smtpPassword","hidden":true},{"name":"roles","added":["Editor"]}],"reason":"wrongPassword"}""");
    }

    [Fact]
    public async Task A_Date_Range_Includes_Its_Start_And_Not_Its_End()
    {
        await SignInAsAdministratorAsync();
        var entries = Enumerable.Range(0, 4).Select(hour => Entry(hour)).ToArray();
        await AddAsync(entries);

        var both = await ListAsync(new() { From = _start.AddHours(1), To = _start.AddHours(3) });
        var from = await ListAsync(new() { From = _start.AddHours(2) });
        var to = await ListAsync(new() { To = _start.AddHours(1) });

        IdsOf(both).Should().Equal(entries[2].Id, entries[1].Id);
        both.Total.Should().Be(2);
        IdsOf(from).Should().Equal(entries[3].Id, entries[2].Id);
        IdsOf(to).Should().Equal(entries[0].Id);
    }

    /// <summary>
    /// Verifies that a moment means the same however it is written: in UTC, with an offset, or with neither,
    /// which is taken as UTC and never as the server's own time.
    /// </summary>
    [Theory]
    [InlineData("T02:00:00.000Z")]
    [InlineData("T07:00:00%2B05:00")]
    [InlineData("T02:00:00")]
    public async Task A_Date_Is_Read_As_Utc(string time)
    {
        await SignInAsAdministratorAsync();
        var entries = Enumerable.Range(0, 4).Select(hour => Entry(hour)).ToArray();
        await AddAsync(entries);

        var body = await Client.GetStringAsync(
            $"api/audit-logs?entityType={_kind}&from={_start:yyyy-MM-dd}{time}", TestContext.Current.CancellationToken);

        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .Should().Equal(entries[3].Id, entries[2].Id);
    }

    [Fact]
    public async Task Each_Filter_Narrows_The_List()
    {
        await SignInAsAdministratorAsync();
        var actorId = Guid.NewGuid();
        AuditLog created = Entry(0), updated = Entry(1), other = Entry(2);
        updated.Action = AuditAction.Updated;
        created.EntityId = updated.EntityId = "1";
        other.EntityId = "2";
        other.ActorId = actorId;
        await AddAsync(created, updated, other);

        IdsOf(await ListAsync(new())).Should().Equal(other.Id, updated.Id, created.Id);
        IdsOf(await ListAsync(new() { Action = AuditAction.Updated })).Should().Equal(updated.Id);
        IdsOf(await ListAsync(new() { EntityId = "1" })).Should().Equal(updated.Id, created.Id);
        IdsOf(await ListAsync(new() { ActorId = actorId })).Should().Equal(other.Id);

        var none = await ListAsync(new() { Action = AuditAction.Updated, ActorId = actorId });
        none.Items.Should().BeEmpty("filters narrow each other");
        none.Total.Should().Be(0);
        (await ListAsync(new() { EntityType = $"{_kind}X" })).Items.Should().BeEmpty("nothing is recorded under that kind");
    }

    [Fact]
    public async Task Search_Finds_The_Records_And_The_Actors_Name()
    {
        await SignInAsAdministratorAsync();
        AuditLog byRecord = Entry(0), byActor = Entry(1), neither = Entry(2);
        byRecord.EntityName = "Quarterly Report";
        byActor.ActorName = "reporter";
        neither.EntityName = "Invoice";
        await AddAsync(byRecord, byActor, neither);

        var found = await ListAsync(new() { Search = " REPORT " });

        IdsOf(found).Should().Equal(byActor.Id, byRecord.Id);
        found.Total.Should().Be(2);
    }

    /// <summary>Verifies that what is typed is looked for as it is, wildcards and the escape itself included.</summary>
    [Theory]
    [InlineData("a_b", "axb")]
    [InlineData("50%", "505")]
    [InlineData(@"c\d", "cd")]
    public async Task Search_Takes_Wildcards_Literally(string name, string lookalike)
    {
        await SignInAsAdministratorAsync();
        AuditLog exact = Entry(0), similar = Entry(1);
        exact.EntityName = name;
        similar.EntityName = lookalike;
        await AddAsync(exact, similar);

        IdsOf(await ListAsync(new() { Search = name })).Should().Equal(exact.Id);
    }

    [Fact]
    public async Task Newest_Come_First_Unless_The_Date_Is_Sorted_The_Other_Way()
    {
        await SignInAsAdministratorAsync();
        var entries = Enumerable.Range(0, 6).Select(i => Entry(i / 3)).ToArray();
        await AddAsync(entries);

        // PostgreSQL orders identifiers by their bytes, which is how their text sorts too.
        var newestFirst = entries.OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id.ToString(), StringComparer.Ordinal)
            .Select(entry => entry.Id).ToList();
        var paged = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var part = await ListAsync(new() { Page = page, PageSize = 2 });
            part.Total.Should().Be(6);
            paged.AddRange(IdsOf(part));
        }

        paged.Should().Equal(newestFirst, "equal times are settled by the identifier, so pages neither repeat nor skip");
        IdsOf(await ListAsync(new() { SortField = "createdAt", SortDirection = SortDirection.Desc })).Should().Equal(newestFirst);
        IdsOf(await ListAsync(new() { SortField = "createdAt", SortDirection = SortDirection.Asc })).Should().Equal(Enumerable.Reverse(newestFirst));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_Range_That_Does_Not_End_After_It_Starts_Is_Refused(int hours)
    {
        await SignInAsAdministratorAsync();

        var (response, problem) = await Client.GETAsync<AuditLogListEndpoint, AuditLogListRequest, ProblemDetails>(
            new() { From = _start, To = _start.AddHours(hours) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = problem.Errors.Should().ContainSingle().Subject;
        error.Name.Should().Be("to");
        error.Code.Should().Be(ErrorCodes.AuditLogDateRangeInvalid.Value);
        error.Reason.Should().Be("The end of the date range must be after its start.");
    }

    [Theory]
    [InlineData("sortField=EntityName")]
    [InlineData("sortField=ActorName")]
    [InlineData("action=Exploded")]
    [InlineData("action=999")]
    [InlineData("actorId=bob")]
    [InlineData("from=yesterday")]
    [InlineData("pageSize=101")]
    [InlineData("search=a%00b")]
    [InlineData("entityType=a%00b")]
    [InlineData("entityId=a%00b")]
    public async Task A_Request_It_Does_Not_Understand_Is_Refused(string query)
    {
        await SignInAsAdministratorAsync();

        var response = await Client.GetAsync($"api/audit-logs?{query}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("search", AuditConstants.EntityNameMaxLength)]
    [InlineData("entityType", AuditConstants.EntityTypeMaxLength)]
    [InlineData("entityId", AuditConstants.EntityIdMaxLength)]
    public async Task A_Text_Longer_Than_Its_Column_Is_Refused(string field, int maxLength)
    {
        await SignInAsAdministratorAsync();

        var longest = await Client.GetAsync($"api/audit-logs?{field}={new string('x', maxLength)}", TestContext.Current.CancellationToken);
        var longer = await Client.GetAsync($"api/audit-logs?{field}={new string('x', maxLength + 1)}", TestContext.Current.CancellationToken);

        longest.StatusCode.Should().Be(HttpStatusCode.OK);
        longer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// Verifies that an export stops at 10,000 entries, keeps the newest, and still says how many match, which
    /// is how the screen knows that some are missing.
    /// </summary>
    [Fact]
    public async Task An_Export_Holds_The_Newest_10000_And_The_Full_Total()
    {
        await SignInAsAdministratorAsync();
        await DbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO audit."AuditLogs" ("TenantId", "ActorIsPlatform", "Id", "CreatedAt", "Action", "EntityType")
            SELECT {TenantId}, false, gen_random_uuid(), {_start} + n * interval '1 second', 'Created', {_kind}
            FROM generate_series(1, 10001) AS n
            """, TestContext.Current.CancellationToken);

        var export = await ListAsync(new() { All = true });

        export.Items.Should().HaveCount(10_000);
        export.Total.Should().Be(10_001);
        export.Items[0].CreatedAt.Should().Be(_start.AddSeconds(10_001));
        export.Items[^1].CreatedAt.Should().Be(_start.AddSeconds(2), "only the oldest is left out");
    }

    /// <summary>An entry of this test's own kind, some hours after its start.</summary>
    private AuditLog Entry(int hours) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = _start.AddHours(hours),
        Action = AuditAction.Created,
        EntityType = _kind
    };

    private Task AddAsync(params AuditLog[] entries) => TenantScopedAsync(TenantId, async () =>
    {
        DbContext.AuditLogs.AddRange(entries);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    });

    /// <summary>Asks for this test's kind, unless the request names another.</summary>
    private async Task<AuditLogListResponse> ListAsync(AuditLogListRequest request)
    {
        request.EntityType ??= _kind;
        var (response, list) = await Client.GETAsync<AuditLogListEndpoint, AuditLogListRequest, AuditLogListResponse>(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return list;
    }

    private static IEnumerable<Guid> IdsOf(AuditLogListResponse list) => list.Items.Select(item => item.Id);
}
