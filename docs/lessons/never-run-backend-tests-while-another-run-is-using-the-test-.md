---
scope: always
learned: 2026-09-29
---

# Never run backend tests while another run is using the test database

Every dotnet test run of Backend.Tests shares one PostgreSQL test database, and App.TearDownAsync drops it at the end. Another agent running dotnet test while pnpm verify is running makes about 100 unrelated tests fail at seeding or teardown. Run verify only once nothing else is running tests, and tell parallel subagents to read, not run, the suite. This holds within one checkout: a git worktree set up with `pnpm worktree:setup` has a test database of its own, so runs in different worktrees do not meet.
