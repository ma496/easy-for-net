# Issue token pairs without FastEndpoints' RefreshTokenService

Both templates issue their own access and refresh token pairs, signing the access token with FastEndpoints'
`JwtBearer`, instead of subclassing its `RefreshTokenService`. That base class splits a renewal across three hooks
that pass each other nothing but the user id, so the session, its security stamp and its tenant had to travel through
`HttpContext.Items`, and every other place that issues a session had to fill the same keys in the right order. Owning
the token creation lets one module, `ISessionIssuer`, issue a session from start to finish for every caller.

## Considered Options

- **Subclass `RefreshTokenService`**: we did this, and dropped it, because of the hand-off above. What it saved us was
  signing a JWT and generating a random refresh token.

## Consequences

- The renewal route, its request and response shapes and its rate limit are ours to keep stable.
