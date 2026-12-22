using Backend.Features.Identity.Core.Entities;
using Backend.Tests.Fakes;
using Backend.Tests.Features.Tenancy;

namespace Backend.Tests;

/// <summary>
/// Base class for tests that need the rate limiter to refuse: they run on <see cref="RateLimitedApp"/>,
/// whose limits are low, rather than on the main host, whose limits are effectively off.
/// </summary>
/// <remarks>
/// Every helper of <see cref="TenancyTestsBase"/> acts on the rate-limited host. Each test exhausts a
/// partition of its own, never one another test counts in: sign in as an account the test created
/// (<see cref="SignInAsNewAccountAsync"/>) to be counted as <c>u:&lt;id&gt;</c>, or send anonymous
/// requests from an address of its own (<see cref="FromAddress"/> with <see cref="NewClientAddress"/>)
/// to be counted as <c>ip:&lt;address&gt;</c>. See <see cref="RateLimitedApp"/> for the limits.
/// </remarks>
[Collection(RateLimitedCollection.Name)]
public abstract class RateLimitedAppTestsBase(RateLimitedApp app) : TenancyTestsBase(app)
{
    /// <summary>A client address no other test uses, for a partition of this test's own.</summary>
    protected static string NewClientAddress() => TestClientAddressStartupFilter.NewAddress().ToString();

    /// <summary>
    /// Makes every request <paramref name="client"/> sends come from <paramref name="address"/>, so they
    /// share that address's partition.
    /// </summary>
    /// <param name="client">The client to set the address on.</param>
    /// <param name="address">The address, from <see cref="NewClientAddress"/>.</param>
    /// <returns>The same client, for chaining.</returns>
    protected static HttpClient FromAddress(HttpClient client, string address)
    {
        client.DefaultRequestHeaders.Remove(TestClientAddressStartupFilter.Header);
        client.DefaultRequestHeaders.Add(TestClientAddressStartupFilter.Header, address);
        return client;
    }

    /// <summary>
    /// Creates an account in the bootstrap tenant, holding no role, and signs <see cref="AppTestsBase.Client"/>
    /// in as it - a caller whose partition (<c>u:&lt;id&gt;</c>) no other test counts in.
    /// </summary>
    /// <returns>The account created.</returns>
    protected async Task<User> SignInAsNewAccountAsync()
    {
        var user = await CreateTenantUserAsync(TestTenants.BootstrapTenantId);
        await SignInAsAsync(user.Username);
        return user;
    }
}
