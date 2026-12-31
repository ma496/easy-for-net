using Backend.Features.Identity.Core;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Tests.Seeder;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for the <see cref="UserListEndpoint"/> covering listing, pagination, and filtering of users.
/// </summary>
public class UserListTests(App app) : UsersTestsBase(app)
{
    /// <summary>
    /// Verifies that listing users returns the created users.
    /// </summary>
    [Fact]
    public async Task List_Users()
    {
        await SetAuthTokenAsync();

        // The accounts carry a marker the list is searched by, since other tests add users at the same time.
        var marker = Guid.NewGuid().ToString("N")[..12];
        var faker = new Faker<UserCreateRequest>()
            .RuleFor(u => u.Username, f => marker + f.UniqueIndex)
            .RuleFor(u => u.Email, f => f.Internet.Email() + f.UniqueIndex)
            .RuleFor(u => u.Password, f => f.Internet.Password())
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => true)
            .RuleFor(u => u.Roles, f => [TestRoles.TestRoleId]);
        var requests = faker.Generate(3);
        var createdIds = new List<Guid>();
        foreach (var request in requests)
        {
            var (createRsp, createRes) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);
            createRsp.StatusCode.Should().Be(HttpStatusCode.OK);
            createdIds.Add(createRes.Id);
        }

        // Get list of users
        var (listRsp, listRes) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(
            new()
            {
                Page = 1,
                PageSize = 10,
                Search = marker
            });

        listRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        listRes.Items.Select(u => u.Id).Should().BeEquivalentTo(createdIds);
    }

    /// <summary>
    /// Verifies that pagination works correctly and returns different results for different pages.
    /// </summary>
    [Fact]
    public async Task List_Users_Pagination()
    {
        await SetAuthTokenAsync();

        // Other test classes create accounts at the same time, so the pages are taken over this test's
        // own accounts alone (found by a marker in their usernames); paging the whole table would let a
        // concurrent insert shift page 2 onto page 1's rows.
        var marker = $"pg{Guid.NewGuid():N}"[..14];
        var faker = new Faker<UserCreateRequest>()
            .RuleFor(u => u.Username, f => $"{marker}{f.UniqueIndex}")
            .RuleFor(u => u.Email, f => f.Internet.Email() + f.UniqueIndex)
            .RuleFor(u => u.Password, f => f.Internet.Password())
            .RuleFor(u => u.IsActive, f => true)
            .RuleFor(u => u.Roles, f => [TestRoles.TestRoleId]);
        var requests = faker.Generate(5);
        foreach (var request in requests)
        {
            var (createRsp, _) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);
            createRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Get first page with 2 users
        var (page1Rsp, page1Res) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(
            new()
            {
                Page = 1,
                PageSize = 2,
                Search = marker
            });

        page1Rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        page1Res.Total.Should().Be(5);
        page1Res.Items.Count.Should().Be(2);

        // Get second page
        var (page2Rsp, page2Res) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(
            new()
            {
                Page = 2,
                PageSize = 2,
                Search = marker
            });

        page2Rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        page2Res.Items.Count.Should().Be(2);
        page2Res.Items.Select(u => u.Id).Should().NotIntersectWith(page1Res.Items.Select(u => u.Id));
    }

    /// <summary>
    /// Verifies that filtering by <c>IsActive</c> flag returns only active users, inactive users, or all users when no filter is applied.
    /// </summary>
    [Fact]
    public async Task List_Users_FilterByIsActive()
    {
        await SetAuthTokenAsync();

        var roleService = Service<IRoleService>();
        var testRoleId = TestRoles.TestRoleId;

        // The accounts carry a marker the list is searched by, since other tests add users at the same time.
        var marker = Guid.NewGuid().ToString("N")[..12];

        // Create active users
        var activeFaker = new Faker<UserCreateRequest>()
            .RuleFor(u => u.Username, f => marker + f.UniqueIndex + "_active")
            .RuleFor(u => u.Email, f => f.Internet.Email() + f.UniqueIndex)
            .RuleFor(u => u.Password, f => f.Internet.Password())
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => true);
        var activeRequests = activeFaker.Generate(2);
        foreach (var request in activeRequests)
        {
            request.Roles = [testRoleId];
            var (createRsp, _) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);
            createRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Create inactive users
        var inactiveFaker = new Faker<UserCreateRequest>()
            .RuleFor(u => u.Username, f => marker + f.UniqueIndex + "_inactive")
            .RuleFor(u => u.Email, f => f.Internet.Email() + f.UniqueIndex)
            .RuleFor(u => u.Password, f => f.Internet.Password())
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => false);
        var inactiveRequests = inactiveFaker.Generate(2);
        foreach (var request in inactiveRequests)
        {
            request.Roles = [testRoleId];
            var (createRsp, _) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);
            createRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Get only active users
        var (activeRsp, activeRes) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(
            new()
            {
                Page = 1,
                PageSize = 10,
                Search = marker,
                IsActive = true
            });

        activeRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        activeRes.Items.Should().HaveCount(activeRequests.Count);
        activeRes.Items.Should().NotContain(x => !x.IsActive);

        // Get only inactive users
        var (inactiveRsp, inactiveRes) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(
            new()
            {
                Page = 1,
                PageSize = 10,
                Search = marker,
                IsActive = false
            });

        inactiveRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        inactiveRes.Items.Should().HaveCount(inactiveRequests.Count);
        inactiveRes.Items.Should().NotContain(x => x.IsActive);

        // Get all users (no filter)
        var (allRsp, allRes) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(
            new()
            {
                Page = 1,
                PageSize = 10,
                Search = marker
            });

        allRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        allRes.Items.Should().Contain(x => x.IsActive);
        allRes.Items.Should().Contain(x => !x.IsActive);
    }

}
