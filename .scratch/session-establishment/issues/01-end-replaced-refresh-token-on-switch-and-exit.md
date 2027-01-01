# 01: End the replaced session's refresh token on switch and exit

Spec: `../spec.md`, "The fault, as the first ticket". Multi-tenant template only.

**What to build:** after a tenant switch or exit, nothing from the replaced session works any more, whether or not the client uses cookies. Today a client that keeps its tokens outside cookies can redeem its old refresh token and gets a working session in the tenant it left.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] Tests written first, with a client that handles no cookies, fail on today's code: after a switch, and after an exit, the old refresh token is refused. They also assert that the old access token is refused.
- [ ] After a switch or exit, the account's session on another device still works and still renews.
- [ ] The replaced pair is revoked by the account and the caller's session id, as sign-out does. The lookup through the refresh-token cookie is removed.
- [ ] The refresh rows are deleted before the session's store record.
- [ ] The remark that admits the gap is gone, and the published contract of the reissue is true as written.
- [ ] The existing test that a switch revokes the replaced stored pair still passes, and its remarks no longer say that only a cookie client is covered.
- [ ] `pnpm verify --autostart` passes.
