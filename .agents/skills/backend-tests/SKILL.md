---
name: backend-tests
description: Write or run xUnit v3 integration tests for the API under src/backend/Tests — App/AppTestsBase fixtures, typed FastEndpoints client calls, Bogus fakers, AwesomeAssertions, the shared seeder and tenants, tenant-aware base classes, and the parallel-safety rules. Use whenever an endpoint or backend service is added or changed.
---

# Backend tests

Stack: xUnit v3 + `FastEndpoints.Testing` + AwesomeAssertions + Bogus. Tests boot the **real** host
(`AppFixture<Program>` with environment `Testing`) against a **real PostgreSQL** matching
`appsettings.Testing.json`; the Testing environment migrates on startup, `App.SetupAsync` runs
`TestsDataSeeder`, and `App.TearDownAsync` drops the database at the end of the run.

`App.PreSetupAsync` first clones the database from a template (`TestDatabaseTemplate`):
`<db>_tpl_<key>` on the same server, a copy of the database as the host leaves it — migrated and
seeded by `DataSeeder`, before `TestsDataSeeder` — keyed on the migrations, `ShareData/`, `Program.cs` and the
`Seed` configuration and rebuilt at least daily. The first run after any of those change builds the
database the long way and saves a new template; later runs skip the migrations and the platform
seed. Every failure there is logged and falls back to the long way, so a server without the right
to create databases from a template still runs the suite.

```sh
pnpm stop:api       # a running API locks the build output the test run rebuilds
dotnet test --project src/backend/Tests/Backend.Tests.csproj
dotnet test --project src/backend/Tests/Backend.Tests.csproj --filter-class "*UserCreateTests"
dotnet test --project src/backend/Tests/Backend.Tests.csproj --filter-method "*UserCreateTests.Valid_Input"
# several classes in one run, without rebuilding — the cheap way to check a change
dotnet test --project src/backend/Tests/Backend.Tests.csproj --no-build --filter-class "*UserCreateTests" --filter-class "*.Architect.*"
```

Every invocation pays a fixed start-up — host boot, the test database, the seed — of tens of
seconds whatever the filter selects, so one run of three classes costs far less than three runs
of one. Build once, then pass `--no-build` until you edit source again, and combine filters with `|`.

The host's logs are off, since tests that provoke failures would fill a passing run with stack traces.
To see them while chasing a failure, set `TEST_LOGS=1` for the run, with a filter on the failing test.

If the run fails at startup, the database is almost always the cause — check that PostgreSQL is up
and the connection string in `appsettings.Testing.json` resolves.

## Layout

Mirror the source tree: `src/backend/Tests/Features/<Feature>/Endpoints/<Area>/<Entity><Action>Tests.cs`,
and `Features/<Feature>/Core/...` for service tests. One test class per endpoint, named
`<Entity><Action>Tests`. Cross-cutting suites sit at the root (`Architect/`, `ErrorHandling/`,
`FeatureManagement/`, `Middleware/`).

## Shape of a test class

```csharp
using Backend.Features.Identity.Endpoints.Users;
using Backend.Tests.Seeder;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for the <see cref="UserCreateEndpoint"/> covering validation and successful user creation.
/// </summary>
public class UserCreateTests(App app) : AppTestsBase(app)
{
    [Fact]
    public async Task Valid_Input()
    {
        await SetAuthTokenAsync();

        var faker = new Faker<UserCreateRequest>()
            .RuleFor(u => u.Username, f => f.Internet.UserName() + f.UniqueIndex)
            .RuleFor(u => u.Email, f => f.Internet.Email() + f.UniqueIndex)
            .RuleFor(u => u.Password, f => f.Internet.Password())
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => true);
        var request = faker.Generate();
        request.Roles = [TestRoles.TestRoleId];

        var (rsp, res) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Username.Should().Be(request.Username);
    }
}
```

- Derive from `AppTestsBase(App app)` — or from a suite base built on it (below). `App` is an
  **assembly fixture** (`Tests/Meta.cs`): one host, migrated and seeded once before the first test
  and dropped after the last. The class gets no collection of its own, so xunit runs it concurrently
  with the other test classes.
- `Tests/Meta.cs` already global-imports AwesomeAssertions, xUnit, Bogus, FastEndpoints(.Testing),
  EF Core, `Backend.ErrorHandling`, `Backend.Permissions`, `Backend.Tests.Seeder`,
  `Backend.Features.Tenancy.Core.FeatureManagement` and the rest — do not re-add them per file.
- Test method names are `Pascal_Snake` describing the case: `Valid_Input`, `Invalid_Input`,
  `List_Users_Pagination`, `Delete_Default_User`.
- Internal endpoint/request types are visible because the API's `Meta.cs` grants
  `InternalsVisibleTo("Backend.Tests")`.
- Pass `TestContext.Current.CancellationToken` to any async EF/service call a test makes directly.

## Base classes

| Base | Adds |
| --- | --- |
| `AppTestsBase` | client, scope, sign-in, `TenantContext` (table below) |
| `TenancyTestsBase` (`Tests/Features/Tenancy`) | `CreateTenantAsync`, `CreateTenantRoleAsync(tenantId, params permissions)`, `CreateTenantUserAsync(tenantId, params roleIds)`, `AddTenantAdministratorAsync(tenantId)`, `AdministratorIdsAsync(tenantId)`, `CreateAccountWithoutMembershipAsync`, `CreateDualTenantMemberAsync`, `CreateEditionAsync`, `PutOnEditionAsync`, `CreateTenantOnEditionAsync`, `SignInAsAsync(username, tenantId?)`, `ClientForAsync(username, tenantId?)`, `TenantScopedAsync`, `SessionForAsync` (a renewable session), `SignInAsPlatformAdministratorEnteringAsync`, `NewTenantIdentifier()` |
| `FeatureTestsBase` (`Tests/FeatureManagement`) | stored feature values and their resolution: `SetForTenantAsync`, `SetForEditionAsync`, `ResolveForTenantAsync`, plus the feature services (`FeatureValueStore`, `FeatureValueResolver`, …) |
| `SettingsTestsBase` (`Tests/Features/Settings`) | the `Settings` collection and its layers: `SetPlatformValuesAsync`, `SetTenantValuesAsync`, `TenantClientAsync`, `PlatformClientAsync`, `StoredValuesAsync`, and a teardown that removes every platform row (see the `settings` skill) |
| `SessionRevocationTestsBase` (`Tests/Features/Identity`) | `AssertEndedAsync` / `AssertAliveAsync` over a `SessionForAsync` session, `RefreshStatusAsync`, `CreatePlatformRoleAsync` |
| `NotificationsTestsBase`, `FileTestsBase`, `LocalizationTestsBase` | the arrangements those suites repeat, and their `[Collection]` |

Anything that needs its own tenant, role or account should derive from `TenancyTestsBase` and create
it rather than reuse a seeded one. If several tests in a new area need the same setup, add an
abstract `<Area>TestsBase` on top of the closest of these.

## What `AppTestsBase` gives you

| Member | Use |
| --- | --- |
| `Client` | this test's own typed HTTP client — its bearer token is seen by no other test |
| `Service<T>()` | resolve a service in this test's scope (`Service<IRoleService>()`) |
| `DbContext` | direct EF access for arranging/asserting state, in the same scope |
| `TenantContext` | this scope's `ITenantContext`; `using var _ = TenantContext.BeginTenant(tenantId);` before writing tenant-scoped rows through `DbContext` (save-time attribution refuses them otherwise); read across tenants with `.AcrossAllTenants()` |
| `SetAuthTokenAsync(username, password, tenantId?)` | sets the Bearer header; defaults to the default tenant's administrator `tenantadmin` with `TestUsers.AdminPassword`, acting in that tenant |
| `SetPlatformAdminAuthTokenAsync()` | signs in as the platform administrator `admin`, who holds no membership and so acts in no tenant; a platform account inside a tenant is created with a membership (`SignInAsPlatformAdministratorEnteringAsync`) |
| `SwitchTenantAsync(tenantId)` | re-mints the signed-in caller's session in another tenant it belongs to |
| `MarkAsPlatformAccountAsync(userId)` | sets `User.IsPlatform` on an account the test created |
| `ClearAuthToken()` | test the unauthenticated path |
| `WaitUntilBlockedByThisTestAsync(request)` | overlap two changes: open a transaction on `DbContext`, take the lock, start the request, wait here until it is held up, make the competing change, commit, then await the request; `requests: 2` waits for a second request queued behind the first |
| `CreateAdminUserAsync(username, password)` | a fresh administrator of the default tenant (throws if it already exists) |

A token holds only the account and `sid`; roles, permissions and the tenant live in the session the
store holds, which every request reads (`SessionOfAsync(accessToken)` returns it). A change made
through an endpoint that revokes — a user's roles, a role's grants, a membership, a tenant's status or
plan — ends the affected sessions at once, so assert that the **old access token, not renewed, answers
401** and its refresh is refused, that a session the change does not name keeps working, and sign in
again (or use `SessionForAsync`) to see the new grants. A change written straight through a service or
`DbContext` revokes nothing: an existing session keeps what it was created with until it is replaced.
Tenancy concepts are in the `multi-tenancy` skill.

## Calling endpoints

Always the type-safe overloads, never raw URLs:

```csharp
var (rsp, res) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);
var (rsp, res) = await Client.GETAsync<UserListEndpoint, UserListRequest, UserListResponse>(new() { Page = 1, PageSize = 10 });
var (rsp, res) = await Client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(request);
var (rsp, res) = await Client.DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, UserDeleteResponse>(new() { Id = id });
```

For a refusal, use `ProblemDetails` as the response type and assert on the error names (the
camelCased request properties) or the error code:

```csharp
var (rsp, res) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, ProblemDetails>(request);
rsp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
res.Errors.Select(e => e.Name).Should().Equal("username", "email", "password", "firstName", "lastName", "roles");

refusal.Errors.First().Code.Should().Be(ErrorCodes.CrossTenantFileAccess.Value);
```

Plan refusals come back as 403 with `ErrorCodes.FeatureDisabled` / `FeatureLimitExceeded`; a missing
permission as 403 `PermissionDenied`. `ErrorCodes` members are `ErrorCode` structs, not strings — read
`.Value` when comparing against a response's `Code` (a plain `string`).

## Shared seed data

`Tests/Seeder` exposes what seeding created — reuse it instead of creating ad-hoc rows:

- `TestUsers`: `PlatformAdminUsername` (`admin`), `TenantAdminUsername` (`tenantadmin`),
  `AdminPassword` / `PlatformAdminPassword` (the `Seed` configuration section, read when the fixture seeds — never hardcode them), `DefaultPassword` (`Test#123`), `PlatformAdminUserId`,
  `TenantAdminUserId`, `TestUserId`, `TestOneUserId`, `TestTwoUserId`, plus `LimitedUserId`
  (one-permission member), `NoMembershipUserId` (no tenant at all) and `DualTenantUserId` (member of
  both seeded tenants).
- `TestRoles`: `AdminRoleId`, `TestRoleId`, `TestOneRoleId`, `TestTwoRoleId`, `LimitedTenantRoleId`,
  `SecondTenantAdminRoleId`, `PlatformAdminRoleId`.
- `TestTenants`: `BootstrapTenantId` (the default tenant), `SecondTenantId`.

Every seeded role except `LimitedTenantRoleId` holds every permission of its scope, so a
permission-denied test uses `LimitedTenantRoleId` or a role made with `CreateTenantRoleAsync`.

## Parallel safety

Test **classes** run in parallel against one database — one collection per class unless the class
says otherwise. This is what keeps the suite fast, so it is worth writing for:

- Never assert on absolute counts or "the first row" of a global list — assert
  `Should().Contain(...)` / `BeGreaterThanOrEqualTo(...)`, or filter to data the test created.
  A delta across two readings is no safer than an absolute count when what is being counted is
  something another class can add to.
- Make fixture data unique: Bogus `f.UniqueIndex` inside a `Faker<T>`, `Guid.NewGuid()` in
  names and keys, `NewTenantIdentifier()` for tenants. `Faker.GlobalUniqueIndex` read directly does
  not make anything unique.
- Never mutate or delete the seeded `admin` / `tenantadmin` users, the seeded roles, or the seeded
  tenants; never write feature values or editions for a seeded tenant — create a tenant.
- Do not depend on ordering between test classes.
- Use `Client` and `Service<T>()`, never the fixture's own client or root provider. `App.Client` is
  a compile error for this reason; for a second identity inside one test use `ClientForAsync` (or
  `App.CreateClient(new ClientOptions { HandleCookies = false })`).
- An override of `SetupAsync`/`TearDownAsync` must call the base implementation, which is what
  releases the test's client and scope.
- If a class genuinely shares a resource with another, give both the same `[Collection]` and say why
  in a comment. The ones that exist are `Notifications` (platform-wide notices reach every account),
  `FileManagement` (one uploads directory), `BootstrapTenant` (tests that modify the default tenant
  row), `FeatureManagement` (feature-value pruning spans the whole table), `Localization` (a platform
  text or language row changes what every tenant resolves to) and `Settings` (a platform settings row
  changes what every tenant resolves to).
- A test that uploads a file deletes it: pass the `FileUploadResponse` to `DeleteAfterTest(uploaded)`
  straight after the `POSTAsync` and before any assertion, so a failing test cleans up too, and the
  file's content is removed when the test tears down (`FileTestsBase.UploadAsync` already does this).
  Uploads land in `<ContentRoot>/uploads` under `Source/`, which nothing else clears. As a safety net,
  `RecordingStorageProvider` records every file the host saves and `App` removes whatever is left when
  the run ends, but a missed `DeleteAfterTest` is still a bug.

## Why the suite is fast

Worth knowing before changing the fixtures, because each of these is load-bearing:

- `Tests/Fakes/TestDoubles.RegisterTestDoubles` substitutes `TestPasswordHasher` for the production
  hasher and `RecordingEmailTransport` for `IEmailTransport` — behind the real `IEmailService`, it
  sends nothing but records each message with the settings it was sent with — wraps the session
  store in `FaultInjectingSessionStore` (a test can make the store unreachable for sessions or
  accounts it created itself) beside a `FaultingSessionEndedHandler`, has `AuditWriteFaults` (a test can
  make the audit entries of its own accounts fail to save), and adds the test-only probe
  setting, `PlatformSettingOverlays` and `RecordingStorageProvider` around the storage provider. The real hasher is deliberately slow and the suite
  signs in hundreds of times; `PasswordHasherTests` still pins the production parameters.
- No Hangfire worker runs under `Testing`, so enqueued jobs are stored but never executed — assert
  on what the endpoint wrote, not on a job's effect.
- Under `Testing`, `Program.cs` drops the log level to `Warning` and lifts the request rate limit,
  and the account lockout's `Auth:Lockout:Threshold` is effectively off (`int.MaxValue`) unless
  configuration sets it: every sign-in attempt is counted before its password is verified, so the
  suite's concurrent sign-ins as the seeded accounts would otherwise lock them out.
  A test that needs the limiter or the lockout to refuse derives from `RateLimitedAppTestsBase` instead: it runs on
  `RateLimitedApp`, a second host on the same database with low limits set in code
  (`RateLimitedApp.GlobalPermitLimit`, a 60-minute window). Its collection, `RateLimited`, disables
  parallelization, so xUnit runs it after every parallel collection, one class at a time: starting
  the host re-runs the platform seeder, which deletes undeclared permissions and feature values and
  reconciles the administrator roles, and must not do that under a running test. `DbCommandCounter`
  counts the commands it sends, for a test that a path does no database work. Each test exhausts a partition of its own — an account it created
  (`SignInAsNewAccountAsync`) or an address of its own (`FromAddress(client, NewClientAddress())`);
  a request naming no address gets a fresh one. A new policy's low figure goes in
  `RateLimitedApp.ConfigureApp`, as the lockout's figures do (`RateLimitedApp.LockoutThreshold`; the
  lockout tests read them from the host's `IOptions<AuthSetting>` and lock only accounts they created).
  Both defaults are in code rather than in `appsettings.Testing.json`, because that file is not in
  source control.

`dotnet test` runs on Microsoft.Testing.Platform (opted in by `test.runner` in `global.json`, required by xunit.v3 4.x): the project goes after `--project`, and filters are `--filter-class`, `--filter-method` and `--filter-namespace` (wildcards allowed; repeating one is OR, mixing kinds is AND), not `--filter`. To run the suite without the `dotnet test` host, execute the built runner directly — it also takes
`-parallelMode`, `-maxThreads` and `-class "<fully qualified name>"`:

```sh
./src/backend/Tests/bin/Debug/net11.0/Backend.Tests.exe
```

## Architecture tests

`Tests/Architect` runs with the same suite and fails on:

- cross-feature dependencies (`FeatureDependencyTests`) and direct use of a `[NoDirectUse]` class
  (`NoDirectUseTests`);
- an entity that is neither `IMayHaveTenant` nor `IHaveTenant` and is not in the written exemption
  list (`TenantScopingTests`);
- a permission requiring an undeclared feature, or a `Platform`-scoped permission requiring any
  (`PermissionFeatureDeclarationTests`);
- a file that can take a tenant administrator away without calling `ITenantAdministrationGuard`, unless it is
  in the written exemption list (`TenantAdministrationTests`);
- a file that makes an access change (the table in `docs/architecture/backend.md` lists them) without revoking the
  sessions it affects, unless it is in the written exemption list with its reason
  (`AccessChangeRevocationTests`). Exempt a file only when its callers revoke, when no session can be left holding
  the old access, or when it is the startup seeding, whose changes reach a session when it is next replaced. The
  test works per file, so a second change in a file that already revokes needs its own behaviour test.

A new service operation that makes an access change is added to the calls `AccessChangeRevocationTests` looks for,
with a sample. One that changes roles or memberships is added to the calls `TenantAdministrationTests` looks for
too, with a sample: each test keeps its own list.

`Tests/Architect/Features/Feature{A,B}` are deliberate violations used as fixtures — leave them
alone.
