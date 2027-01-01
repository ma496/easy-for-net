---
scope: token
learned: 2026-09-29
---

# FastEndpoints JWTs carry NameIdentifier as the full claim URI

Tokens signed with FastEndpoints JwtBearer.CreateToken, as ISessionIssuer does, write ClaimTypes.NameIdentifier under its full schemas.xmlsoap.org URI, not 'nameid', while a raw 'sid' stays 'sid'. Tests that decode a token payload should use TestsHelper.PayloadOf and assert on those exact keys; session authority lives in ISessionStore, not in the token.
