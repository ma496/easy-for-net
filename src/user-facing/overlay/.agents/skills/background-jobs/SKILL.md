---
name: background-jobs
description: Run work off the request thread with Hangfire — fire-and-forget enqueues, recurring jobs registered in Program.cs, what a job may and may not capture, the email-sending pattern, the permission-guarded dashboard, and what runs under Testing. Use when a request should not wait for slow work (email, cleanup, external calls) or when adding a scheduled task.
---

# Background jobs

Hangfire is configured in `Program.cs` with PostgreSQL storage (`Hangfire:Storage:ConnectionString`,
falling back to `ConnectionStrings:DefaultConnection`). The worker is registered with
`AddHangfireServer()` in every environment **except `Testing`** — storage, the dashboard and the
recurring-job registrations stay, but nothing is executed during a test run. The dashboard is served
at `/hangfire`, guarded by `HangfireAuthorizationFilter`, which admits only an authenticated caller
whose session holds the `Hangfire.Dashboard` permission (`Allow.Hangfire_Dashboard`) — a permission,
never a role name, so a revoked grant reaches the dashboard as it reaches every endpoint.

## Fire-and-forget

Do not call `BackgroundJob.Enqueue` from an endpoint. Wrap it in a small service so the endpoint
depends on an interface and the job expression stays in one place — `EmailBackgroundJobs`
(`External/Email`) is the model:

```csharp
using Hangfire;

namespace Backend.External.Email;

/// <summary>
/// Enqueues outgoing email messages onto the Hangfire job queue so that
/// delivery happens asynchronously off the request thread.
/// </summary>
public interface IEmailBackgroundJobs
{
    string Enqueue(string to, string subject, string body, bool isHtml = false);
    string EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin);
}

/// <summary>Default <see cref="IEmailBackgroundJobs"/> implementation that delegates to Hangfire.</summary>
[NoDirectUse]
public class EmailBackgroundJobs : IEmailBackgroundJobs
{
    public string Enqueue(string to, string subject, string body, bool isHtml = false)
        => BackgroundJob.Enqueue<IEmailService>(service => service.SendEmailAsync(to, subject, body, isHtml));

    public string EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin)
        => BackgroundJob.Enqueue<IAccountMailJob>(job => job.SendAsync(userId, kind, origin));
}
```

The endpoint then just calls it and returns immediately:

```csharp
emailBackgroundJobs.Enqueue(user.Email, "Welcome", body);                                        // nothing that grants access
emailBackgroundJobs.EnqueueAccountMail(userId, AccountMailKind.PasswordReset, webSetting.Value.SiteOrigin()); // a token, made in the job
```

Rules for the job expression:

- Reference an **interface** (`Enqueue<IEmailService>(service => service.SendEmailAsync(...))`);
  Hangfire resolves a fresh scope per execution, so never capture a `DbContext`, an `HttpContext`, or
  the current user.
- Pass **serializable arguments only** — ids and primitives, never entities. Re-load what you need
  inside the job.
- Never pass a secret, a resolved setting, a token or a body holding one as an argument — Hangfire
  stores arguments unencrypted in its tables (and every backup of them) and shows them on its
  dashboard. Resolve settings, or generate the token, inside the job, as `IAccountMailJob` does.
- Jobs are retried, so make them idempotent: re-running must not double-charge, double-send or
  duplicate rows.

## Who a job acts for

A job runs outside any request, so there is no signed-in caller: `ICurrentUserService` reports no
user, and audit fields the job saves carry none. When the work is about one account, capture its id
when enqueuing, pass it as an argument, and load the account in the job. A job is not authorized by
anyone's permissions — decide in the endpoint, before enqueuing, whether the caller may cause it.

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
covers, in batches of hand-written SQL (see the `notifications` skill). A job method taking a
`CancellationToken` is registered with `CancellationToken.None` - an expression tree cannot omit an
optional argument - and Hangfire substitutes its own shutdown token when it runs.

`delete-expired-audit-entries` (`AuditRetentionService`) does the same for the audit log, with the period read
from a setting instead: `AuditLog.RetentionDays`, held to its limits again before anything is deleted.

To add one: put the work in a feature service (`I<Name>CleanService` / `I<Name>Job` with a single
`Task` method), register it in that feature's `AddServices`, then add an `AddOrUpdate` line with a
stable kebab-case job id. The id is the update key — changing it leaves the old job scheduled. A
cleanup deletes in bulk with `ExecuteDeleteAsync` over a predicate (`AuthTokenCleanService`), never
by loading rows.

## Email

`IEmailService` sends over the SMTP server described by the `EmailSettings` **setting** (`Email`), read
through `ISettingProvider` like any other (see the `settings` skill): `SmtpServer`, `SmtpPort`,
`SmtpUsername`, `SmtpPassword` (a `[SecretSetting]`, stored encrypted and never inherited apart from
the server, port and user name), `SenderEmail`, `SenderName`. The `EmailSettings` configuration section
is only the **default**, bound once at startup; an administrator overrides it on `/admin/settings`,
property by property.

**Endpoints should enqueue rather than send**, so a slow or unreachable SMTP server cannot stall or fail
a request. The job resolves `GetAsync<EmailSettings>()` when it runs — so a retry after a settings
change uses the settings standing then. Links in a message are built from the site origin
(`WebSetting.SiteOrigin()`, `Web:DefaultDomain`), never from the request's host.

Mail carrying a **credential or an access link** — sign-up and resend verification
(`AccountMailKind.EmailVerification`), password reset (`AccountMailKind.PasswordReset`), an email change
(`AccountMailKind.EmailChangeConfirmation`, the link mailed to the requested address, and
`EmailChangeNotice`, a notice with no link to the current one, both enqueued by `ChangeEmailEndpoint`) — goes through
`EnqueueAccountMail(userId, kind, origin)`, never `Enqueue`: `Enqueue` stores its subject and body as job
arguments, readable in Hangfire's tables, their backups and the dashboard. The account-mail job's
arguments are the account, the kind and the origin only. `IAccountMailJob` (contract in
`External/Email/AccountMail.cs`, implemented by Identity's `AccountMailJob`) loads the account when it
runs, generates the token through `ITokenService`, and builds and sends the mail. A verification job for
an account verified in the meantime sends nothing, nor does an email-change job for an account with no
change pending any more (it reads `PendingEmail` when it runs); a retry issues a fresh token (the undelivered one
expires unused). A new access-granting mail is a new `AccountMailKind` member and a new case in
`AccountMailJob`, never a body handed to `Enqueue`.

`EmailService`, `EmailBackgroundJobs` and `SmtpEmailTransport` (`IEmailTransport`, the part that talks
to the server) are `[NoDirectUse]` and registered in `Program.cs`: depend on the interfaces.

## Testing

No worker runs under `Testing`, so an enqueued job is stored and never executed, and the test host
replaces `IEmailTransport` with `RecordingEmailTransport`, which delivers nothing but records each
message with the settings it was sent with. Test the endpoint's own effects, and test the job's
service method by resolving it and calling it directly with the arguments the job would carry.
A stored job can be read back and run as the worker would: `Tests/AccountMailJobs.cs` finds an account
mail job (`EnqueuedFor(services, userId)`), returns its arguments as stored (`StoredArguments`, to assert
no token or `token=` link is in them), runs it in a fresh scope (`RunAsync`) and reads the link from the
recorded mail (`LinkIn`); `AccountMailTests` shows the pattern.
`HangfireDashboardTests` and `HangfireAuthorizationFilterTests` pin the dashboard's permission gate.

## Local development

The Hangfire server runs in-process with the API, so jobs execute as soon as `dotnet run` is up.
Watch `/hangfire` (signed in as an account holding `Hangfire.Dashboard` — the seeded `admin`) for
failures and retries; a job that keeps failing there is usually a serialization problem (a captured
non-serializable argument) or a missing DI registration. A failed job is retried 3 times (the
global `AutomaticRetryAttribute` in `Program.cs`, replacing Hangfire's default of 10) and then
stays in Failed; a job that needs another count declares its own `[AutomaticRetry(Attempts = n)]`.

Configure SMTP before expecting mail to arrive — as the `EmailSettings` section in
`appsettings.Development.json` (the default), or as an override on `/admin/settings`. The
`EmailSettings` section in `appsettings.json` holds only placeholder credentials.

## Checklist

- [ ] Work wrapped in an interface-backed service, not called inline in the endpoint
- [ ] Job expression takes serializable arguments only, no captured scoped state and no secrets
- [ ] Authorization decided in the endpoint before enqueuing
- [ ] Job is idempotent under retry
- [ ] Recurring jobs registered in `Program.cs` with a stable id and a `Cron.*` schedule
- [ ] Service registered in the owning feature's `AddServices`
