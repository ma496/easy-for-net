Close the stored-XSS, file-ownership, email-takeover and token-leak holes found in the security audit
Status: building

The audit in `docs/plans/hardening-and-platform-plan.md` (Phase 1) found several holes. The worst is
stored XSS: any tenant member can upload an `.html` or `.svg` file, and the API serves it inline on the
app's own origin, where its script can promote the uploader to administrator. The others:
- error dialogs render API and translation text as HTML;
- a profile edit can delete a file the caller does not own;
- the account email changes without re-authentication;
- password-reset and verification tokens are written in plain text into Hangfire job arguments;
- a tenant administrator can point the tenant's SMTP server at an internal address.

This spec fixes all of them in **both templates** (`src/multi-tenant` and `src/user-facing`). Each item
is made in each template unless it says otherwise.

## Scope

### Uploads: who may upload, which files, how they are served

- **New permission `File.Upload`** (`Allow.File_Upload`), declared next to `File.Delete` in
  `FileManagementPermissionsProvider` and mirrored in the web app's `allow.ts`.
  - Multi-tenant: `Tenant`-scoped.
  - `FileUploadEndpoint` requires it for a **tenant-owned** upload (`AccountOwned = false`).
  - An **account-owned** upload (the profile image) still needs only sign-in, so every account can set
    its own picture.
  - Because the endpoint serves both kinds, the permission is checked in the handler, not in
    `Configure()`.
  - The seeded administrator roles get the permission (Default tenant's admin; user-facing admin).
- **New setting `Files`** (`FileManagementSettings`), declared through a settings provider in the
  FileManagement slice. The platform and each tenant may override it.
  - `AllowedExtensions` is a list. Its default is `png, jpg, jpeg, gif, webp, pdf, txt, csv, docx, xlsx,
    pptx, zip`.
  - The validator refuses entries that are not a plain extension (`[a-z0-9]{1,16}`).
  - The validator also refuses any extension on a fixed deny list in code that no setting can lift:
    `html, htm, xhtml, shtml, svg, svgz, xml, xsl, js, mjs, css, swf, exe, dll, bat, cmd, ps1, sh, msi,
    jar, php, asp, aspx`, plus the other browser-rendered and runnable types (`xht, xhtm, shtm, mht,
    mhtml, xslt, cjs, phtml, com, scr, pif, hta, vbs, vbe, jse, wsf, wsh, lnk, reg, cpl, msp`).
- **Upload validation** in `FileService.UploadAsync` / `FileUploadEndpoint`:
  - A file is refused with a new error code `FileTypeNotAllowed` when either is true:
    - its extension is not in the resolved `AllowedExtensions`;
    - its extension is on the deny list.
  - The stored `ContentType` is **derived on the server** from the extension
    (`FileExtensionContentTypeProvider`), never taken from the client.
  - For types with a known signature (png, jpeg, gif, webp, pdf, and zip/docx/xlsx/pptx), the first
    bytes must match. Otherwise the upload is refused with the same code.
  - A refused upload stores nothing. The rule is the same as today's plan-feature refusal.
- **Safe serving.** The same rule applies in `FileGetEndpoint`, and in user-facing also in
  `SeoImageEndpoint`:
  - Every file response carries `X-Content-Type-Options: nosniff` and
    `Content-Security-Policy: sandbox; default-src 'none'`.
  - Only png, jpeg, gif and webp are served inline. Every other file is served with
    `Content-Disposition: attachment` and its `OriginalFileName` (RFC 6266 / 5987 encoded).
  - The decision is made from the **stored file name's extension** mapped through the server's table,
    never from the stored `ContentType`. That way files uploaded before this change, with a
    client-chosen type, are served safely with no data migration.
- **Web:**
  - Upload controls (`file-upload.tsx`, `multi-file-upload.tsx`) are hidden or disabled for a
    tenant-owned upload when the caller lacks `File.Upload`. The profile image upload is unaffected.
  - `FileTypeNotAllowed` shows its translated message.
  - A **Files** card on the settings screen (`settings/_components/`) edits `AllowedExtensions`. It
    follows the existing `email-settings-card.tsx` pattern: source badge, reset to inherited.
- **Decided:**
  - A tenant may both narrow and widen its list, but never past the deny list.
  - `DataSeeder` grants `File.Upload` to the seeded admin roles of new databases only. Existing
    deployments grant it by hand.
  - In the user-facing template, ordinary signed-up visitors do not get `File.Upload`.

### Error dialogs never render text as HTML

- `lib/utils/api-error-alert.ts` builds its message list from DOM text nodes, or escapes every message,
  and passes no server or translated string through SweetAlert2's `html` or `title`.
- `lib/utils/notification.ts` (`errorAlert`, `successAlert`, …) takes plain text (`titleText`/`text`)
  by default. Every caller that passes a translated string as `title` is moved to the text form.
- A vitest pins this: a message containing `<img src=x onerror=…>` reaches the dialog as text.

### Profile image ownership

- `UpdateProfileEndpoint` accepts an `Image` only if it names a `StoredFile` that is **account-owned by
  the caller** (`OwnerUserId == caller`, `TenantId == null`). Anything else is refused with a new code
  `ProfileImageInvalid`.
- The old image is deleted only when it is account-owned by the caller. A previously stored image that
  is not (data written before this change) is left in place, not deleted.

### Changing the account email

- `UpdateProfileEndpoint` no longer changes the email. Profile updates keep name and image only.
- New endpoint `POST account/change-email` (signed in; no permission, since it is self-service):
  - The request is `{ newEmail, currentPassword }`.
  - A wrong password answers the existing invalid-password error code.
  - An address already used by another account answers `EmailAlreadyExists`.
  - On success it stores the address in new `User.PendingEmail` / `PendingEmailNormalized` columns
    (with a migration) and issues a token of the new purpose `TokenPurpose.EmailChange`.
  - It mails a confirmation link to the **new** address and a notice to the **old** address.
- New endpoint `POST account/confirm-email-change` (anonymous, token in the body):
  - It moves `PendingEmail` into `Email`, marks it verified, clears the pending fields, consumes the
    token and rotates the `SecurityStamp`.
  - After commit it **revokes every session** of the account through `ISessionRevocationService`.
  - If another account took the address in the meantime, it answers `EmailAlreadyExists` and changes
    nothing.
- Web:
  - The profile page gets a "Change email" form: new address and current password, then a
    "check your inbox" state showing the pending address.
  - New page `app/[lang]/(auth)/confirm-email-change` redeems the token and shows success or failure.
  - The RTK Query endpoints are added to the account API slice.

### No credential in a background job's arguments

- Account mail is enqueued without the token or body:
  - password reset (`ForgetPasswordEndpoint`);
  - verification (`SignupEndpoint`, `ResendVerifyEmailEndpoint`);
  - the new email-change mails.
- The job receives the user id, the purpose and the request origin. It generates the token and builds
  the body itself, when it runs.
- `IEmailBackgroundJobs` gains a typed method for this, e.g.
  `EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin)`.
- `EnqueueForPlatform` can no longer carry a link that grants access. Its doc says so.
- Subjects and bodies of these mails are unchanged apart from their content source.

### SMTP server must not be an internal address

- `EmailSettingsValidator` refuses an `SmtpServer` that is any of the following, with a new code
  `EmailSmtpServerNotAllowed`:
  - a loopback, private (RFC 1918 / RFC 4193), link-local or unspecified address;
  - a hostname that resolves to such an address;
  - a single-label hostname (`postgres`, `redis`, `api`).
- The check applies only to a **tenant** override. The platform's own value is the operator's
  configuration and may legitimately be `localhost` in development.
- `EmailService` re-checks the resolved address right before connecting with a tenant's settings, so a
  hostname cannot pass the validator and later re-resolve to an internal address (DNS rebinding).
- **Multi-tenant only.** The user-facing template's settings have no tenant layer, and the operator's
  own SMTP value is trusted there, so this item leaves that template unchanged.

## Out of scope — do not touch

- Rate limiting, lockout and timing-safe sign-in: Phase 2, a separate spec.
- Security headers on HTML pages and the reverse-proxy configuration (Caddyfiles): Phase 3. The headers
  in this spec are on **file responses only**.
- Member invitations, which replace add-member-by-GUID, and refresh-token reuse detection: their own
  later specs.
- Storage providers (`LocalStorageProvider`, `IStorageProvider`) and the plan features
  `FileManagement.Enabled` / `MaxFileSizeMb`: unchanged.
- Sessions and token issuance (`ISessionIssuer`, `TokenService`), except the new `EmailChange` purpose
  and the revocation call above.
- Email templating and localization of mail subjects and bodies.

## Done when

- `pnpm verify` passes.
- Backend integration tests, in both templates where the item applies:
  - **Upload permission:**
    - A tenant-owned upload without `File.Upload` gets 403. With it, the upload succeeds.
    - An account-owned upload by a member with no permissions succeeds.
  - **Upload types:**
    - `.html`, `.svg` and `.js` are refused with `FileTypeNotAllowed`, even when a tenant's `Files`
      setting lists them (the setting validator refuses them).
    - A `.png` whose bytes are HTML is refused.
    - An extension removed from a tenant's setting is refused in that tenant only.
    - The stored `ContentType` ignores the client's.
  - **Serving:**
    - A png comes back inline.
    - A pdf, a docx and a legacy row stored as `x.html` with `text/html` all come back as attachments.
    - Every file response carries `nosniff` and the sandbox CSP.
  - **Profile image:**
    - Setting `Image` to a tenant-owned file, or to another account's file, is refused with
      `ProfileImageInvalid`.
    - That file still exists afterwards.
  - **Email change:**
    - A wrong password is refused.
    - A taken address is refused.
    - A confirmed change moves the email, verifies it and revokes existing sessions: an old token gets
      401.
    - A reused or expired token is refused.
    - `update-profile` no longer changes the email.
  - **Job arguments:** after `forget-password`, no Hangfire job argument for that call contains the raw
    token. The test reads the enqueued job.
  - **SMTP:**
    - A tenant override to `127.0.0.1`, `10.0.0.5`, `169.254.169.254`, `redis` or `localhost` is
      refused with `EmailSmtpServerNotAllowed`.
    - The same values are accepted for the platform.
- Web vitest: `apiErrorAlert` renders a message with markup as text, and the dialog helpers pass no
  string through `html`.
- By hand in the browser, as `tenantadmin` and as a tenant member with no permissions:
  - Upload an `.html` file and see it refused with a translated message.
  - Upload a pdf and open it: it downloads, and does not render on the app's origin.
  - The member sees no tenant upload control, but can still change their profile picture.
  - Change the email from the profile page, confirm through the link (Mailpit or log output), and see
    the other session signed out.
  - Override the Files and Email settings as tenant admin and see the refusals.
  - Check each screen in dark mode and RTL.
