---
name: background-jobs
description: Run work off the request thread with Hangfire — fire-and-forget enqueues, recurring jobs registered in Program.cs, establishing the tenant scope a job acts in, the email-sending pattern, the permission-gated dashboard, and what runs under Testing. Use when a request should not wait for slow work (email, cleanup, external calls) or when adding a scheduled task.
---

# Background jobs

Hangfire is configured in `Program.cs` with PostgreSQL storage (`Hangfire:Storage:ConnectionString`,
falling back to `ConnectionStrings:DefaultConnection`). The worker is registered with
`AddHangfireServer()` in every environment **except `Testing`** — storage, the dashboard and the
recurring-job registrations stay, but nothing is executed during a test run. The dashboard is served
at `/hangfire`, guarded by `HangfireAuthorizationFilter`, which admits only a session holding
`Allow.Hangfire_Dashboard` (`Hangfire.Dashboard`) — a `Platform`-scoped permission, so only a platform
account granted it and acting in no tenant gets in; never a role name or the account tier.

## Fire-and-forget

Do not call `BackgroundJob.Enqueue` from an endpoint. Wrap it in a small service so the endpoint
depends on an interface and the job expression stays in one place — `EmailBackgroundJobs`
(`External/Email`) is the model:

```csharp
using Backend.Features.Tenancy.Core;
using Hangfire;

namespace Backend.External.Email;

/// <summary>
/// Enqueues outgoing email messages onto the Hangfire job queue so that
/// delivery happens asynchronously off the request thread.
/// </summary>
public interface IEmailBackgroundJobs
{
    string Enqueue(string to, string subject, string body, bool isHtml = false);
    string EnqueueForPlatform(string to, string subject, string body, bool isHtml = false);
    string EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin);
}

/// <summary>Default <see cref="IEmailBackgroundJobs"/> implementation…</summary>
[NoDirectUse]
public class EmailBackgroundJobs(ITenantContext tenantContext) : IEmailBackgroundJobs
{
    public string Enqueue(string to, string subject, string body, bool isHtml = false)
        => EnqueueFor(tenantContext.IsResolved ? tenantContext.CurrentTenantId : null, to, subject, body, isHtml);

    public string EnqueueForPlatform(string to, string subject, string body, bool isHtml = false)
        => EnqueueFor(null, to, subject, body, isHtml);

    public string EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin)
        => BackgroundJob.Enqueue<IAccountMailJob>(job => job.SendAsync(userId, kind, origin));

    private static string EnqueueFor(Guid? tenantId, string to, string subject, string body, bool isHtml)
        => BackgroundJob.Enqueue<IEmailService>(service => service.SendEmailAsync(tenantId, to, subject, body, isHtml));
}
```

The endpoint then just calls it and returns immediately:

```csharp
emailBackgroundJobs.EnqueueAccountMail(userId, AccountMailKind.PasswordReset, tenantHostResolver.RequestOrigin(HttpContext));
```

Rules for the job expression:

- Reference an **interface** (`Enqueue<IEmailService>(service => service.SendEmailAsync(...))`);
  Hangfire resolves a fresh scope per execution, so never capture a `DbContext`, an `HttpContext`, or
  the current user.
- Pass **serializable arguments only** — ids and primitives, never entities. Re-load what you need
  inside the job.
- Never pass a secret, a resolved setting, a token or a body holding one as an argument — Hangfire
  stores arguments unencrypted in its tables (and every backup of them) and shows them on its
  dashboard. Generate or resolve it inside the job, as `IAccountMailJob` generates its token.
- Jobs are retried, so make them idempotent: re-running must not double-charge, double-send or
  duplicate rows.

## Tenant scope inside a job

A job runs outside any request, so no `TenantContextProcessor` has run and its `ITenantContext`
starts **unresolved**. Any read or write of a tenant-scoped entity (`IMayHaveTenant`/`IHaveTenant`),
and `IFeatureChecker`, then throws `TenantScopeNotEstablishedException` rather than silently reading
every tenant's rows or none. So:

- **Work for one tenant:** capture `tenantContext.CurrentTenantId` when enqueuing, pass it as a job
  argument, and open the scope first thing in the job:

  ```csharp
  public async Task DoAsync(Guid tenantId)
  {
      using var tenantScope = tenantContext.BeginTenant(tenantId);
      // tenant-scoped queries, saves and IFeatureChecker now act for tenantId
  }
  ```

- **Platform-owned rows** (no tenant): `using var _ = tenantContext.BeginPlatformScope();`.
- **A sweep across every tenant** (cleanup): query with `.AcrossAllTenants()`, as
  `AuthTokenCleanService` does — it relaxes only the tenant filter, soft delete stays in force.
  Per-tenant work inside a sweep opens `BeginTenant` per tenant, disposing each handle before the
  next; never share one context between concurrent branches.

Entities with no tenant marker (e.g. `Token`) need none of this. See the `multi-tenancy` skill for
the scope model itself.

## Recurring jobs

Registered at the end of `Program.cs`, after the database is ready:

```csharp
using (app.Services.CreateScope())
{
    RecurringJob.AddOrUpdate<IAuthTokenCleanService>("delete-expired-auth-tokens", service => service.DeleteExpiredTokensAsync(), Cron.Daily);
    RecurringJob.AddOrUpdate<ITokenCleanService>("delete-expired-tokens", service => service.DeleteExpiredTokensAsync(), Cron.Daily);
    RecurringJob.AddOrUpdate<INotificationRetentionService>("delete-expired-notifications", service => service.DeleteExpiredAsync(CancellationToken.None), Cron.Daily);
    RecurringJob.AddOrUpdate<IAuditRetentionService>("delete-expired-audit-entries", service => service.DeleteExpiredAsync(CancellationToken.None), Cron.Daily);
}
```

`delete-expired-notifications` hard-deletes notifications older than `Notifications:RetentionDays`
(`NotificationOptions`, default 90, validated on start) and prunes read visit rows a read cursor already
covers, in batches of hand-written SQL across every tenant (see the `notifications` skill). A job method
taking a `CancellationToken` is registered with `CancellationToken.None` - an expression tree cannot omit an
optional argument - and Hangfire substitutes its own shutdown token when it runs.

`delete-expired-audit-entries` (`AuditRetentionService`) does the same for the audit log, with the period read
from a setting instead: `AuditLog.RetentionDays`, the platform's value (`GetAsync<T>(null)`), held to its limits again before anything is deleted.

To add one: put the work in a feature service (`I<Name>CleanService` / `I<Name>Job` with a single
`Task` method), register it in that feature's `AddServices`, then add an `AddOrUpdate` line with a
stable kebab-case job id. The id is the update key — changing it leaves the old job scheduled. A
recurring job has no tenant, so it follows the sweep rule above.

## Email

`IEmailService` sends over the SMTP server described by the `EmailSettings` **setting** (`Email`), read
through `ISettingProvider` like any other (see the `settings` skill): `SmtpServer`, `SmtpPort`,
`SmtpUsername`, `SmtpPassword` (a `[SecretSetting]`, stored encrypted and never inherited apart from
the server, port and user name), `SenderEmail`, `SenderName`. The `EmailSettings` configuration section
is only the **default**, bound once at startup; the platform overrides it for everyone and each tenant
for itself on `/settings`, property by property.

**Endpoints should enqueue rather than send**, so a slow or unreachable SMTP server cannot stall or fail
a request. The tenant whose settings apply is **captured when the email is enqueued** and travels as a
job argument; the job calls `SendEmailAsync(tenantId, …)`, which resolves `GetAsync<EmailSettings>(tenantId)`
when it runs — so a retry after a settings change uses the settings standing then. Which enqueue to
call is a security decision, because a tenant's administrator controls that tenant's server:

- `EnqueueAccountMail(userId, kind, origin)` for mail carrying a **credential or an access link** —
  sign-up and resend verification (`AccountMailKind.EmailVerification`), password reset
  (`AccountMailKind.PasswordReset`), and an email change (`AccountMailKind.EmailChangeConfirmation`, the
  link mailed to the requested address, and `EmailChangeNotice`, a notice with no link to the current
  one, both enqueued by `ChangeEmailEndpoint`). The job arguments are the account, the kind and the origin the
  link starts from (`tenantHostResolver.RequestOrigin(HttpContext)`, or the new tenant's origin for
  sign-up) — never the token or the body. `IAccountMailJob` (contract in `External/Email/AccountMail.cs`,
  implemented by Identity's `AccountMailJob`) loads the account when it runs, generates the token through
  `ITokenService`, builds the subject and body and sends them with the platform's settings,
  `SendEmailAsync(null, …)`. A verification job for an account verified in the meantime sends nothing, nor
  does an email-change job for an account with no change pending any more (it reads `PendingEmail` when it
  runs, so it mails the address standing then); a retry issues a fresh token (the undelivered one expires unused). A new access-granting mail is a new
  `AccountMailKind` member and a new case in `AccountMailJob`, never a body handed to an enqueue.
- `EnqueueForPlatform` for other mail about an account, sent with the platform's settings whichever
  tenant the caller acts in (an anonymous endpoint still carries a signed-in caller's scope). Its subject
  and body are stored as job arguments, so it must **never** carry a token or a link that grants access.
- `Enqueue` for a tenant's own content, sent on its behalf with the acting tenant's settings — the
  platform's when there is no tenant scope. A tenant administrator chooses that server and port, so
  the worker connects wherever they point it: before the first caller of `Enqueue`, hold the SMTP host
  to the server-side request forgery rule in the `settings` skill.

`EmailService`, `EmailBackgroundJobs` and `SmtpEmailTransport` (`IEmailTransport`, the part that talks
to the server) are `[NoDirectUse]` and registered in `Program.cs`: depend on the interfaces.

## Testing

No worker runs under `Testing`, so an enqueued job is stored and never executed, and the test host
replaces `IEmailTransport` with `RecordingEmailTransport`, which delivers nothing but records each
message with the settings it was sent with. Test the endpoint's own effects, and test the job's
service method by resolving it and calling it directly with the tenant id the job would carry (or
opening the tenant scope it would open).

A stored job can be read back and run as the worker would: `JobStorage` from `App.Services` gives
`GetMonitoringApi().EnqueuedJobs("default", 0, int.MaxValue)` and `GetConnection().GetJobData(jobId)`.
`Tests/AccountMailJobs.cs` does this for account mail — `EnqueuedFor(services, userId)` finds the job,
`StoredArguments(services, jobId)` returns its arguments as stored (assert no token or `token=` link is
in them), `RunAsync(services, job)` runs it in a fresh scope with no tenant established, and
`LinkIn(body)` reads the link from the mail `RecordingEmailTransport` recorded. `AccountMailTests` shows
the pattern.

## Local development

The Hangfire server runs in-process with the API, so jobs execute as soon as `dotnet run` is up.
A failed job is retried 3 times (the global `AutomaticRetryAttribute` in `Program.cs`, replacing
Hangfire's default of 10) and then stays in Failed; a job that needs another count declares its own
`[AutomaticRetry(Attempts = n)]`. Watch `/hangfire` (signed in as a platform account holding `Hangfire.Dashboard`, such as the seeded `admin`) for failures and retries; a job that keeps
failing there is usually a serialization problem (a captured non-serializable argument), a missing
DI registration, or a tenant scope that was never established.

Configure SMTP before expecting mail to arrive — as the `EmailSettings` section in
`appsettings.Development.json` (the default every scope inherits), or as the platform's override on
`/settings`. The `EmailSettings` section in `appsettings.json` holds only placeholder credentials.

## Checklist

- [ ] Work wrapped in an interface-backed service, not called inline in the endpoint
- [ ] Job expression takes serializable arguments only, no captured scoped state
- [ ] Tenant id passed as an argument and `BeginTenant` opened in the job, or `.AcrossAllTenants()` for a sweep
- [ ] Job is idempotent under retry
- [ ] Recurring jobs registered in `Program.cs` with a stable id and a `Cron.*` schedule
- [ ] Service registered in the owning feature's `AddServices`
