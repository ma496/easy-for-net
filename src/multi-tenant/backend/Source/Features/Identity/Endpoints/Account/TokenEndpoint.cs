using System.Globalization;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Core.Hosting;
using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Settings.Core;
using Backend.Middleware;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that authenticates a user by username/email and password and
/// issues a JWT access/refresh token pair along with a refresh-token cookie.
/// </summary>
/// <remarks>
/// The credentials name no tenant: one account is one identity across the whole platform, so the
/// person authenticates once whatever number of tenants they belong to. Which tenant the session
/// starts in is decided here, after authentication, and never from the credentials themselves.
/// <para>
/// The request may name a tenant beside the credentials, and that is a convenience rather than a
/// second credential: it saves a person who belongs to several tenants the detour through the chooser
/// by stating up front which one they came to work in. It is authorized here on exactly the standing
/// that <c>POST /tenants/switch</c> would authorize it on a moment later, and a tenant the account
/// cannot act in refuses the sign-in outright rather than quietly starting a session somewhere else:
/// a person who named a tenant is told why they did not get it.
/// </para>
/// <para>
/// With no tenant named, an ordinary account's session starts in the single active membership it
/// holds, and that is the only way it starts without being told. An ordinary account holding none, or
/// holding several, is asked to name one rather than signed in with no tenant at all: such a session
/// carries no permission whatever, so establishing one would authenticate somebody into a state where
/// nothing they try can succeed. A platform account is the exception - its own authority lives in
/// platform scope - so with no tenant named it signs in with none, whatever memberships it holds, and
/// enters one of its tenants when it needs to.
/// </para>
/// <para>
/// Naming a tenant needs a membership of it whatever the account's tier. The platform tier is no
/// standing inside a tenant: a platform account works in one only once it has been made a member.
/// </para>
/// <para>
/// Wrong passwords lock the account out for a growing back-off (<see cref="IAccountLockoutService"/>):
/// every attempt is counted before its password is verified, and while the lockout lasts (or past the
/// threshold) the endpoint answers 429 <c>accountLockedOut</c> with <c>Retry-After</c> without verifying
/// it, platform accounts included. The right password clears the count.
/// </para>
/// </remarks>
sealed class TokenEndpoint(IUserService userService,
                           AppDbContext dbContext,
                           ITenantService tenantService,
                           ITenantHostResolver tenantHostResolver,
                           ISessionIssuer sessionIssuer,
                           ISettingProvider settingProvider,
                           IAccountLockoutService accountLockoutService,
                           IAuditRecorder auditRecorder,
                           IOptions<AuthSetting> authSetting) : Endpoint<TokenRequest, TokenResponse>
{
    public override void Configure()
    {
        Post("token");
        Group<AccountGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.AuthStrict));
        AllowAnonymous();
    }

    public override async Task HandleAsync(TokenRequest req, CancellationToken c)
    {
        var user = await (!req.IsEmail ? userService.GetByUsernameAsync(req.Username) : userService.GetByEmailAsync(req.Email));
        var errorCode = !req.IsEmail ? ErrorCodes.InvalidUsernamePassword : ErrorCodes.InvalidEmailPassword;
        if (user == null)
        {
            // One password hash is still verified, so an unknown name is refused in the time a known
            // account's wrong password is. Recording it does the same work in both cases too.
            await accountLockoutService.VerifyAgainstUnknownAccountAsync(req.Password, c);
            await RecordRefusalAsync(AuditAction.SignInFailed, null, req, SignInFailureReasons.UnknownAccount);
            this.ThrowError(errorCode);
        }

        // The attempt is counted before its password is verified, and refused unverified while the account
        // is locked out or once a burst has gone past the threshold, so guessing gets nowhere however many
        // requests arrive at once. The wait goes in Retry-After alone; the message names none.
        if (await accountLockoutService.ReserveAttemptAsync(user.Id, c) is { } refusal)
        {
            if (refusal.HasJustLocked)
            {
                await RecordRefusalAsync(AuditAction.LockedOut, user, req);
            }

            HttpContext.Response.Headers.RetryAfter =
                RateLimitRejection.RetryAfterSeconds(refusal.Remaining).ToString(CultureInfo.InvariantCulture);
            this.ThrowError(ErrorCodes.AccountLockedOut, StatusCodes.Status429TooManyRequests);
        }

        var result = await userService.ValidatePasswordAsync(user, req.Password);
        if (!result)
        {
            // Not cancellable from here on: a guess stays on the record however soon the client hangs up.
            var hasJustLocked = await accountLockoutService.RecordFailureAsync(user.Id, CancellationToken.None);
            await RecordRefusalAsync(AuditAction.SignInFailed, user, req, SignInFailureReasons.WrongPassword);
            if (hasJustLocked)
            {
                await RecordRefusalAsync(AuditAction.LockedOut, user, req);
            }

            this.ThrowError(errorCode);
        }

        // The right password ends the run of failures (its own reserved attempt included) whatever is refused below: an inactive account, a
        // tenant it cannot enter or an unverified email is not a guess. Nor is a client that hangs up now, so this is not cancellable.
        await accountLockoutService.ClearAsync(user.Id, CancellationToken.None);

        try
        {
            await SignInAsync(user, req, c);
        }
        catch (ValidationFailureException refused)
        {
            // A session withdrawn after it was issued, because the account's access changed meanwhile, ends here too.
            await RecordRefusalAsync(AuditAction.SignInFailed, user, req, SignInFailureReasons.Of(refused));
            throw;
        }

        await userService.UpdateLastSigninAsync(user.Id);
    }

    /// <summary>
    /// Signs in an account whose password was right, unless something else refuses it, and records the
    /// sign-in once its session stands.
    /// </summary>
    private async Task SignInAsync(User user, TokenRequest req, CancellationToken c)
    {
        // A globally deactivated account is refused here, before any membership is read, so no session is
        // established for it in any tenant and the memberships it holds are neither read for authorization
        // nor written to: they wait untouched for the account to be reactivated.
        if (!user.IsActive)
            this.ThrowError(ErrorCodes.UserNotActive);
        var (tenantId, tenantIdentifier) = await ResolveTenantAsync(user, req.TenantIdentifier, c);

        // Whether the email must be verified is the setting of the tenant being entered - its own override,
        // else the platform's, else the default - so it is asked only once that tenant is known. A platform
        // account entering no tenant is held to the platform's value.
        var generalSettings = await settingProvider.GetAsync<GeneralSettings>(tenantId, c);
        if (generalSettings.IsEmailVerificationRequired && !user.IsEmailVerified)
            this.ThrowError(ErrorCodes.EmailNotVerified);

        // Recorded before the token pair is asked for, because the refresh-token row written for this
        // session is all a later refresh has to go on: recording the tenant here is what makes a refresh
        // re-establish the very tenant the session started in rather than none.
        TokenService.RecordSessionTenant(HttpContext, tenantId);

        // The session the caller starts with is minted for the tenant being acted in and for no other,
        // its grants narrowed to the scope that tenant puts it in. It is what every request made with
        // the token below is authorized on, until the session is renewed, switched, revoked or replaced
        // by a new sign-in. The token and the cookie carry only the account and the session's identifier.
        var session = await sessionIssuer.IssueAsync(user, tenantId, tenantIdentifier, c);
        TokenService.RecordSession(HttpContext, session, user.SecurityStamp);

        var claims = SessionClaims.ForToken(user.Id, session.SessionId);

        // for cookie authentication
        await CookieAuth.SignInAsync(u =>
        {
            u.Claims.AddRange(claims);
        });

        // for jwt authentication
        Response = await CreateTokenWith<TokenService>(user.Id.ToString(), u =>
        {
            u.Claims.AddRange(claims);
        });

        // Store refresh token in cookie
        if (Response.RefreshToken != null)
        {
            var cookieOptions = new CookieOptions
            {
                HttpOnly = true,
                Secure = HttpContext.Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Expires = DateTime.UtcNow.AddHours(authSetting.Value.RefreshTokenValidity)
            };
            HttpContext.Response.Cookies.Append("refreshToken", $"{Response.UserId}:{Response.RefreshToken}", cookieOptions);
        }

        await auditRecorder.RecordAsync(AuditEvent.InSession(
            AuditAction.SignedIn, AccountOf(user), tenantId, SessionAuditFields.Entered(session)));
    }

    /// <summary>
    /// Records a refused sign-in or the lockout it caused, for the tenant the address names, or else the
    /// request.
    /// </summary>
    private Task RecordRefusalAsync(AuditAction action, User? user, TokenRequest req, string? reason = null)
    {
        var host = tenantHostResolver.Resolve(HttpContext);
        return auditRecorder.RecordAsync(AuditEvent.WithoutSession(
            action, user is null ? null : AccountOf(user), host.IsResolved ? host.Identifier : req.TenantIdentifier, reason));
    }

    private static AuditAccount AccountOf(User user) => new(user.Id, user.Username, user.IsPlatform);

    /// <summary>
    /// The tenant the session starts in, decided first by the host the request arrived on and then, when
    /// the host names nothing, by the request and the account's memberships exactly as before hosts
    /// named tenants.
    /// </summary>
    /// <param name="user">The account that has just authenticated.</param>
    /// <param name="requestedIdentifier">The tenant identifier the request carries, if any.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <returns>The tenant to start the session in and its normalized identifier, or both <see langword="null"/> for none.</returns>
    /// <remarks>
    /// The host chooses, it never grants. On a tenant host the tenant is the host's, entered through the
    /// same named-tenant path a typed identifier takes, with its existence, membership and suspension
    /// checks - platform accounts included. A request that names a different tenant beside it is refused
    /// with <c>tenantHostMismatch</c> rather than one of the two being picked silently. On the platform
    /// host a platform account signs in with no tenant; a tenant named there is refused with
    /// <c>tenantHostMismatch</c> (entering a tenant is signing in on its host), and an ordinary account,
    /// which has nothing to do in platform scope, with <c>tenantHostRequired</c>.
    /// </remarks>
    private async Task<(Guid? Id, string? Identifier)> ResolveTenantAsync(User user, string? requestedIdentifier, CancellationToken cancellationToken)
    {
        var host = tenantHostResolver.Resolve(HttpContext);
        var named = !string.IsNullOrWhiteSpace(requestedIdentifier);

        switch (host.Kind)
        {
            case TenantHostKind.Tenant:
                if (named && !string.Equals(requestedIdentifier!.Trim(), host.Identifier, StringComparison.OrdinalIgnoreCase))
                {
                    this.ThrowError(x => x.TenantIdentifier, ErrorCodes.TenantHostMismatch);
                }

                return await ResolveNamedTenantAsync(user, host.Identifier!, cancellationToken);

            case TenantHostKind.Platform:
                if (named)
                {
                    this.ThrowError(x => x.TenantIdentifier, ErrorCodes.TenantHostMismatch);
                }

                if (!user.IsPlatform)
                {
                    this.ThrowError(ErrorCodes.TenantHostRequired);
                }

                return (null, null);

            default:
                return named
                    ? await ResolveNamedTenantAsync(user, requestedIdentifier!, cancellationToken)
                    : await ResolveUnnamedTenantAsync(user, cancellationToken);
        }
    }

    /// <summary>
    /// The tenant the session starts in when the request named none: none at all for a platform
    /// account, and otherwise the single tenant the account holds an active membership of. A membership counts only while its row lives and its tenant
    /// exists and is not suspended, so an account whose only membership is of a suspended tenant has
    /// no tenant to start in rather than one inside a tenant in which nothing may be done.
    /// </summary>
    /// <param name="user">The account that has just authenticated.</param>
    /// <param name="cancellationToken">Token used to cancel the read.</param>
    /// <returns>The tenant to start the session in and its normalized identifier, or both <see langword="null"/> for a platform account.</returns>
    /// <remarks>
    /// An ordinary account with anything other than exactly one such membership is refused rather than
    /// signed in without a tenant. Its permissions would be narrowed to a scope it exercises nothing
    /// in, so the session would authenticate it and then refuse everything it went on to do; being
    /// asked which tenant to work in says what to do about that, and a session where nothing works
    /// does not.
    /// <para>
    /// A platform account's own authority lives in platform scope, so it signs in there. Starting it
    /// inside a tenant it happens to belong to would narrow it to that tenant's roles before it asked
    /// to be.
    /// </para>
    /// <para>
    /// Two rows answer the whole question - one tenant, or more than one - so no more are read. The read
    /// relaxes tenant restriction by name because it runs before any tenant is established, that being
    /// the very thing it decides; the soft-delete filter stays in force throughout, so a removed
    /// membership places nobody and a deleted tenant is not a tenant to start in.
    /// </para>
    /// </remarks>
    private async Task<(Guid? Id, string? Identifier)> ResolveUnnamedTenantAsync(User user, CancellationToken cancellationToken)
    {
        if (user.IsPlatform)
        {
            return (null, null);
        }

        // Read from the tenant side, so each tenant appears once however many membership rows name it, and
        // its identifier comes with it for the session to record.
        var tenants = await dbContext.Tenants
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(tenant => tenant.Status == TenantStatus.Active
                             && dbContext.TenantMemberships.AcrossAllTenants()
                                 .Any(membership => membership.TenantId == tenant.Id && membership.UserId == user.Id))
            .OrderBy(tenant => tenant.Id)
            .Select(tenant => new { tenant.Id, tenant.IdentifierNormalized })
            .Take(2)
            .ToListAsync(cancellationToken);

        if (tenants.Count != 1)
        {
            // An ordinary account has nothing to exercise in no tenant, so it is asked which one it meant.
            this.ThrowError(x => x.TenantIdentifier, ErrorCodes.TenantRequired);
        }

        return (tenants[0].Id, tenants[0].IdentifierNormalized);
    }

    /// <summary>
    /// The tenant named on the request, once it is established that this account may start a session
    /// inside it. Every way it cannot is a refusal rather than a silent fallback: a person who named a
    /// tenant asked for that tenant, and starting them somewhere else - or nowhere - would be a worse
    /// answer than telling them what went wrong.
    /// </summary>
    /// <param name="user">The account that has just authenticated.</param>
    /// <param name="identifier">The tenant's url-safe identifier, as it was typed.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <returns>The tenant to start the session in and its normalized identifier.</returns>
    /// <remarks>
    /// The guards run in a fixed order, and the order is part of the contract: existence first, then
    /// the caller's own standing, then the tenant's lifecycle - the same order
    /// <c>POST /tenants/switch</c> settles the same question in, so naming a tenant here and selecting
    /// it a moment later are refused for the same reasons with the same codes.
    /// <para>
    /// The tenant is found through <see cref="ITenantService.FindByIdentifierAsync"/>, against the normalized form, so it is found however it was typed.
    /// The read relaxes tenant restriction by name because it runs before
    /// any tenant is established; the soft-delete filter stays in force, so a deleted tenant is not a
    /// tenant to start in and reads as absent.
    /// </para>
    /// </remarks>
    private async Task<(Guid? Id, string? Identifier)> ResolveNamedTenantAsync(User user, string identifier, CancellationToken cancellationToken)
    {
        var tenant = await tenantService.FindByIdentifierAsync(identifier, cancellationToken);
        if (tenant == null)
        {
            this.ThrowError(ErrorCodes.TenantNotFound);
        }

        // Read from the membership rows rather than from anything the request carries, because at this
        // point in the request there are no claims to ask: the session being authorized is the one about
        // to be established. A platform account is held to it like any other - its tier is authority on
        // the platform, not standing inside a tenant.
        var holdsMembership = await dbContext.TenantMemberships
            .AsNoTracking()
            .AcrossAllTenants()
            .AnyAsync(membership => membership.TenantId == tenant.Id && membership.UserId == user.Id, cancellationToken);
        if (!holdsMembership)
        {
            this.ThrowError(ErrorCodes.NotTenantMember);
        }

        if (tenant.Status == TenantStatus.Suspended)
        {
            this.ThrowError(ErrorCodes.TenantSuspended);
        }

        return (tenant.Id, tenant.IdentifierNormalized);
    }
}

/// <summary>
/// Request payload for the sign-in/token endpoint, allowing sign-in by either username
/// or email (selected via <see cref="IsEmail"/>) together with the user's password.
/// </summary>
/// <remarks>
/// <see cref="TenantIdentifier"/> is optional and is the tenant's url-safe identifier, never its
/// primary key: it is what the person signing in knows and can type. Left empty, the tenant is
/// resolved from the account's memberships once the credentials are accepted - which settles it when
/// there is exactly one to resolve, and otherwise asks for this field.
/// </remarks>
sealed class TokenRequest
{
    public bool IsEmail { get; set; }
    public string Username { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
    public string? TenantIdentifier { get; set; }
}

/// <summary>
/// FluentValidation rules for <see cref="TokenRequest"/> that conditionally validate the
/// username or email field based on the <see cref="TokenRequest.IsEmail"/> flag, in
/// addition to enforcing password length constraints.
/// </summary>
sealed class TokenRequestValidator : Validator<TokenRequest>
{
    public TokenRequestValidator()
    {
        When(x => !x.IsEmail, () =>
        {
            RuleFor(x => x.Username).NotEmpty().MinimumLength(3).MaximumLength(50);
        });
        When(x => x.IsEmail, () =>
        {
            RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(100);
        });
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(50);
        // Only the length is checked. The shape an identifier must have belongs to the tenancy feature
        // and is not reachable from here, and enforcing it again would buy nothing: an identifier of
        // the wrong shape simply matches no tenant and is refused by the lookup like any other name
        // that names nothing.
        When(x => !string.IsNullOrWhiteSpace(x.TenantIdentifier), () =>
        {
            RuleFor(x => x.TenantIdentifier).MaximumLength(50);
        });
    }
}
