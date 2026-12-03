# Security policy

## Supported versions
AgentLedger is in preview. Only the latest released version gets fixes; a fix ships as a new version, not as a patch of an older one.

| Version | Supported |
|---------|-----------|
| 0.1.x | Yes |

## Reporting a vulnerability
Report a vulnerability privately through [GitHub's private vulnerability reporting](https://github.com/panoskoni/agentledger/security/advisories/new), not in a public issue. Describe the problem, the version, and the steps or code that show it.

AgentLedger is a personal project, so replies come on a best-effort basis, usually within a week. A confirmed vulnerability is fixed in a new release and published as a GitHub security advisory, with credit to the reporter unless they ask otherwise.

## Scope
- The packages `AgentLedger.Common`, `AgentLedger.Core`, `AgentLedger.Hosting` and `AgentLedger.EntityFrameworkCore`.
- The refund agent sample, the portal and the fake payment API are demos for a local machine, and the compose file binds their ports to the loopback interface. The refund agent and the portal sign users in at Duende's public demo IdentityServer, whose users and client secret are public; the fake payment API has no authentication on purpose. A finding that needs them exposed to a network, or that rests on the public demo credentials, is out of scope; a flaw in how the portal or the agent handles tokens, sessions or ownership is in scope.
- Known limits of the demo, out of scope: the portal stores its Data Protection keys in PostgreSQL unencrypted, next to the sessions they protect, and the compose file gives every service the same database user. `docs/DESIGN.md` section 19 says what a real deployment does instead.
