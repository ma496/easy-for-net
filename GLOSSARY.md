# EasyForNet

The language of the application templates.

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
