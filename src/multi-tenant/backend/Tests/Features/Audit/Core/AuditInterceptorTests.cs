using System.Text.Json.Nodes;
using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core.Entities;
using Microsoft.AspNetCore.Http;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Audit.Core;

/// <summary>
/// Tests that the entries of a save share its fate - failed, repeated or rolled back - and what is kept
/// of a value.
/// </summary>
public class AuditInterceptorTests(App app) : AuditTestsBase(app)
{
    [Fact]
    public async Task Saving_Again_After_A_Failed_Save_Records_Only_What_Was_Saved()
    {
        var actor = await SignInAsAdministratorAsync();
        var existing = await CreateRoleAsync();
        using var request = BeginRequest(actor);
        var refused = NewRole(existing.Name);
        DbContext.Roles.Add(refused);

        await FluentActions.Awaiting(SaveAsync).Should().ThrowAsync<DbUpdateException>();
        DbContext.ChangeTracker.Entries<Backend.Features.Audit.Core.Entities.AuditLog>().Should().BeEmpty();

        // The same record, corrected.
        refused.Name = NewName();
        await SaveAsync();

        var entry = (await EntriesAsync<Role>(refused.Id)).Should().ContainSingle().Subject;
        entry.EntityName.Should().Be(refused.Name);

        // Another record, with the refused one given up.
        var abandoned = NewRole(existing.Name);
        DbContext.Roles.Add(abandoned);
        await FluentActions.Awaiting(SaveAsync).Should().ThrowAsync<DbUpdateException>();
        DbContext.Entry(abandoned).State = EntityState.Detached;
        var other = NewRole();
        DbContext.Roles.Add(other);
        await SaveAsync();

        (await EntriesAsync<Role>(abandoned.Id)).Should().BeEmpty();
        (await EntriesAsync<Role>(other.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_Save_Refused_Because_A_Row_Is_Gone_Leaves_Nothing_For_The_Next_One()
    {
        var actor = await SignInAsAdministratorAsync();
        var gone = await CreateRoleAsync();
        using var request = BeginRequest(actor);
        var tracked = await DbContext.Roles.SingleAsync(role => role.Id == gone.Id, TestContext.Current.CancellationToken);
        await DbContext.Roles.Where(role => role.Id == gone.Id).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        tracked.Description = "Changed after it was deleted";
        var other = NewRole();
        DbContext.Roles.Add(other);

        await FluentActions.Awaiting(SaveAsync).Should().ThrowAsync<DbUpdateConcurrencyException>();
        DbContext.ChangeTracker.Entries<Backend.Features.Audit.Core.Entities.AuditLog>().Should().BeEmpty();
        (await EntriesAsync<Role>(other.Id)).Should().BeEmpty();

        DbContext.Entry(tracked).State = EntityState.Detached;
        await SaveAsync();

        (await EntriesAsync<Role>(gone.Id)).Should().BeEmpty();
        (await EntriesAsync<Role>(other.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_Canceled_Save_Leaves_Nothing_For_The_Next_One()
    {
        var actor = await SignInAsAdministratorAsync();
        using var request = BeginRequest(actor);
        var role = NewRole();
        DbContext.Roles.Add(role);

        await FluentActions.Awaiting(() => DbContext.SaveChangesAsync(new CancellationToken(canceled: true)))
            .Should().ThrowAsync<OperationCanceledException>();
        await SaveAsync();

        (await EntriesAsync<Role>(role.Id)).Should().ContainSingle();
    }

    /// <summary>
    /// Verifies that an event names the first save that succeeds while it is open, and no other.
    /// </summary>
    [Fact]
    public async Task An_Event_Is_Recorded_By_The_First_Save_That_Succeeds()
    {
        var actor = await SignInAsAdministratorAsync();
        var member = await CreateMemberAsync();
        DbContext.ChangeTracker.Clear();
        using var request = BeginRequest(actor);
        var account = await DbContext.Users.SingleAsync(user => user.Id == member.Id, TestContext.Current.CancellationToken);

        using (Service<IAuditRecorder>().BeginEvent(account, AuditAction.EmailChangeRequested))
        {
            account.Email = actor.Email;
            await FluentActions.Awaiting(SaveAsync).Should().ThrowAsync<DbUpdateException>();
            account.Email = member.Email;
            account.PendingEmail = actor.Email;
            await SaveAsync();
            account.FirstName = "Bilal";
            await SaveAsync();
        }

        account.FirstName = "Ayesha";
        await SaveAsync();

        (await EntriesAsync<User>(member.Id)).Select(entry => entry.Action)
            .Should().Equal(AuditAction.EmailChangeRequested, AuditAction.Updated, AuditAction.Updated);
    }

    [Fact]
    public async Task Disposing_An_Event_Twice_Leaves_The_One_Opened_After_It()
    {
        var actor = await SignInAsAdministratorAsync();
        var member = await CreateMemberAsync();
        DbContext.ChangeTracker.Clear();
        using var request = BeginRequest(actor);
        var account = await DbContext.Users.SingleAsync(user => user.Id == member.Id, TestContext.Current.CancellationToken);
        var recorder = Service<IAuditRecorder>();

        var first = recorder.BeginEvent(account, AuditAction.EmailChangeRequested);
        first.Dispose();
        using (recorder.BeginEvent(account, AuditAction.PasswordChanged))
        {
            first.Dispose();
            account.FirstName = "Bilal";
            await SaveAsync();
        }

        (await EntriesAsync<User>(member.Id)).Should().ContainSingle().Which.Action.Should().Be(AuditAction.PasswordChanged);
    }

    [Fact]
    public async Task A_Rolled_Back_Transaction_Leaves_No_Entry()
    {
        var actor = await SignInAsAdministratorAsync();
        using var request = BeginRequest(actor);
        var role = NewRole();

        await using (var transaction = await DbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            DbContext.Roles.Add(role);
            await SaveAsync();
            (await EntriesAsync<Role>(role.Id)).Should().ContainSingle("the entry is written in the transaction the change is");
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }

        (await EntriesAsync<Role>(role.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Save_Repeated_Without_Accepting_The_First_Records_The_Change_Once()
    {
        var actor = await SignInAsAdministratorAsync();
        using var request = BeginRequest(actor);
        var role = NewRole();
        role.TenantId = TenantId;
        role.NormalizeProperties();
        DbContext.Roles.Add(role);

        await using (var transaction = await DbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            await DbContext.SaveChangesAsync(acceptAllChangesOnSuccess: false, TestContext.Current.CancellationToken);
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }

        await SaveAsync();

        (await EntriesAsync<Role>(role.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_Synchronous_Save_Is_Recorded_Too()
    {
        var actor = await SignInAsAdministratorAsync();
        using var request = BeginRequest(actor);
        var role = NewRole();
        DbContext.Roles.Add(role);

        DbContext.SaveChanges().Should().Be(1, "the count a save answers with is the caller's own rows");

        var entry = (await EntriesAsync<Role>(role.Id)).Should().ContainSingle().Subject;
        entry.ActorId.Should().Be(actor.Id);
        entry.IpAddress.Should().Be(ClientAddress);
        entry.UserAgent.Should().Be(Browser);
    }

    [Fact]
    public async Task Text_Longer_Than_Its_Column_Is_Cut_To_It()
    {
        var actor = await SignInAsAdministratorAsync();
        using var request = BeginRequest(actor);
        Service<IHttpContextAccessor>().HttpContext!.Request.Headers.UserAgent = new string('b', 5000);
        var role = NewRole(new string('n', 200) + Guid.NewGuid().ToString("N") + new string('n', 200));
        DbContext.Roles.Add(role);

        await SaveAsync();

        var entry = (await EntriesAsync<Role>(role.Id)).Should().ContainSingle().Subject;
        entry.EntityName.Should().Be(role.Name[..AuditConstants.EntityNameMaxLength]);
        entry.UserAgent.Should().HaveLength(AuditConstants.UserAgentMaxLength);
    }

    [Fact]
    public async Task Work_Outside_A_Request_Is_Not_Recorded()
    {
        await SignInAsAdministratorAsync();

        var role = await CreateRoleAsync(Allow.User_View);

        (await EntriesAsync<Role>(role.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Long_Value_Is_Cut_And_Marked()
    {
        var actor = await SignInAsAdministratorAsync();
        using var request = BeginRequest(actor);
        var role = NewRole();
        role.Description = new string('d', AuditFieldChange.ValueMaxLength + 1);
        DbContext.Roles.Add(role);
        await SaveAsync();

        role.Description = "short";
        await SaveAsync();

        var entries = await EntriesAsync<Role>(role.Id);
        var created = FieldsOf(entries[0]);
        created["description"].Cut.Should().BeTrue();
        created["description"].New!.GetValue<string>().Should().Be(new string('d', AuditFieldChange.ValueMaxLength));
        created["name"].Cut.Should().BeFalse();
        var updated = FieldsOf(entries[1])["description"];
        updated.Cut.Should().BeTrue();
        updated.Old!.GetValue<string>().Should().HaveLength(AuditFieldChange.ValueMaxLength);
        updated.New!.GetValue<string>().Should().Be("short");
    }

    [Fact]
    public void A_Cut_Never_Splits_A_Character_And_Covers_Long_Lists()
    {
        var emoji = AuditFieldChange.Value("text", null, new string('a', AuditFieldChange.ValueMaxLength - 1) + "\U0001F600");
        var list = AuditFieldChange.Value("list", null, new JsonArray([.. Enumerable.Range(0, 1000).Select(i => JsonValue.Create(i))]));

        emoji.New!.GetValue<string>().Should().Be(new string('a', AuditFieldChange.ValueMaxLength - 1));
        emoji.Cut.Should().BeTrue();
        list.New!.GetValue<string>().Should().StartWith("[0,1,2").And.HaveLength(AuditFieldChange.ValueMaxLength);
        list.Cut.Should().BeTrue();
    }

    [Fact]
    public void Members_That_Do_Not_Apply_Are_Absent_From_The_Json()
    {
        var changes = new AuditChanges
        {
            Fields =
            [
                AuditFieldChange.Value("isActive", true, false),
                AuditFieldChange.Withheld("passwordHash"),
                AuditFieldChange.Names("roles", ["B", "A"], [])
            ]
        };

        changes.ToJson().Should().Be(
            """{"fields":[{"name":"isActive","old":true,"new":false},{"name":"passwordHash","hidden":true},{"name":"roles","added":["A","B"]}]}""");
    }

    private static string NewName() => $"Role {Guid.NewGuid():N}";

    private static Role NewRole(string? name = null) => new() { Name = name ?? NewName() };

    private Task SaveAsync() => DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
}
