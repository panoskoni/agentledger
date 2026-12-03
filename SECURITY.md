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
- The refund agent sample and the fake payment API are demos for a local machine: they have no authentication on purpose, and the compose file binds their ports to the loopback interface. A finding that needs them exposed to a network is out of scope.
