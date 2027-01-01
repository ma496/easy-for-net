# EasyForNet

The language of the application templates.

## Language

### Tenancy

**Tenant administrator**:
An active account that is a member of a tenant and holds a role there that lets it change the roles of the tenant's members. The role need not be the built-in Admin role.
_Avoid_: Tenant owner, admin user

**Acting scope**:
Where a session is working: inside one tenant, or on the platform in no tenant. It is the session's, not the account's: a platform account can work in either.
_Avoid_: Current tenant, mode

**Wrong-scope screen**:
A screen that the session's **acting scope** cannot use, whatever permissions the account holds. Opening one is a wrong turn, not a refusal.
_Avoid_: Forbidden screen, unauthorized screen
