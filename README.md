# AgentLedger

[![CI](https://github.com/panoskoni/agentledger/actions/workflows/ci.yml/badge.svg?branch=develop)](https://github.com/panoskoni/agentledger/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/panoskoni/agentledger?include_prereleases&label=release)](https://github.com/panoskoni/agentledger/releases)

AgentLedger is durable execution for .NET AI agents. It journals every model call and tool call of a run, so a run cut off by a crash or a deployment resumes where it stopped instead of starting again. A side effect that is not safe to repeat, such as paying a refund, is never made twice; where the tool can check whether its call took effect, it happens exactly once. The library targets .NET 11; release 0.1.0 targets .NET 10.

- **Resume on any host:** the journal lives in PostgreSQL, and leases with fencing tokens make sure two hosts never execute the same run.
- **Tool safety:** a tool is safe to retry, never retried, or checkable: after an interrupted call, the engine asks a checkable tool whether the call took effect instead of calling it again.
- **Human approvals:** a run waits for a person's decision and holds no thread while it waits.
- **Telemetry:** OpenTelemetry traces and metrics that follow the semantic conventions for generative AI.
- **A sample portal:** a React app behind a Duende BFF, where people sign in, follow their own refunds and approve the large ones.

## Table of contents
- [What you get and what you write](#what-you-get-and-what-you-write)
- [See it in two minutes](#see-it-in-two-minutes)
- [What this demonstrates](#what-this-demonstrates)
- [Architecture](#architecture)
- [Getting started](#getting-started)
- [Documentation](#documentation)
- [Roadmap](#roadmap)
- [How this project is built](#how-this-project-is-built)

## What you get and what you write
AgentLedger is a library, not a platform: it runs inside a team's own .NET app and keeps its state in the team's own PostgreSQL database, or in memory for tests and local runs. There is no server to deploy and no workflow built in. The team writes its own workflows, as many as it needs; the refund agent in this repository is a sample that shows the library on one of them.

Three words recur in this README:
- **Journal:** the record, in the database, of every step a run has finished and what it returned.
- **Replay:** a resumed run reads the results of its finished steps from the journal instead of calling the model or the tools again.
- **Lease:** a claim on a run that runs out after a while, so only one instance of the app works on a run at a time, and another takes over when that instance dies.

| | AgentLedger provides | The team writes or runs |
|---|---|---|
| **Workflows** | The interfaces of a workflow made of steps, model calls, tool calls and human approvals | Its own workflow classes, registered with `AddAgentLedgerWorkflow<TWorkflow>()` |
| **Tools** | The interfaces of a tool, with retry rules and a key per call that lets an API such as payments recognise a repeated request | The tools that call its APIs, such as payments, email or a CRM |
| **State** | The journal and its migrations, in the `agentledger` schema | The PostgreSQL database |
| **Running** | A runner that replays and resumes runs, and a background service that picks up unfinished runs (`AddAgentLedgerResumer()`) | The ASP.NET Core app or worker service that hosts them, and the endpoints and screens that start runs and decide approvals |
| **Telemetry** | Traces and metrics through `System.Diagnostics` | The OpenTelemetry setup that exports them |

The repository contains:
- **The library:** four packages. `AgentLedger.Common` holds the interfaces, `AgentLedger.Core` the engine, `AgentLedger.Hosting` the registration and the background service, and `AgentLedger.EntityFrameworkCore` the PostgreSQL store. [Getting started](#getting-started) shows a workflow and its registration.
- **The samples:** they show what a team builds on the library. `AgentLedger.Samples.RefundAgent` is an AI agent that reads a refund request with a model, waits for an approval above 100 EUR and pays the refund; `AgentLedger.Samples.FakePayments` is a payment API that answers some charges too late on purpose, after recording them; `AgentLedger.Samples.Portal` is a web app where people sign in, follow their refunds and approve them, over the refund agent's API. They run on a developer's machine and are not a production deployment.

Not included: a user interface for operators; a way to list or search runs in the library, so the refund agent keeps its own list of refunds ([docs/DESIGN.md](docs/DESIGN.md#19-a-portal-with-sign-in-over-the-refund-workflows) section 19); steps that run in parallel (postponed in [section 15](docs/DESIGN.md#15-runs-steps-and-the-journal)); and a store other than PostgreSQL and the one in memory.

## See it in two minutes
You need Docker, PowerShell and an internet connection, because the demo signs in at Duende's public demo IdentityServer; the .NET SDK is not needed. The crash demo asks the refund agent sample for a refund of 60 EUR. The agent crashes right after the payment API charged it, before the journal recorded the call. Then the agent starts again and finishes the run without paying a second time.

```powershell
git clone https://github.com/panoskoni/agentledger.git
cd agentledger
docker compose up --detach --build --wait
./demo/crash-demo.ps1
```

The script ends with these lines (Docker Compose adds its own lines in between):

```text
Asked for a refund of order-1002; run <run id>.
The refund agent crashed after the payment; the payment API holds 1 charge for the run.
Starting the refund agent again...
The run completed after the restart with charge ch_<charge id>, and the payment API holds exactly 1 charge for it: the refund was paid once.
Traces: http://localhost:18888
```

The Aspire dashboard on `http://localhost:18888` shows the resumed run: two steps come from the journal, and the payment step looks the charge up with `GET charges` instead of paying again.

![The resumed run of the crash demo in the Aspire dashboard: the payment step checks the charge instead of paying again](docs/images/crash-demo-trace.jpg)

The same compose file runs the portal on `http://localhost:8082`: alice files refunds, and bob approves the large one and settles a payment whose outcome is unknown. [docs/WALKTHROUGH.md](docs/WALKTHROUGH.md) follows both through it.

![Alice files two refunds; the large one waits for an approval](docs/images/portal-alice.gif)

![Bob approves the large refund, and the agent pays it](docs/images/portal-bob.gif)

## What this demonstrates
- **Leases and fencing tokens:** two hosts with their resumers on one PostgreSQL database execute every step of 20 runs exactly once, and a host takes over the run of a host that died once its lease expired ([TwoHostsTests.cs](AgentLedger.Core.IntegrationTests/Hosting/TwoHostsTests.cs)). A host whose lease was taken over can no longer write (`AppendStepAsync_GivenAnOldFencingToken_ShouldThrowLeaseLost` in [PostgreSqlJournalStoreTests.cs](AgentLedger.Core.IntegrationTests/Stores/PostgreSqlJournalStoreTests.cs)).
- **Resume without repeating work:** a stop at the start of every step of a run still runs each step exactly once (`ResumeAsync_GivenAStopAtTheStartOfEachStep_ShouldRunEveryStepExactlyOnce` in [WorkflowRunnerTests.cs](AgentLedger.Core.Tests/Services/WorkflowRunnerTests.cs)).
- **Checkable tools and the unknown outcome:** a tool that is not safe to repeat gets a started record before its call. After an interruption, a [checkable tool](AgentLedger.Common/Abstractions/ICheckableTool.cs) is checked, and an outcome that stays unknown stops the run for a person to settle ([WorkflowContext.cs](AgentLedger.Core/Services/WorkflowContext.cs)), which an approver does in the portal. A payment whose answer was lost is checked instead of charged again (`CallToolAsync_GivenAPaymentThatTimesOutAfterCharging_ShouldCheckInsteadOfChargingAgain` in [WorkflowContextTests.cs](AgentLedger.Core.Tests/Services/WorkflowContextTests.cs)).
- **A journal that does not guess:** a recorded value that no longer matches its type stops the resume and leaves the run running, instead of going on with a default in its place (`StepAsync_GivenARenamedMemberOfARecordedResult_ShouldStopTheResumeUntilTheNameIsKept` in [WorkflowContextTests.cs](AgentLedger.Core.Tests/Services/WorkflowContextTests.cs)).
- **OpenTelemetry for generative AI:** `invoke_workflow` and `execute_tool` spans with `gen_ai.*` attributes, and a resumed run that links to the trace that created it ([RunTelemetry.cs](AgentLedger.Core/Diagnostics/RunTelemetry.cs), [RunTelemetryTests.cs](AgentLedger.Core.Tests/Diagnostics/RunTelemetryTests.cs)).
- **Sign-in behind a backend for frontend:** authorization code with PKCE, tokens in a server-side session, `X-CSRF: 1` on every call and a SameSite Strict cookie ([PortalBffExtensions.cs](AgentLedger.Samples.Portal/Extensions/PortalBffExtensions.cs)), and a Content Security Policy ([SecurityHeadersExtensions.cs](AgentLedger.Samples.Portal/Extensions/SecurityHeadersExtensions.cs)). The refund agent answers the refund of another user with 404, accepts only tokens of the clients it knows, and lets no approver decide their own refund ([RefundsHandlerTests.cs](AgentLedger.Samples.RefundAgent.Tests/Handlers/RefundsHandlerTests.cs)). Tests run the portal through a complete sign-in and prove that nothing but the counts of the landing page is open ([RefundsHandlerTests.cs](AgentLedger.Samples.Portal.Tests/Handlers/RefundsHandlerTests.cs)).
- **CI:** builds and tests on Linux and Windows, in Debug and Release, with warnings as errors in Debug and [banned symbols](BannedSymbols.txt); runs the crash demo as a job; checks the public API of the packages against release 0.1.0 ([ci.yml](.github/workflows/ci.yml)).
- **Design decisions with the alternatives rejected:** [docs/DESIGN.md](docs/DESIGN.md) records each decision and why the other options lost.

Why not Temporal or Azure Durable Functions? Each brings a server or a hosting model of its own, while AgentLedger fits into the host and the database a team already runs; [docs/DESIGN.md section 1](docs/DESIGN.md#1-purpose) records this decision.

## Architecture
```mermaid
flowchart TB
    caller["Caller<br/>controller or message handler"]
    resumer["WorkflowResumer<br/>AgentLedger.Hosting"]
    subgraph core["AgentLedger.Core"]
        runner["WorkflowRunner"] --> context["WorkflowContext<br/>replays recorded steps,<br/>journals new ones"]
    end
    caller -- "StartAsync, EnqueueAsync,<br/>DecideAsync, SettleOutcomeAsync" --> runner
    resumer -- "claims runs under a lease<br/>and resumes them" --> runner
    context -- "CallModelAsync" --> model["IChatClient"]
    context -- "CallToolAsync" --> tools["ITool, ICheckableTool"]
    context -- "steps and<br/>WaitForApprovalAsync" --> journal[("IJournalStore<br/>in memory or PostgreSQL")]
    runner <--> journal
    core -. "spans and metrics" .-> otel["OpenTelemetry"]
```

- A workflow runs inline with `StartAsync`, or later on any host with `EnqueueAsync` and the resumer.
- Every step goes into the journal once it ends; a resumed run replays the recorded steps and executes only the rest.
- A run executes under a lease, so two hosts never execute it at the same time, and a host that lost its lease can no longer write.

## Getting started
The packages are files of each [GitHub release](https://github.com/panoskoni/agentledger/releases); they are not on nuget.org. Download the `.nupkg` files into a folder, add it as a package source with the `nuget.config` in [docs/USAGE.md](docs/USAGE.md#installation), and add `AgentLedger.Hosting` and `AgentLedger.EntityFrameworkCore`. The 0.x versions are previews: the API can change between minor versions, so give all AgentLedger packages the same version.

A workflow is a class whose side effects run in named steps:

```csharp
public class OrderConfirmationWorkflow(IOrderService orders, IMailService mail) : IWorkflow<Guid, string>
{
    public string Name => "order-confirmation";

    public async Task<string> RunAsync(IWorkflowContext context, Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await context.StepAsync("look-up-order", token => orders.GetAsync(orderId, token), cancellationToken);
        await context.StepAsync("send-confirmation", token => mail.SendConfirmationAsync(order, token), cancellationToken);

        return order.Number;
    }
}
```

The host registers AgentLedger, the PostgreSQL store, the resumer and the workflow:

```csharp
services.AddAgentLedger();
services.AddAgentLedgerPostgreSql(configuration.GetConnectionString("AgentLedger")!);
services.AddAgentLedgerResumer();
services.AddAgentLedgerWorkflow<OrderConfirmationWorkflow>();

var app = builder.Build();
await app.Services.MigrateAgentLedgerDatabaseAsync();
```

A run that stops halfway resumes after its last recorded step, so `look-up-order` does not run again when the host stopped before `send-confirmation`. Next:

- [Runs and resumes](docs/USAGE.md#runs-and-resumes), and [the PostgreSQL store and the resumer](docs/USAGE.md#the-postgresql-store-and-the-resumer)
- [Tools and their safety](docs/USAGE.md#tools-and-their-safety)
- [Model calls](docs/USAGE.md#model-calls)
- [Approvals](docs/USAGE.md#approvals)
- [Telemetry](docs/USAGE.md#telemetry)
- [The refund agent sample and its API](docs/USAGE.md#refund-agent-sample), and the [crash demo by hand](docs/USAGE.md#crash-demo)
- [The portal](docs/USAGE.md#portal)

## Documentation
- [docs/USAGE.md](docs/USAGE.md): installation, workflows, tools, model calls, approvals, telemetry, the samples and local development.
- [docs/WALKTHROUGH.md](docs/WALKTHROUGH.md): alice and bob through the portal, with screenshots.
- [docs/DESIGN.md](docs/DESIGN.md): the design decisions and the alternatives rejected.
- [CONTRIBUTING.md](CONTRIBUTING.md): prerequisites, building, the projects, testing and the conventions.
- [README.Tests.md](README.Tests.md): the test projects, the naming rules and the ways to run the tests.
- [CHANGELOG.md](CHANGELOG.md): the changes of every release.
- [SECURITY.md](SECURITY.md): the supported versions and how to report a vulnerability.
- [AGENTS.md](AGENTS.md): the commands, the rules and the conventions for coding agents that work in this repository.

## Roadmap
Done:
- [#1](https://github.com/panoskoni/agentledger/issues/1) Solution skeleton, build settings and CI
- [#2](https://github.com/panoskoni/agentledger/issues/2) Durable step journal and run resume
- [#3](https://github.com/panoskoni/agentledger/issues/3) Model calls, tool safety and retry budgets
- [#4](https://github.com/panoskoni/agentledger/issues/4) PostgreSQL store, background resumer and approvals
- [#5](https://github.com/panoskoni/agentledger/issues/5) Tracing, the refund agent sample and release 0.1.0
- [#17](https://github.com/panoskoni/agentledger/issues/17) A portal with sign-in over the refund workflows
- [#19](https://github.com/panoskoni/agentledger/issues/19) Present the project to the people who evaluate it
- [#20](https://github.com/panoskoni/agentledger/issues/20) Harden run creation, leases and the public API for release 0.2.0
- [#21](https://github.com/panoskoni/agentledger/issues/21) Complete the portal: settle unknown payments, test the BFF, generate the API types
- [#24](https://github.com/panoskoni/agentledger/issues/24) A guide for coding agents
- [#37](https://github.com/panoskoni/agentledger/issues/37) Move the libraries, the samples and the tests to .NET 11

Next:
- Publishing to nuget.org (postponed, see [docs/DESIGN.md](docs/DESIGN.md#18-tracing-the-refund-agent-sample-and-release-010) section 18)

## How this project is built
I designed AgentLedger and made every architecture decision; `docs/DESIGN.md` records the decisions and the alternatives I rejected. The implementation is written with agentic AI tooling under my direction, and every change reaches `develop` through a pull request that I review and merge. [AGENTS.md](AGENTS.md) gives the agents the commands, the rules of the library and the conventions they follow, and the decisions they leave to me. The issues, the design notes and the review of every change are mine; the history shows the implementation of the first milestones in one focused day in December 2026, and the work goes on in public through the issues of the roadmap.
