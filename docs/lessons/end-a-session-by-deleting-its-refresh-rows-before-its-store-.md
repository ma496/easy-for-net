---
scope: session
learned: 2026-09-29
---

# End a session by deleting its refresh rows before its store record

Every path that ends a session (SessionRevocationService, signout, refresh, tenant switch/exit) deletes AuthToken rows first and the ISessionStore record second; nothing can then renew a session whose record outlived a store failure. A kept record is rewritten with ISessionStore.ReplaceAsync, never CreateAsync, which would bring back a session ended in the meantime. New revocation code must go through ISessionRevocationService after commit. A new issuance point calls ISessionIssuer.IssueAsync and nothing else: it stores the session and its refresh row, ends the session being replaced in the order above, and withdraws the new one when any later step fails, so no caller repeats those steps.
