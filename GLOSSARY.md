# EasyForNet

The language of the application templates, and of the tooling that runs and verifies them.

## Language

### Tenancy

**Tenant administrator**:
An active account that is a member of a tenant and holds a role there that lets it change the roles of the tenant's members. The role need not be the built-in Admin role.
_Avoid_: Tenant owner, admin user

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
