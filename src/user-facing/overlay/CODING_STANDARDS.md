# Coding standards

What a reviewer holds a change to. Anything a compiler, linter or test already enforces is not repeated here;
style and naming are in the `coding-conventions` skill.

## Backend

- **Vertical slices.** A feature is `Features/<Feature>/{Core,Endpoints}`, found by reflection, never registered
  in `Program.cs`. Another slice is reached through an `[AllowOutside]` service interface, never its entities.
- **One endpoint is one file**: endpoint, request, validator, response and mapper together. Global usings live in
  `Meta.cs`.
- **Permissions are the only authorization input.** A new one is three edits that agree: `Permissions/Allow.cs`,
  the slice's permissions provider, the web app's `allow.ts`.
- **Queries read only what they use.** A read-only query is `AsNoTracking()` and projects with `Select`. Every
  `Skip`/`Take` follows an `OrderBy` ending on a unique column. Sortable fields are whitelisted in the validator.
- **Errors** are `this.ThrowError(ErrorCodes.X)`: the code only, never an English message.
- **Sessions are revoked when access changes.** An endpoint that makes an access change, as the table in
  `docs/architecture/backend.md` lists them, calls `ISessionRevocationService.RevokeNowOrLaterAsync` after the
  change commits; for a role's holders, with `RevokeRoleHoldersAsync`. `AccessChangeRevocationTests` fails on a file
  that does not, unless it is listed there with its reason. A new session goes through `ISessionIssuer`.
- **A resolved setting holds its secrets in plaintext**: never return, log or throw one, or pass it to a job. A
  setting naming a server to connect to is validated against internal addresses.
- **Tests** run in parallel against one database, so a test never depends on state it did not create.

## Web

- Every route is locale-prefixed. Every translator call carries its English default after `||` and comes from
  `@/i18n`.
- Server data goes through the one `appApi`, extended with `injectEndpoints`.
- A screen works in dark mode, right-to-left and at narrow widths, and shows its loading, empty and error states.

## Public pages

- A public page is a server component whose metadata comes from `buildMetadata(lang, path)`, never hardcoded.
- A write that changes what a public page shows revalidates its cached metadata.
