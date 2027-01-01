# EasyForNet

The language of the application templates.

## Language

### Tenancy

**Tenant administrator**:
An active account that is a member of a tenant and holds a role there that lets it change the roles of the tenant's members. The role need not be the built-in Admin role.
_Avoid_: Tenant owner, admin user

### Sessions

**Session**:
One signed-in presence of an account, acting in one tenant or in none.
_Avoid_: Login, token

**Acting tenant**:
The tenant a **Session** works in now, if any.
_Avoid_: Active tenant, current tenant

**Recorded tenant**:
The tenant a **Session** was established for, and returns to on **Renewal** if the account may act there again. It differs from the **Acting tenant** only while the account may not act there.
_Avoid_: Session tenant

**Renewal**:
Replacing a **Session** with a fresh one by redeeming its refresh token, without signing in again.
_Avoid_: Refresh
