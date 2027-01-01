using AwesomeAssertions.Execution;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Users;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for <see cref="UserUpdateEndpoint"/> when somebody else changes the same account between the moment
/// the save reads it and the moment it writes.
/// </summary>
/// <remarks>
/// The test plays the other change: it holds the account's row, starts the save, waits until the save is held
/// up by that row, and only then commits. Each overlap therefore happens in the same order every time.
/// </remarks>
public class UserUpdateOverlapTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>
    /// Verifies that a save whose account's roles changed meanwhile is refused and stores nothing, whichever
    /// way the two changes cross. Each letter is one role.
    /// </summary>
    /// <param name="held">The roles the account holds when both changes begin.</param>
    /// <param name="committed">The roles the other change leaves it with.</param>
    /// <param name="saved">The roles the save asks for.</param>
    [Theory]
    [InlineData("A", "AB", "AC")] // each adds a role of its own
    [InlineData("AB", "A", "A")] // both remove the same role
    [InlineData("A", "AB", "AB")] // both add the same role
    [InlineData("AB", "A", "AB")] // the other change removes a role the save keeps
    public async Task A_Save_Overlapping_Another_Role_Change_Is_Refused_Whole(string held, string committed, string saved)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var roles = new Dictionary<char, Guid>
        {
            ['A'] = await CreateRoleAsync(),
            ['B'] = await CreateRoleAsync(),
            ['C'] = await CreateRoleAsync()
        };
        Guid[] RoleIds(string letters) => [.. letters.Select(letter => roles[letter])];
        var administrator = await AdministratorAsync();
        var target = await CreateUserAsync(RoleIds(held));
        var session = await SessionForAsync(target.Username);

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await LockAccountAsync(target.Id);
        var update = administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
            new() { Id = target.Id, FirstName = "Renamed", IsActive = false, Roles = [.. RoleIds(saved)] });
        await WaitUntilBlockedByThisTestAsync(update);
        await ReplaceRolesAsync(target.Id, RoleIds(committed));
        await transaction.CommitAsync(cancellationToken);
        var (response, problem) = await update;

        var stored = await StoredAsync(target.Id);
        using (new AssertionScope())
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            problem?.Errors.Select(error => error.Code).Should().Equal(ErrorCodes.ConcurrentModification.Value);
            stored.UserRoles.Select(userRole => userRole.RoleId).Should().BeEquivalentTo(RoleIds(committed),
                "the change that committed first stands as it was made");
            stored.FirstName.Should().BeNull("a refused save stores nothing");
            stored.IsActive.Should().BeTrue("a refused save stores nothing");
        }

        await AssertAliveAsync(session);
    }

    /// <summary>
    /// Verifies that saving an account somebody deletes meanwhile answers as for an account that does not exist.
    /// </summary>
    [Fact]
    public async Task A_Save_Of_An_Account_Deleted_Meanwhile_Is_Answered_As_Missing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var roleId = await CreateRoleAsync();
        var administrator = await AdministratorAsync();
        var target = await CreateUserAsync(roleId);

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await UserService.DeleteAsync(target);
        var update = administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
            new() { Id = target.Id, FirstName = "Renamed", IsActive = true, Roles = [roleId] });
        await WaitUntilBlockedByThisTestAsync(update);
        await transaction.CommitAsync(cancellationToken);

        (await update).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Verifies that a save which did not touch the active state leaves a deactivation made meanwhile in place.
    /// </summary>
    [Fact]
    public async Task A_Save_Overlapping_A_Deactivation_Does_Not_Reactivate_The_Account()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var roleId = await CreateRoleAsync();
        var administrator = await AdministratorAsync();
        var target = await CreateUserAsync(roleId);

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        target.IsActive = false;
        await UserService.UpdateAsync(target);
        var update = administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
            new() { Id = target.Id, FirstName = "Renamed", IsActive = true, Roles = [roleId] });
        await WaitUntilBlockedByThisTestAsync(update);
        await transaction.CommitAsync(cancellationToken);

        (await update).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await StoredAsync(target.Id);
        stored.FirstName.Should().Be("Renamed");
        stored.IsActive.Should().BeFalse("the account was active when the save read it, so the save changed nothing there");
    }

    /// <summary>An administrator of this test's own, allowed to change and delete accounts.</summary>
    private async Task<HttpClient> AdministratorAsync()
        => await ClientForAsync((await CreateUserAsync(await CreateRoleAsync(Allow.User_Update, Allow.User_Delete))).Username);

    /// <summary>Holds the account's row until this test's transaction ends.</summary>
    private async Task LockAccountAsync(Guid userId)
        => await DbContext.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM identity."Users" WHERE "Id" = {userId} FOR UPDATE""", TestContext.Current.CancellationToken);

    /// <summary>Leaves the account holding exactly the roles named, in this test's transaction.</summary>
    private async Task ReplaceRolesAsync(Guid userId, Guid[] roleIds)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await DbContext.UserRoles
            .Where(userRole => userRole.UserId == userId && !roleIds.Contains(userRole.RoleId))
            .ExecuteDeleteAsync(cancellationToken);
        var kept = await DbContext.UserRoles
            .Where(userRole => userRole.UserId == userId)
            .Select(userRole => userRole.RoleId)
            .ToListAsync(cancellationToken);
        DbContext.UserRoles.AddRange(roleIds.Except(kept).Select(roleId => new UserRole { UserId = userId, RoleId = roleId }));
        await DbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<User> StoredAsync(Guid userId)
        => await DbContext.Users
            .AsNoTracking()
            .Include(user => user.UserRoles)
            .SingleAsync(user => user.Id == userId, TestContext.Current.CancellationToken);
}
