using System.Security.Claims;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core.Entities;
using Microsoft.AspNetCore.Http;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Base class for the audit suite: an administrator of its own, and ways to read what was recorded about
/// one record.
/// </summary>
/// <remarks>
/// Every assertion names a record the test created, so entries other test classes cause at the same
/// moment are never counted.
/// </remarks>
public abstract class AuditTestsBase(App app) : UsersTestsBase(app)
{
    /// <summary>The address a request made with <see cref="BeginRequest"/> comes from.</summary>
    protected const string ClientAddress = "203.0.113.7";

    /// <summary>The browser every request comes from.</summary>
    protected const string Browser = "AuditTests/1.0";

    /// <summary>
    /// Creates an administrator holding every permission, and signs the test's client in as that
    /// administrator, using <see cref="Browser"/>.
    /// </summary>
    /// <returns>The administrator.</returns>
    protected async Task<User> SignInAsAdministratorAsync()
    {
        var administrator = await CreateUserAsync(TestRoles.AdminRoleId);
        await SignInAsAsync(administrator.Username);

        Client.DefaultRequestHeaders.UserAgent.ParseAdd(Browser);
        return administrator;
    }

    /// <summary>Creates a role. Arranged outside a request, so not recorded.</summary>
    protected new async Task<Role> CreateRoleAsync(params string[] permissions)
    {
        var id = await base.CreateRoleAsync(permissions);
        return await DbContext.Roles.AsNoTracking().SingleAsync(role => role.Id == id, TestContext.Current.CancellationToken);
    }

    /// <summary>Creates an account. Arranged outside a request, so not recorded.</summary>
    protected Task<User> CreateMemberAsync(params Guid[] roleIds) => CreateUserAsync(roleIds);

    /// <summary>
    /// Makes the test's own <see cref="AppTestsBase.DbContext"/> save as a request of <paramref name="actor"/>'s
    /// would, for what no endpoint can show. Make no call through a client until it is disposed.
    /// </summary>
    protected IDisposable BeginRequest(User actor)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString()),
                new Claim(ClaimTypes.Name, actor.Username)
            ], "Test"))
        };
        context.Request.Headers.UserAgent = Browser;

        // As a dual-stack socket reports an IPv4 visitor.
        context.Connection.RemoteIpAddress = IPAddress.Parse(ClientAddress).MapToIPv6();
        return new RequestScope(Service<IHttpContextAccessor>(), context);
    }

    /// <summary>What was recorded about one record, oldest first.</summary>
    protected Task<List<AuditLog>> EntriesAsync<TEntity>(Guid id) => AuditEntries.EntriesOfAsync<TEntity>(DbContext, id);

    private sealed class RequestScope : IDisposable
    {
        private readonly IHttpContextAccessor _accessor;

        public RequestScope(IHttpContextAccessor accessor, HttpContext context)
        {
            _accessor = accessor;
            _accessor.HttpContext = context;
        }

        public void Dispose() => _accessor.HttpContext = null;
    }
}
