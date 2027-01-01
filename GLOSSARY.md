# EasyForNet

The language of the application templates.

## Language

### Tenancy

**Tenant administrator**:
An active account that is a member of a tenant and holds a role there that lets it change the roles of the tenant's members. The role need not be the built-in Admin role.
_Avoid_: Tenant owner, admin user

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
