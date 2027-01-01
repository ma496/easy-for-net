# One answer to "may this account open this screen, and if not, where does it go?"

Status: ready-for-agent

Terms in bold are defined in `GLOSSARY.md`.

## Problem Statement

In the multi-tenant web app, four places decide whether an account may open a screen: the root guard, the sidebar, the global search and the breadcrumbs. The three menus repeat one lookup; the guard uses its own four ordered redirects inside an effect. The rules they call are tested, but the order of the redirects is not, and nothing checks that the files declaring screens, permissions, menu entries and scopes agree.

Accounts already see wrong results:

- Inside a tenant, a link to a tenant's update screen lands on `/unauthorized`. It is a **wrong-scope screen**, so it should land on the dashboard, like the other platform screens. Its path is missing from the platform-only declarations.
- An ordinary account with no usable tenant gets inconsistent answers from the tenancy screens: `/unauthorized` when the session names no tenant, and no redirect from a tenant's detail or members screen when its tenant was lost. In that second case the full sidebar stays, but nearly every link in it goes to the tenant picker.

In the user-facing web app the guard is already a pure, tested function, but its three menus repeat the lookup. They also miss the rule that every admin screen needs `Admin.Access`. Nobody sees this today, because the menus render only inside the guarded admin area.

## Solution

Each web app gets one pure module that answers the question. The guard follows its answer, and the menus offer an entry only when the account may open that screen. A menu and the guard can then no longer disagree.

An account that opens a screen it may not use always lands in the place that fits the reason:

| Reason, in the order it is checked (multi-tenant) | Destination |
|---|---|
| An ordinary account has no usable tenant, and the screen needs one | `/select-tenant` |
| It is a **wrong-scope screen** | `/` |
| The session lacks a permission the screen needs | `/unauthorized` |

## User Stories

1. As a tenant administrator, I want a link to a tenant's update screen to land on my dashboard, so that I am not told I lack a permission nobody could give me.
2. As a platform administrator working inside a tenant, I want every platform-only screen to land on that tenant's dashboard, so that a bookmark from the other **acting scope** is treated as a wrong turn.
3. As a platform administrator in no tenant, I want the users, roles, tenants, editions, localization, settings, audit log and notification screens to stay open when I hold their permissions, so that my work is unaffected.
4. As a platform administrator in no tenant, I want a screen that needs a tenant to land on my dashboard, so that I am not sent to a tenant picker I do not need.
5. As an account whose tenant was suspended or deleted, or that left it, I want any screen that needs a tenant to send me to the tenant picker, so that I can go to a tenant that is still mine.
6. As an account whose session names no tenant, I want the tenancy screens to send me to the tenant picker too, so that I get the same answer everywhere.
7. As an account with no usable tenant, I want my profile, password, tenant picker and the anonymous screens to stay open, so that I can still manage my account.
8. As an account lacking a screen's permission in the right **acting scope**, I want to land on `/unauthorized`, so that I know to ask for access.
9. As a signed-in user, I want the sidebar to list only screens I can open, so that no link bounces me elsewhere.
10. As a signed-in user, I want global search to offer only screens I can open, so that every result works.
11. As a signed-in user, I want a breadcrumb ancestor I cannot open shown as plain text, so that the trail stays readable without a dead link.
12. As a user reading in a non-default language, I want every redirect to keep my language and use its normal address, so that I am not switched or sent to an odd URL.
13. As a user opening an address that matches no screen, I want the 404 view, so that a mistyped address is not mistaken for a refusal.
14. As an admin of a user-facing app, I want the menus to follow the same rule as the guard, `Admin.Access` included, so that both always agree.
15. As a visitor to a user-facing app, I want the existing sign-in and `/unauthorized` redirects to stay as they are, so that nothing I rely on changes.
16. As a developer, I want one module to call for screen access, so that I do not assemble the lookup myself.
17. As a developer, I want the order of the redirects pinned by tests, so that I can change a rule safely.
18. As a developer adding a screen, I want a test to fail when a declaration is missing or contradicts another, so that I find out before a user does.
19. As a developer adding a platform-scoped screen, I want a test to fail when it is not declared platform-only, so that this fault cannot return.
20. As a developer of a generated project, I want these tests to pass with and without the component examples, so that a new project starts green.
21. As a coding agent, I want the skills and architecture docs to describe the one module, so that I register a screen correctly.

## Implementation Decisions

### The module

- Each template gets a `screen-access` module among the web app's shared utilities. It lives there rather than with the layouts because the breadcrumbs, a UI component, need it. The templates share no code.
- It holds only the decision. Screens, menu entries, search entries and scope rules stay declared where they are: the request proxy reads the screen registry and must not pull in icons, and the generator strips marked example regions per file.
- It is pure: no router, no store access, no effects.

### Multi-tenant

- The interface is two functions. Both take the auth state and a path without its locale segment, which may contain `{id}`, as menu entries do:
  - `screenRedirect` returns the destination, or `null` to stay. With nobody signed in it returns `null`, because that case belongs to the proxy.
  - `canOpenScreen` is true only when somebody is signed in and `screenRedirect` returns `null`.
- The order of the checks is part of the module's implementation, as in the table above. Callers never see or repeat it.
- The root guard keeps its waiting conditions (service available, account info settled, path matches a screen) and only follows the destination.
- The guard uses the shared locale helpers to remove and restore the locale. The dashboard redirect in a non-default language becomes `/ur`, not `/ur/`.
- The sidebar, search and breadcrumbs call `canOpenScreen`. Their other rules stay: hidden entries, headings with no address, and parents left with no children.
- With nobody signed in, `canOpenScreen` refuses every screen. Today the menus still offer entries that need no permission in that state; this small change is intended.
- A tenant's update screen joins the platform-only declarations.
- The platform tenancy screens stop counting as screens that need no tenant. For platform accounts in no tenant nothing changes, because those screens are also declared usable in platform scope.
- The shared utilities barrel stops exporting the lower-level scope rules that only the new module uses. It keeps what other code still calls, such as the post-sign-in landing.
- Comments that describe the old arrangement move with the rule or are corrected.

### User-facing

- The existing guard decision and its test move into the `screen-access` module. `decideGuardRedirect` keeps its name, inputs and destinations.
- The module adds a `canOpenScreen` with the same signature as the multi-tenant one, built on `decideGuardRedirect`. The three menus call it, which brings in the `Admin.Access` rule.

### Documentation

- Update every shipped skill and architecture document that describes these rules, names the moved module, or points to the lower-level scope rules. Shared and overlay copies are both updated.
- The template-maintenance skill lists where example regions are marked; add the new one.

## Testing Decisions

A good test here gives an account and a path and checks the destination. It does not check which helper was called or read the source as text. Nothing is rendered: these apps have no component tests.

There are two seams.

**1. The `screen-access` module**

- Multi-tenant: a table of account kinds against screens. The kinds are:
  - a platform account in no tenant
  - a platform account inside a tenant
  - an ordinary member
  - an ordinary account with no tenant
  - an ordinary account whose tenant was lost
  - nobody signed in
- The table pins every destination. It includes cases where two reasons apply at once, which pins the order.
- It includes the reported fault, and both tenancy-screen cases for an account with no usable tenant.
- It checks that `canOpenScreen` agrees with `screenRedirect`, and that paths containing `{id}` work.
- User-facing: the existing guard cases move unchanged, and `canOpenScreen` gets cases for an admin screen that no registry entry names.
- The tenant picker's test currently reads the guard's source for two checks. Table cases replace them; its other checks stay.
- The existing tests that treat the tenancy screens as needing no tenant change with the rule.

**2. The declarations**, with one agreement test per template:

- Every search entry and every screen in the registry appears among the menu entries, hidden ones included.
- Every menu entry is in the screen registry, or on a short list in the test of screens that need no permission of their own.
- Multi-tenant only: the test lists the scope of each permission the registry uses, and an unlisted permission fails. A screen needing a platform-scoped permission must be unavailable inside a tenant. A screen needing a both-scoped one must be available in either **acting scope**. A screen needing a tenant-scoped one must be unavailable in platform scope.
- The scope list is written by hand, because parsing the API's source would be brittle. A wrong scope typed into it would go unnoticed; this was accepted.
- Example screens named in a test sit inside the marked example regions, so the tests hold in a generated project either way.

Prior art: the user-facing guard test, the tenant-routing tests, the permission mirror test (a handwritten copy of an API catalogue), and the audit log checks on the menu entries.

Before calling it done, run `pnpm verify --autostart` and the generator's tests, and check these in the browser:

- Inside a tenant, a tenant's update address lands on the dashboard.
- The sidebar, search and breadcrumbs look unchanged for a platform administrator and a tenant administrator.
- A redirect in a non-default language keeps the language.

## Out of Scope

- Showing the loading screen while a redirect is under way. The multi-tenant app briefly renders the screen first. This is worth doing, but it is a separate visible change.
- The landing after sign-in.
- The request proxy, and all API code.
- Merging the declaration files, or deriving a screen's scope from its permissions at run time.
- Sharing code between the templates.
- Permission checks on buttons and row actions inside a screen.

## Further Notes

- The current behaviour was confirmed by running today's rules over the registered screens for five kinds of account. The tenant update screen was the only platform-scoped screen missing from the platform-only declarations.
- The app already hides its own links to that screen inside a tenant, so the fault is reached from a bookmark or a pasted link.
- The API drops platform-scoped permissions from every tenant session, so platform accounts inside a tenant are affected too. No API change is needed.
- No ADR: the decision is easy to reverse.
