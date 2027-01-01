using Backend.Features.Identity.Core.Entities;
using Backend.Features.Tenancy.Core;

namespace Backend.Tests.Features.Tenancy.Core;

/// <summary>
/// Tests for <see cref="ITenantMembershipService.AddNewAccountAsync"/> where the account creation it is given
/// fails, which no endpoint can be made to do.
/// </summary>
public class TenantNewAccountTests(App app) : TenancyTestsBase(app)
{
    [Fact]
    public async Task A_Creation_That_Fails_After_Storing_The_Account_Leaves_Nothing_Behind()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id);
        var username = $"u{Guid.NewGuid():N}";
        User NewAccount(Guid id) => new()
        {
            Id = id,
            Username = username,
            Email = $"{username}@example.com",
            UserRoles = [new UserRole { RoleId = roleId }]
        };

        var failing = async () => await MembershipService.AddNewAccountAsync(tenant.Id, [roleId], async userId =>
        {
            await UserService.CreateAsync(NewAccount(userId), TestUsers.DefaultPassword);
            // Left unsaved, to show that a later save does not store it either.
            DbContext.Users.Add(new User { Username = $"{username}x", Email = $"{username}x@example.com", PasswordHash = "x" });
            throw new InvalidOperationException("The creation failed.");
        }, cancellationToken);
        await failing.Should().ThrowAsync<InvalidOperationException>().WithMessage("The creation failed.");
        await DbContext.SaveChangesAsync(cancellationToken);

        (await DbContext.Users.AnyAsync(account => account.Username.StartsWith(username), cancellationToken)).Should().BeFalse();
        (await DbContext.UserRoles.AnyAsync(assignment => assignment.RoleId == roleId, cancellationToken)).Should().BeFalse();
        (await MembershipService.GetSeatsAsync(tenant.Id, cancellationToken)).Used.Should().Be(0);

        await MembershipService.AddNewAccountAsync(
            tenant.Id, [roleId], userId => UserService.CreateAsync(NewAccount(userId), TestUsers.DefaultPassword), cancellationToken);
        var retried = await DbContext.Users.SingleAsync(account => account.Username == username, cancellationToken);
        (await MembershipService.IsMemberAsync(tenant.Id, retried.Id, cancellationToken))
            .Should().BeTrue("the username and email address are free to use again");
    }
}
