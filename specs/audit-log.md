Record who changed what, and every sign-in and security event, in an audit log administrators can search and export
Status: building

Nothing records who did what: `AuditableEntity` keeps only the latest author, soft deletion does not say who
deleted, and sign-ins, lockouts and permission changes leave no trace. This adds an append-only audit log in
both templates, written with each change, with a screen to search it. It is phase 5 of
`docs/plans/hardening-and-platform-plan.md`, and security notifications and two-factor sign-in build on it.

## Scope

**The log (new `Audit` slice, both templates)**
- `AuditLog` entity: when, action, kind of record, its id and a readable name, the changes as `jsonb`, who did
  it (id and username, copied so it survives the account's deletion), IP address and user agent (cut to a
  fixed length). Multi-tenant adds `TenantId` and whether the actor was a platform account. No foreign key
  points at the user or the record.
- Append-only: no endpoint edits or deletes an entry, and `AppDbContext` refuses to update or delete one. Only
  the retention job removes entries.
- Indexed for the list (scope, newest first) and for retention. One migration per template.
- The IP address is the visitor's real one, as the rate limiter sees it behind the trusted proxies.

**Changes to records**
- A `SaveChanges` interceptor writes one entry for each created, updated or deleted record, in the same
  transaction: the change and its entry are both saved or neither is. A soft delete is recorded as a deletion,
  and an update that changes no recorded value writes nothing.
- Recorded kinds, both templates: users, roles, language settings, translation overrides, setting overrides
  and stored files. Multi-tenant adds tenants, memberships, editions and feature values. User-facing adds SEO pages.
- Roles given to or taken from a user or member, and permissions given to or taken from a role, are recorded
  by name.
- An update keeps each changed field's old and new value; a creation or deletion keeps the record's values.
  Long values are cut, and the entry says so.
- `PasswordHash` and every `[SecretSetting]` property say only that they changed. `SecurityStamp`, the
  lockout counters, `LastSigninAt`, normalized copies and the created/updated stamps are left out. A setting is
  compared property by property, and a stored property its class no longer declares is treated as a secret.
- Every entity must be declared recorded or not recorded, and a test fails for one that is neither, so a new
  table cannot be missed. Not recorded: notifications and their read state, refresh and account tokens, the
  permission catalogue and the audit log itself.
- A recorded kind changed with `ExecuteUpdate`, `ExecuteDelete` or SQL during a request, which the interceptor
  cannot see, is recorded explicitly.
- Startup seeding and maintenance jobs are not recorded.

**Security events**
- Recorded explicitly: sign-in, failed sign-in, lockout, sign-out, sign-up, password changed, password reset,
  email change requested and confirmed. Multi-tenant adds entering and leaving a tenant, sign-in tickets
  included. Renewing a session is not recorded.
- A failed sign-in keeps its reason. For an unknown username or email the typed text is **not** stored,
  because people type passwords into that field. An attempt refused during a lockout adds no entry.
- An event is saved with the change it describes when there is one. Otherwise a failure to write it is logged
  and never blocks the sign-in or sign-out. Recording must not make a known account's failure measurably
  slower than an unknown one's.

**Which log an entry belongs to (multi-tenant)**
- Done while acting in platform scope: the platform's log only, even when it changes a tenant or its members.
- Done while acting in a tenant: the log of the tenant whose record changed, which the member endpoints allow
  to be another one, or the acting tenant when the record names none. This uses the caller's session, not a
  scope the code opened for itself.
- Failed sign-ins, lockouts, password resets and other events with no session: the tenant named by the address
  or the request, only when the account is a non-platform member of it. Everything else goes to the platform.
- A tenant's log never identifies a platform account. What one does as a member of the tenant shows as
  "Platform administrator", with no name, id, IP address or user agent, and filters and search do not reveal
  it. In a tenant's log, a failed sign-in for a platform account does not appear at all.

**Reading it**
- `GET /audit-logs`, behind a new permission `AuditLog.View` (`Allow.AuditLog_View`, mirrored in `allow.ts`),
  scope `Both` in multi-tenant. No plan feature gates it.
- Filters: date range, action, kind of record, record id and actor; search covers the actor's and the
  record's names. Newest first; only the date sorts. The answer names kinds and actions by code.
- Export uses the existing export button, its rate limit and its 10,000-row cap. When more rows match, the
  screen says that only the newest 10,000 were exported.
- A screen at `/audit-log` (`/admin/audit-log` in user-facing), registered in `auth-urls.ts` and
  `nav-items.ts`: the filters kept in the URL, and each entry opens to show its old and new values, IP address
  and browser. Actions, kinds and fields are translated in every locale; a field with no translation shows a
  readable form of its name.

**Retention**
- Setting `AuditLog` with `RetentionDays`: 180 by default, between 30 and 3,650, marked `[PlatformSetting]` in
  multi-tenant so no tenant can shorten its own history. It is edited on the settings screen.
- A daily recurring job deletes older entries of every scope in batches, as `NotificationRetentionService` does.

**Who deleted**
- `ISoftDelete` gains `DeletedBy`, filled beside `DeletedAt`, in the same migration.

**Guides**
- `docs/architecture/backend.md`, the embedded `AGENTS.md` of each template, and the `backend-entity`,
  `backend-feature` and `settings` skills say how a new entity, event or secret is declared for the log. Run
  `pnpm agents:sync`, the user-facing overlay included.

## Out of scope — do not touch

- Notifying anyone about an event, detecting a new device, and two-factor sign-in: later phases.
- Recording reads, page views, exports, refused requests (403), notification actions, Hangfire dashboard
  actions or direct database edits.
- Showing a tenant what the platform changed about it.
- Undoing a change from the log, a history tab on each record's own screen, and tamper-proofing such as hash
  chains.
- Sending entries to an outside system, and erasing one person's entries on request.
- Backfilling entries or `DeletedBy` for what happened before this.
- The rules, answers and session revocation of the endpoints being recorded.

## Done when

- `pnpm verify` passes.
- Integration tests in both templates cover:
  - creating, updating and deleting a user and a role each write one entry with the right actor, action and
    values, and a change that fails or rolls back writes none;
  - role and permission changes are recorded by name, and a soft delete as a deletion with `DeletedBy` set;
  - no password, hash, token or secret setting appears anywhere in an entry, for an email server password in
    particular;
  - each security event is written once; an unknown username is not stored; a failed write does not block a
    sign-in;
  - an entry cannot be updated or deleted through `AppDbContext`;
  - the list answers 403 without `AuditLog.View`, and its filters, search, order and validation work;
  - retention deletes only entries past the setting, in every scope.
- Multi-tenant tests also cover: a tenant never sees another tenant's or the platform's entries; a platform
  administrator's change to a tenant appears only in the platform's log; an administrator of two tenants
  changing one while acting in the other writes to the changed one; a failed sign-in reaches a tenant only
  when it was named and the account is its member; a platform account is never identified in a tenant's log,
  by filter or search either; a tenant cannot override the retention.
- An architecture test fails for an entity that is not declared recorded or not recorded.
- Vitest covers how changes are shown: a changed, a hidden and a cut value, and the untranslated field name.
- By hand, in both templates, in light and dark, at a narrow width and in a right-to-left language: change a
  user, a role's permissions and a setting, fail a sign-in, then find each entry with the filters, open it and
  export the list. In multi-tenant, do it as the platform administrator and as the tenant's.
