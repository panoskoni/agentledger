# Contributing

How to build and test the repository, how the projects are laid out, and the rules every change follows. [docs/USAGE.md](docs/USAGE.md) covers using the library and running the samples; [AGENTS.md](AGENTS.md) adds what a coding agent needs on top of this file.

## Table of contents
- [Prerequisites](#prerequisites)
- [Building](#building)
- [Projects](#projects)
- [Testing](#testing)
- [Conventions](#conventions)
- [Branches, commits and the changelog](#branches-commits-and-the-changelog)

## Prerequisites
- .NET SDK 11.0.101 or a later 11.0 feature band; `global.json` pins the version.
- Docker, for the PostgreSQL integration tests and the sample; without it, set `AGENTLEDGER_SKIP_INTEGRATION_TESTS=true` to skip the integration tests (see [README.Tests.md](README.Tests.md)).
- PowerShell 5.1 or later, or Bash, for the test scripts; the crash demo script runs in PowerShell.
- Node.js 24, only to work on the React app of the portal outside Docker.
- An internet connection for the portal and the crash demo: they sign in at Duende's public demo IdentityServer.

## Building
```powershell
git clone https://github.com/panoskoni/agentledger.git
cd agentledger
dotnet build AgentLedger.slnx
```

The build also writes the OpenAPI document of the refund agent, `AgentLedger.Samples.Portal/ClientApp/openapi/refund-agent.json`. When a change of the API changes it, write the types of the React app again and commit both files; CI fails when one of them is out of date:

```powershell
npm run generateApi --prefix AgentLedger.Samples.Portal/ClientApp
```

[docs/USAGE.md](docs/USAGE.md#local-development) shows how to run the samples and the portal from source.

## Projects
| Project | Purpose |
|---------|---------|
| `AgentLedger.Common` | The contract: `IWorkflow`, `IWorkflowContext`, `IWorkflowRunner`, `IJournalStore`, `IWorkflowCatalog`, `ITool` and `ICheckableTool`, the tool policies and retry budgets, the journal models, the error codes and the exceptions. Tool authors and store implementers reference only this project, which depends on `Microsoft.Extensions.AI.Abstractions` and nothing else. |
| `AgentLedger.Core` | The engine: `WorkflowRunner`, the step replay, the tool and model calls with their Polly retry budgets, the in-memory journal store, and the spans and metrics. |
| `AgentLedger.Hosting` | Registration in a .NET host through `AddAgentLedger()` and `AddAgentLedgerWorkflow<TWorkflow>()`, the background resumer (`AddAgentLedgerResumer()`) and the startup checks of the options and the registered workflows. |
| `AgentLedger.EntityFrameworkCore` | The PostgreSQL journal store on EF Core and Npgsql, its migrations, `AddAgentLedgerPostgreSql()` and `MigrateAgentLedgerDatabaseAsync()`. |
| `AgentLedger.Samples.RefundAgent` | An ASP.NET Core host that shows the library on a refund workflow: a model reads the request, a tool looks the order up, a person approves large refunds, and a checkable tool pays them. |
| `AgentLedger.Samples.FakePayments` | The payment API of the sample, in a service of its own: it charges every call, answers late at random, and lists the charges of an idempotency key. |
| `AgentLedger.Samples.Portal` | The portal: a backend for frontend on Duende BFF that signs users in, keeps their tokens on the server and forwards the calls of the React app in `ClientApp` to the refund agent. |
| `AgentLedger.CommonTests` | Shared fakes and workflows for the tests; it contains no tests. |
| `AgentLedger.Core.Tests` | Unit tests, the dependency rules between the projects and the error code checks. |
| `AgentLedger.Core.IntegrationTests` | Tests against PostgreSQL in a container: the store, its leases, and two hosts that share one database. |
| `AgentLedger.Samples.RefundAgent.Tests` | Tests of the refund agent's API with signed test tokens: which clients it accepts, and who may read, list, approve and settle which refund. |
| `AgentLedger.Samples.FakePayments.Tests` | Tests of the payment API on a fake clock: charges that are recorded before a late answer, orders that are always answered on time, and the lookups. |
| `AgentLedger.Samples.Portal.Tests` | Tests of the backend for frontend with a stubbed identity provider and refund agent: the sign-in, the tokens it forwards, the anti-forgery header and the security headers. |

[docs/DESIGN.md](docs/DESIGN.md) explains why the projects are split this way and which alternatives were rejected.

## Testing
```powershell
./run-tests.ps1
```

The script builds the solution and runs every test project. [README.Tests.md](README.Tests.md) describes the test projects, the naming rules and the other ways to run the tests.

## Conventions
- Keep the projects flat at the repository root and name them `AgentLedger.<Part>`.
- Pin every package version in its project file; the version of the library itself lives in `Directory.Build.props`.
- Fix every warning: Debug builds treat compiler, analyzer and code style warnings as errors.
- Use `Guid.CreateVersion7()` and `TimeProvider`; `BannedSymbols.txt` rejects the alternatives outside the test projects.
- Return normal outcomes as closed records; throw `AgentLedgerException` with a code from `ErrorCodes.json` for failures.
- Never retry a call that is not idempotent; record a timeout as an unknown outcome and check it.
- Explain every timeout value in a comment.

## Branches, commits and the changelog
- Work on `feature/<issue>-Short-Title-Case-Summary`, branched from `develop`, and open a pull request into `develop`. [docs/DESIGN.md](docs/DESIGN.md#14-branches-issues-and-releases) section 14 describes the branches and the releases.
- Write commit subjects in the imperative, without a type prefix, and end the body with the issue reference.
- Update `CHANGELOG.md` in its own commit, under `## vNext`; the release branch renames that heading to the version, such as `## 0.1.0`, because the release takes its notes from it.
