# EasyForNet

The language of the application templates, and of the tooling that runs and verifies them.

## Language

### Tenancy

**Tenant administrator**:
An active account that is a member of a tenant and holds a role there that lets it change the roles of the tenant's members. The role need not be the built-in Admin role.
_Avoid_: Tenant owner, admin user

**Membership**:
An account's place in one tenant. It exists or has been removed, and may hold any number of that tenant's roles, including none.
_Avoid_: Tenant user, assignment

**Seat**:
One unit of the number of accounts a tenant's plan allows. Every member takes one except a platform account.
_Avoid_: Licence, slot

### Sessions

**Session**:
One signed-in presence of an account, acting in one tenant or in none.
_Avoid_: Login, token

**Acting tenant**:
The tenant a **Session** works in now, if any.
_Avoid_: Active tenant, current tenant

**Acting scope**:
Where a **Session** is working: inside its **Acting tenant**, or on the platform in none. It is the session's, not the account's: a platform account can work in either.
_Avoid_: Mode

**Wrong-scope screen**:
A screen that the session's **Acting scope** cannot use, whatever permissions the account holds. Opening one is a wrong turn, not a refusal.
_Avoid_: Forbidden screen, unauthorized screen

**Recorded tenant**:
The tenant a **Session** was established for, and returns to on **Renewal** if the account may act there again. It differs from the **Acting tenant** only while the account may not act there.
_Avoid_: Session tenant

**Renewal**:
Replacing a **Session** with a fresh one by redeeming its refresh token, without signing in again.
_Avoid_: Refresh

### Running an app

**App**:
One API and its web app. This repository holds one per template; a generated project has one.
_Avoid_: Service, project, site

**Local API**:
The API of one **App**, running from this checkout.
_Avoid_: Service, server, backend (when the running process is meant)

**Adopt**:
To use a **Local API** that is already running, once its checkout, **App** and source are all proven to be the wanted ones.
_Avoid_: Reuse, attach, pick up

**Stack**:
A whole **App** (its **Local API**, web app and proxy) started for a browser check and stopped after it.
_Avoid_: Environment, dev server

### Project generation

**Template**:
One application a **Generated project** can be made from, such as multi-tenant or user-facing.
_Avoid_: Starter, boilerplate

**Template repository**:
The repository that holds every **Template** and the files they share.
_Avoid_: Template (for the whole repository)

**Generated project**:
The standalone project the CLI produces from one **Template**.
_Avoid_: Scaffolded app, output

**Layout**:
Turning a **Template** into the files of a **Generated project**, before any git or skill-link step.
_Avoid_: Scaffolding, copying
