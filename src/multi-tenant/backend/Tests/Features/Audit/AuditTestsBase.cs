using System.Security.Claims;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Tests.Features.Tenancy;
using Microsoft.AspNetCore.Http;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Base class for the audit suite: a tenant and an administrator of its own, and ways to read what was
/// recorded about one record.
/// </summary>
/// <remarks>
/// Every assertion names a record the test created, so entries other test classes cause at the same
/// moment are never counted.
/// </remarks>
public abstract class AuditTestsBase(App app) : TenancyTestsBase(app)
{
    /// <summary>The address a request made with <see cref="BeginRequest"/> comes from.</summary>
    protected const string ClientAddress = "203.0.113.7";

    /// <summary>The browser every request comes from.</summary>
    protected const string Browser = "AuditTests/1.0";

    /// <summary>The tenant <see cref="SignInAsAdministratorAsync"/> created.</summary>
    protected Guid TenantId { get; private set; }

    /// <summary>
    /// Creates a tenant with an administrator holding every tenant permission, and signs the test's client
    /// in as that administrator, using <see cref="Browser"/>.
    /// </summary>
    /// <returns>The administrator.</returns>
    protected async Task<User> SignInAsAdministratorAsync()
    {
        TenantId = (await CreateTenantAsync()).Id;
        var administrator = await CreateAdministratorAsync(TenantId);
        await SignInAsAsync(administrator.Username, TenantId);

        Client.DefaultRequestHeaders.UserAgent.ParseAdd(Browser);
        return administrator;
    }

    protected async Task<User> CreateAdministratorAsync(Guid tenantId)
        => await CreateTenantUserAsync(
            tenantId,
            await TenantAuthorizationService.ProvisionTenantAdministratorRoleAsync(tenantId, TestContext.Current.CancellationToken));

    /// <summary>Creates a role the administrator may give out. Arranged outside a request, so not recorded.</summary>
    protected async Task<Role> CreateRoleAsync(params string[] permissions)
    {
        var id = await CreateTenantRoleAsync(TenantId, permissions);
        return await DbContext.Roles.AsNoTracking().AcrossAllTenants().SingleAsync(role => role.Id == id, TestContext.Current.CancellationToken);
    }

    /// <summary>Creates an account the administrator may edit. Arranged outside a request, so not recorded.</summary>
    protected Task<User> CreateMemberAsync(params Guid[] roleIds) => CreateTenantUserAsync(TenantId, roleIds);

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
                new Claim(ClaimTypes.Name, actor.Username),
                new Claim(ClaimConstants.TenantId, TenantId.ToString())
            ], "Test"))
        };
        context.Request.Headers.UserAgent = Browser;

        // As a dual-stack socket reports an IPv4 visitor.
        context.Connection.RemoteIpAddress = IPAddress.Parse(ClientAddress).MapToIPv6();
        return new RequestScope(Service<IHttpContextAccessor>(), context, TenantContext.BeginTenant(TenantId));
    }

    /// <summary>What was recorded about one record, in every log, oldest first.</summary>
    protected Task<List<AuditLog>> EntriesAsync<TEntity>(Guid id) => AuditEntries.EntriesOfAsync<TEntity>(DbContext, id);

    private sealed class RequestScope : IDisposable
    {
        private readonly IHttpContextAccessor _accessor;
        private readonly IDisposable _tenantScope;

        public RequestScope(IHttpContextAccessor accessor, HttpContext context, IDisposable tenantScope)
        {
            _accessor = accessor;
            _tenantScope = tenantScope;
            _accessor.HttpContext = context;
        }

        public void Dispose()
        {
            _accessor.HttpContext = null;
            _tenantScope.Dispose();
        }
    }
}
