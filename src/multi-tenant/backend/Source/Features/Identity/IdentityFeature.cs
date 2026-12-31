using Backend.Attributes;
using Backend.External.Email;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity;

/// <summary>
/// Feature module that registers the identity services with the DI container.
/// </summary>
[BypassNoDirectUse]
public class IdentityFeature : IFeature
{
    public static void AddServices(IServiceCollection services, ConfigurationManager configuration)
    {
        // configure settings
        services.AddOptions<AuthSetting>()
            .Bind(configuration.GetRequiredSection("Auth"))
            // Under Testing an unset threshold is no lockout, as an unset rate limit is no limit
            // (LockoutSetting.Threshold says why).
            .PostConfigure<IHostEnvironment>((setting, environment) =>
            {
                if (environment.IsEnvironment("Testing") && configuration[LockoutSetting.ThresholdKey] is null)
                {
                    setting.Lockout.Threshold = int.MaxValue;
                }
            })
            .Validate(setting => setting.Jwt is not null && setting.Jwt.Key?.Length >= 32,
                "The JWT signing key must contain at least 32 characters.")
            .Validate(setting => setting.Jwt is not null && !string.IsNullOrWhiteSpace(setting.Jwt.Issuer) && !string.IsNullOrWhiteSpace(setting.Jwt.Audience),
                "JWT issuer and audience are required.")
            .Validate(setting => setting.AccessTokenValidity > 0 && setting.RefreshTokenValidity > 0,
                "Authentication token lifetimes must be positive.")
            .Validate(setting => setting.Lockout is { Threshold: >= 1, FirstBackoffMinutes: >= 1 } lockout
                                 && lockout.MaxBackoffMinutes >= lockout.FirstBackoffMinutes,
                "Auth:Lockout needs a Threshold and a FirstBackoffMinutes of at least 1, and a MaxBackoffMinutes no shorter than FirstBackoffMinutes.")
            .ValidateOnStart();
        
        // configure services
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IUserChangeRules, UserChangeRules>();
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<IAuthTokenService, AuthTokenService>();
        services.AddScoped<IAccountLockoutService, AccountLockoutService>();
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IAccountMailJob, AccountMailJob>();
        services.AddScoped<IAuthTokenCleanService, AuthTokenCleanService>();
        services.AddScoped<ITokenCleanService, TokenCleanService>();
        services.AddScoped<ITenantAuthorizationService, TenantAuthorizationService>();
        services.AddScoped<ITenantAdministrationGuard, TenantAdministrationGuard>();

        // Singleton: it holds nothing and reads through the context it is handed, for the audit log's
        // interceptor and contributors, which are singletons too.
        services.AddSingleton<IAccountNameLookup, AccountNameLookup>();

        // A token carries only the account and the session it belongs to; the session itself lives in
        // the session store (registered by Program.cs, which alone knows the environment) and is read on
        // every authenticated request. The store is a singleton so every scope sees every session.
        services.AddScoped<ISessionIssuer, SessionIssuer>();
        services.AddScoped<ISessionPrincipalValidator, SessionPrincipalValidator>();
        services.AddScoped<ISessionRevocationService, SessionRevocationService>();
        services.AddSessionValidation();

        // FastEndpoints builds the refresh-token service itself for the refresh endpoint and does not
        // require it to be registered. It is registered here as well because the tenant authorization
        // contract issues a token pair through it when a session is re-established for a newly
        // selected tenant, and a constructor-injected dependency has to be resolvable.
        services.AddScoped<Endpoints.Account.TokenService>();
    }
}
