using Backend.External.Email;
using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Settings.Core;
using Backend.Settings;
using Backend.Middleware;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that registers a new account and optionally triggers an email
/// verification workflow.
/// </summary>
/// <remarks>
/// Sign-up is open only while <c>General.IsSignupEnabled</c> is on - on by default - and refused
/// otherwise with 403 <c>signupDisabled</c>, before anything is looked up or written. The account is
/// given the role <c>General.SignupRoleName</c> names, when a role of that name exists. The
/// verification email links to the site origin, <c>Web:DefaultDomain</c>.
/// <para>
/// Each sign-up whose username is free is counted against the new account's email address
/// (<see cref="EmailAddressRateLimiter"/>) before the address is looked up, and refused with 429
/// <c>tooManyRequests</c> past the address's allowance; a taken username spends none of it.
/// </para>
/// </remarks>
sealed class SignupEndpoint(IUserService userService,
                            IEmailBackgroundJobs emailBackgroundJobs,
                            IOptions<WebSetting> webSetting,
                            ISettingProvider settingProvider,
                            AppDbContext dbContext,
                            EmailAddressRateLimiter emailAddressRateLimiter,
                            IAuditRecorder auditRecorder)
    : Endpoint<SignupRequest, SignupResponse>
{
    public override void Configure()
    {
        Post("signup");
        Group<AccountGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.EmailSend));
        AllowAnonymous();
    }

    public override async Task HandleAsync(SignupRequest request, CancellationToken cancellationToken)
    {
        var generalSettings = await settingProvider.GetAsync<GeneralSettings>(cancellationToken);
        if (!generalSettings.IsSignupEnabled)
        {
            this.ThrowError(ErrorCodes.SignupDisabled, StatusCodes.Status403Forbidden);
        }

        var usernameExists = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(x => x.UsernameNormalized == request.Username.Trim().ToLowerInvariant(), cancellationToken);
        if (usernameExists)
        {
            this.ThrowError(x => x.Username, ErrorCodes.UsernameAlreadyExists);
        }

        // The new account's address is mailed, so it is counted before it is looked up - the same whether
        // or not it is already taken - but only once everything that does not depend on it has passed, so a
        // mistyped username spends none of the address's allowance.
        if (!await emailAddressRateLimiter.TryAcquireAsync(HttpContext, request.Email, cancellationToken))
        {
            return;
        }

        var emailExists = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(x => x.EmailNormalized == request.Email.Trim().ToLowerInvariant(), cancellationToken);
        if (emailExists)
        {
            this.ThrowError(x => x.Email, ErrorCodes.EmailAlreadyExists);
        }

        var signupRoleName = generalSettings.SignupRoleName.Trim().ToLowerInvariant();
        var signupRoleId = signupRoleName.Length == 0
            ? null
            : await dbContext.Roles
                .AsNoTracking()
                .Where(role => role.NameNormalized == signupRoleName)
                .Select(role => (Guid?)role.Id)
                .FirstOrDefaultAsync(cancellationToken);

        // One transaction over the account and its role, so a failure part-way
        // leaves no account behind that cannot sign in.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var user = new User
        {
            Email = request.Email,
            Username = request.Username,
            IsActive = true,
            IsEmailVerified = false
        };
        if (signupRoleId is { } roleId)
        {
            user.UserRoles.Add(new UserRole { RoleId = roleId });
        }

        using (auditRecorder.BeginEvent(user, AuditAction.SignedUp))
        {
            await userService.CreateAsync(user, request.Password);
        }

        await transaction.CommitAsync(cancellationToken);

        // Queued only once everything is committed. The background store is written on its own
        // connection, so enqueuing before the commit would leave a verification email in flight for an
        // account a rollback had just discarded. The job generates the token when it runs, so the token is
        // never stored with the job.
        if (generalSettings.IsEmailVerificationRequired)
        {
            emailBackgroundJobs.EnqueueAccountMail(user.Id, AccountMailKind.EmailVerification, webSetting.Value.SiteOrigin());
        }

        await Send.OkAsync(new SignupResponse { IsEmailVerificationRequired = generalSettings.IsEmailVerificationRequired }, cancellationToken);
    }
}

/// <summary>
/// Request payload for creating a new account: the desired username, email, password and password
/// confirmation.
/// </summary>
sealed class SignupRequest
{
    public string Username { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
    public string ConfirmPassword { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="SignupRequest"/>, enforcing username/email
/// format, password length and password/confirm-password matching.
/// </summary>
sealed class SignupValidator : Validator<SignupRequest>
{
    public SignupValidator()
    {
        RuleFor(x => x.Username)
            .NotEmpty()
            .MinimumLength(3)
            .MaximumLength(50);

        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(100);

        RuleFor(x => x.Password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(50);

        RuleFor(x => x.ConfirmPassword)
            .Equal(x => x.Password)
            .WithMessage("Confirm password must match the password");
    }
}

/// <summary>
/// Response returned after a successful signup, indicating whether the user must verify their email
/// before they can sign in.
/// </summary>
sealed class SignupResponse
{
    public bool IsEmailVerificationRequired { get; set; }
}
