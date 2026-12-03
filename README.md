# AgentLedger

[![CI](https://github.com/panoskoni/agentledger/actions/workflows/ci.yml/badge.svg?branch=develop)](https://github.com/panoskoni/agentledger/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/panoskoni/agentledger?include_prereleases&label=release)](https://github.com/panoskoni/agentledger/releases)

AgentLedger records every step of an AI agent workflow in a journal, so a run that stops halfway (a crash, a deployment, a timeout) resumes where it stopped instead of starting again. Model calls and tool calls are steps like any other: a finished step is never executed again, and a step that was interrupted in the middle of a call that is not safe to repeat is checked instead of called a second time. The library targets .NET 10. Runs, steps, model calls, tools with their safety rules and retry budgets, approvals and the background resumer work with an in-memory store and a PostgreSQL store, where hosts that share one database never execute the same run. Runs and steps produce OpenTelemetry traces and metrics, and a refund agent sample shows it all with a crash demo: the host crashes right after it paid a refund, starts again, and does not pay it twice. A React portal behind a backend for frontend lets people sign in and follow their own refunds, and lets an approver decide the large ones.

## Table of contents
- [Architecture](#architecture)
- [Prerequisites](#prerequisites)
- [Installation](#installation)
- [Telemetry](#telemetry)
- [Local development](#local-development)
- [Testing](#testing)
- [Conventions](#conventions)
- [Container build](#container-build)
- [Portal](#portal)
- [TODOs](#todos)
- [How this project is built](#how-this-project-is-built)

## Architecture
```mermaid
flowchart LR
    caller["Caller<br/>controller or message handler"] -- "StartAsync, EnqueueAsync,<br/>DecideAsync, SettleOutcomeAsync" --> runner
    resumer["WorkflowResumer<br/>AgentLedger.Hosting"] -- "claims runs under a lease<br/>and resumes them" --> runner
    subgraph core["AgentLedger.Core"]
        runner["WorkflowRunner"] --> context["WorkflowContext<br/>replays recorded steps,<br/>journals new ones"]
    end
    context -- "CallModelAsync" --> model["IChatClient"]
    context -- "CallToolAsync" --> tools["ITool, ICheckableTool"]
    context -- "WaitForApprovalAsync" --> journal
    runner <--> journal[("IJournalStore<br/>in memory or PostgreSQL")]
    context <--> journal
    core -. "spans and metrics" .-> otel["OpenTelemetry"]
```

- A workflow runs inline with `StartAsync`, or later on any host with `EnqueueAsync` and the resumer.
- Every step goes into the journal once it ends; a resumed run replays the recorded steps and executes only the rest.
- A run executes under a lease, so two hosts never execute it at the same time, and a host that lost its lease can no longer write.

## Prerequisites
- .NET SDK 10.0.401 or a later 10.0 feature band; `global.json` pins the version.
- Docker, for the PostgreSQL integration tests and the sample; without it, set `AGENTLEDGER_SKIP_INTEGRATION_TESTS=true` to skip the integration tests (see `README.Tests.md`).
- PowerShell 5.1 or later, or Bash, for the test scripts; the crash demo script runs in PowerShell.
- Node.js 24, only to work on the React app of the portal outside Docker.
- An internet connection for the portal and the crash demo: they sign in at Duende's public demo IdentityServer.

## Installation
The packages are files of each [GitHub release](https://github.com/panoskoni/agentledger/releases) from version 0.1.0 on; they are not on nuget.org. A release candidate such as `0.1.0-rc.1` is a prerelease. The 0.x versions are previews: the API can change between minor versions.

Download the `.nupkg` files of a release into a folder next to the solution, from the release page or with the GitHub CLI:

```powershell
gh release download v0.1.0 --repo panoskoni/agentledger --pattern "*.nupkg" --dir packages/agentledger
```

A `nuget.config` beside the solution adds the folder as a package source. The mapping restores `AgentLedger.*` from that folder only, so another source can never hand out a package of the same name:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="agentledger" value="packages/agentledger" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
    <packageSource key="agentledger">
      <package pattern="AgentLedger.*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

The file replaces the package sources of the folder it is in. A host that restores from other feeds too, such as a private feed or a mirror, adds each of them back with a mapping of its own; with source mapping on, a feed that no pattern maps is not used at all.

Then add the packages, with the version of the release you downloaded, for example `--version 0.1.0-rc.1` for a release candidate:

```powershell
dotnet add package AgentLedger.Hosting --version 0.1.0
dotnet add package AgentLedger.EntityFrameworkCore --version 0.1.0
```

`AgentLedger.Hosting` brings `AgentLedger.Core` and `AgentLedger.Common`; a project that only implements tools or a store references `AgentLedger.Common` alone.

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

The host registers AgentLedger and the workflow:

```csharp
services.AddAgentLedger();
services.AddAgentLedgerWorkflow<OrderConfirmationWorkflow>();
```

A caller gets the runner and the workflow from the container, then starts and resumes runs through `IWorkflowRunner`:

```csharp
public class OrderConfirmationHandler(IWorkflowRunner runner, OrderConfirmationWorkflow workflow)
{
    public Task<Guid> ConfirmAsync(Guid orderId, CancellationToken cancellationToken)
    {
        return runner.StartAsync(workflow, orderId, cancellationToken);
    }

    public Task<WorkflowRun> ResumeAsync(Guid runId, CancellationToken cancellationToken)
    {
        return runner.ResumeAsync(runId, cancellationToken);
    }
}
```

- A run that stopped halfway resumes after its last recorded step, so `look-up-order` does not run again when the host stopped before `send-confirmation`.
- `StartAsync` runs the workflow inline and returns the id once the run completes, fails or its host stops. It refuses a workflow that is not registered, because its run could never be resumed.
- A step that throws fails with `StepFailedException`, on the first attempt and on every replay. A workflow may catch it and go on; one that does not fails with the error of the step.
- A store that fails to write and a host that stops leave the run running, so it can be resumed; only the code of the workflow fails a run.
- A run is executed by one caller at a time. The caller holds a lease on the run and renews it while it executes; another caller or host is refused until the lease ends, and a host that lost its lease can no longer write to the journal of the run.
- The in-memory store keeps runs only while the process lives; the PostgreSQL store keeps them in a database that several hosts can share.

The PostgreSQL store replaces the in-memory one, and the resumer executes enqueued runs, runs whose host stopped and runs that were decided or settled:

```csharp
services.AddAgentLedger();
services.AddAgentLedgerPostgreSql(configuration.GetConnectionString("AgentLedger")!);
services.AddAgentLedgerResumer();
services.AddAgentLedgerWorkflow<RefundWorkflow>();

var app = builder.Build();
await app.Services.MigrateAgentLedgerDatabaseAsync();
```

- The tables live in the `agentledger` schema. `MigrateAgentLedgerDatabaseAsync` applies the migrations of the package; a deployment that migrates on its own can run `dotnet ef migrations script` against the `AgentLedger.EntityFrameworkCore` project instead.
- `EnqueueAsync` stores a run and returns its id at once; a resumer on any host executes it. `StartAsync` still executes the run inline.
- The resumer looks for work every 10 seconds and executes at most 4 runs at once by default; `ResumerOptions` changes both. A host that crashed keeps its lease for at most 30 seconds; the next look of another host's resumer with a free slot then takes its runs over, so within about 40 seconds by default.

A workflow waits for a person with `WaitForApprovalAsync`. The run stops with `RunStatus.Waiting` and holds no thread while it waits:

```csharp
var decision = await context.WaitForApprovalAsync("approve-refund", $"Refund {request.Amount} EUR for {request.OrderId}.", TimeSpan.FromDays(1), cancellationToken);
if (decision is ApprovalDecision.Rejected)
{
    return "not refunded";
}
```

The person's answer reaches the run through the runner, from a controller or a message handler:

```csharp
await runner.DecideAsync(runId, "approve-refund", new ApprovalDecision.Approved { DecidedBy = user.Email }, cancellationToken);
```

- The decision is journaled, and the resumer goes on with the run; on every later resume the workflow gets the same decision without waiting again.
- An approval that gets no decision before its deadline ends the run with `RunStatus.Expired`, and a late decision is refused.
- A run that stopped with `RunStatus.OutcomeUnknown` waits for a person who looked the call up elsewhere, such as in the dashboard of the payment provider. `SettleOutcomeAsync` records what they found and the run goes on: with `OutcomeSettlement<TOutput>.TookEffect` the step returns the output given, and with `DidNotTakeEffect` it throws `StepFailedException` with the reason, which the workflow may catch. `TOutput` must be the output type of the tool; a `TookEffect` of another type is refused with `AGLC0304-02`, and the outcome stays unknown.

A tool declares how it behaves when its call is repeated. A payment API that does not deduplicate is never retried, but its charges can be looked up, so it is checkable:

```csharp
public class ChargeCardTool(IPaymentClient payments) : ICheckableTool<ChargeRequest, Charge>
{
    public string Name => "charge-card";

    public ToolPolicy Policy => ToolPolicy.Checkable;

    public Task<Charge> InvokeAsync(ChargeRequest input, ToolCall call, CancellationToken cancellationToken = default)
    {
        return payments.ChargeAsync(input.OrderId, input.Amount, call.IdempotencyKey, cancellationToken);
    }

    public async Task<ToolCheck<Charge>> CheckAsync(ChargeRequest input, ToolCall call, CancellationToken cancellationToken = default)
    {
        var charge = await payments.FindChargeAsync(call.IdempotencyKey, cancellationToken);

        return charge is null ? new ToolCheck<Charge>.NotDone() : new ToolCheck<Charge>.Done(charge);
    }
}
```

A workflow asks the model and calls the tool through its context:

```csharp
var response = await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, request.Text)], cancellationToken: cancellationToken);
var charge = await context.CallToolAsync(chargeCard, new ChargeRequest(request.OrderId, request.Amount), cancellationToken);
```

- A model call is retried within its budget, and its response is journaled, so a resumed run never sends the prompt of a finished step again. The chat client must not invoke functions itself; the workflow calls each tool the model asks for with `CallToolAsync`.
- A tool that is safe to retry is retried within its budget. A tool that is never retried or checkable gets a started record before its one call, so a call that times out, fails or is cut off by a stopping host is never made again: a checkable tool is checked, and an outcome that stays unknown stops the run with `RunStatus.OutcomeUnknown`.
- The idempotency key of a call is `{runId}:{stepName}`, the same on every attempt and every resume.
- `RetryBudget` sets the attempts, the timeout of each attempt and the wait between them; the defaults explain every timeout value in a comment.

## Telemetry
AgentLedger emits its traces and metrics through `System.Diagnostics`, so it references no OpenTelemetry package. A host that uses OpenTelemetry subscribes to them, and to the inference spans of the chat client:

```csharp
services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(AgentLedgerDiagnostics.ActivitySourceName)
        .AddSource("Experimental.Microsoft.Extensions.AI"))
    .WithMetrics(metrics => metrics
        .AddMeter(AgentLedgerDiagnostics.MeterName)
        .AddMeter("Experimental.Microsoft.Extensions.AI"));

services.AddChatClient(innerClient).UseOpenTelemetry();
```

- **Spans:** each execution of a run is an `invoke_workflow {workflow}` span, a tool call an `execute_tool {tool}` span and any other step a `step {name}` span, following the OpenTelemetry semantic conventions for generative AI (semantic-conventions-genai 0.1.0). Those conventions are still marked as in development, so attribute names can change; the changelog notes every change.
- **Model calls:** the step span of a model call is the parent of the `chat {model}` span that `UseOpenTelemetry()` records, so the token usage is recorded once, by the chat client.
- **Resumes:** a replayed step gets no span; the run span counts the replayed steps. A run stores the trace that created it, and every later execution, on any host, links to that trace. `agentledger.run.resumed` and the resume counter mark executions that an earlier execution had started, such as after a crash or a decision; the first execution of an enqueued run is not one.
- **Errors:** the run span is an error when the run failed or its lease was lost; an unknown outcome is an error on its tool span, and a waiting approval or an expiry is an outcome, not an error.
- **Retries:** each failed attempt that is tried again is an `agentledger.retry` event on the span of its step.
- **No content:** spans carry no inputs, outputs or exception messages; an error is named by its type or AgentLedger error code. Message content stays opt-in on the chat client, through `EnableSensitiveData`.
- **Metrics:** `agentledger.run.duration` and `agentledger.step.duration` in seconds, by workflow, kind of step and outcome; `agentledger.run.resumes`, `agentledger.lease.lost` and `agentledger.tool.outcome_unknown` as counters.
- **Logs:** every log line of an execution is in a scope with the run id and the workflow name.

## Local development
```powershell
git clone https://github.com/panoskoni/agentledger.git
cd agentledger
dotnet build AgentLedger.slnx
```

The sample runs without Docker too, with the journal in memory. Start the fake payment API and the refund agent in two terminals:

```powershell
dotnet run --project AgentLedger.Samples.FakePayments --urls http://localhost:8081
```

```powershell
dotnet run --project AgentLedger.Samples.RefundAgent --urls http://localhost:8080
```

The refund agent then answers on `http://localhost:8080/health`; [Container build](#container-build) shows the requests to try. The crash demo needs the PostgreSQL journal of the compose file, because a journal in memory dies with the process.

The portal runs from source too, with its sessions in memory, next to the refund agent. Install the packages of the React app once, then start the host; it starts the Vite dev server of the app and opens the browser:

```powershell
npm ci --prefix AgentLedger.Samples.Portal/ClientApp
dotnet run --project AgentLedger.Samples.Portal --launch-profile http
```

Without Bob's subject in `Refunds:Approvers` nobody can approve; start the refund agent with `--Refunds:Approvers:0 2` to make bob an approver.

| Project | Purpose |
|---------|---------|
| `AgentLedger.Common` | The contract: `IWorkflow`, `IWorkflowContext`, `IWorkflowRunner`, `IJournalStore`, `IWorkflowCatalog`, `ITool` and `ICheckableTool`, the tool policies and retry budgets, the journal models, the error codes and the exceptions. Tool authors and store implementers reference only this project, which depends on `Microsoft.Extensions.AI.Abstractions` and nothing else. |
| `AgentLedger.Core` | The engine: `WorkflowRunner`, the step replay, the tool and model calls with their Polly retry budgets, the in-memory journal store, and the spans and metrics. |
| `AgentLedger.Hosting` | Registration in a .NET host through `AddAgentLedger()` and `AddAgentLedgerWorkflow<TWorkflow>()`, the background resumer (`AddAgentLedgerResumer()`) and the startup check of the registered workflows. |
| `AgentLedger.EntityFrameworkCore` | The PostgreSQL journal store on EF Core and Npgsql, its migrations, `AddAgentLedgerPostgreSql()` and `MigrateAgentLedgerDatabaseAsync()`. |
| `AgentLedger.Samples.RefundAgent` | An ASP.NET Core host that shows the library on a refund workflow: a model reads the request, a tool looks the order up, a person approves large refunds, and a checkable tool pays them. |
| `AgentLedger.Samples.FakePayments` | The payment API of the sample, in a service of its own: it charges every call, answers late at random, and lists the charges of an idempotency key. |
| `AgentLedger.Samples.Portal` | The portal: a backend for frontend on Duende BFF that signs users in, keeps their tokens on the server and forwards the calls of the React app in `ClientApp` to the refund agent. |
| `AgentLedger.CommonTests` | Shared fakes and workflows for the tests; it contains no tests. |
| `AgentLedger.Core.Tests` | Unit tests, the dependency rules between the projects and the error code checks. |
| `AgentLedger.Core.IntegrationTests` | Tests against PostgreSQL in a container: the store, its leases, and two hosts that share one database. |
| `AgentLedger.Samples.RefundAgent.Tests` | Tests of the refund agent's API with signed test tokens: who may read, list, approve and settle which refund. |

`docs/DESIGN.md` explains why the projects are split this way and which alternatives were rejected.

## Testing
```powershell
./run-tests.ps1
```

The script builds the solution and runs every test project. `README.Tests.md` describes the test projects, the naming rules and the other ways to run the tests.

## Conventions
- Keep the projects flat at the repository root and name them `AgentLedger.<Part>`.
- Pin every package version in its project file; the version of the library itself lives in `Directory.Build.props`.
- Fix every warning: Debug builds treat compiler, analyzer and code style warnings as errors.
- Use `Guid.CreateVersion7()` and `TimeProvider`; `BannedSymbols.txt` rejects the alternatives outside the test projects.
- Return normal outcomes as closed records; throw `AgentLedgerException` with a code from `ErrorCodes.json` for failures.
- Never retry a call that is not idempotent; record a timeout as an unknown outcome and check it.
- Explain every timeout value in a comment.
- Write commit subjects in the imperative, without a type prefix, and end the body with the issue reference.
- Update `CHANGELOG.md` in its own commit, under `## vNext`; the release branch renames that heading to the version, such as `## 0.1.0`, because the release takes its notes from it.

## Container build
`compose.yaml` runs the sample with everything it needs: the [portal](#portal) on `http://localhost:8082`, the refund agent on `http://localhost:8080`, the fake payment API on `http://localhost:8081`, PostgreSQL for the journal, the owners of the refunds and the sessions of the portal, and the Aspire dashboard with the traces, metrics and logs of the agent and the payment API on `http://localhost:18888`.

```powershell
docker compose up --detach --build --wait
```

The demo shop has three orders:

| Order | Total | What a refund shows |
|-------|-------|---------------------|
| `order-1001` | 40 EUR | Paid at once, below the approval threshold of 100 EUR. |
| `order-1002` | 60 EUR | The crash demo: the host crashes right after the payment. |
| `order-1003` | 450 EUR | Waits for a person to approve it. |

The refund agent accepts only access tokens of Duende's demo IdentityServer with the scope `api`. The portal is the easy way in; a machine caller gets a token with the client credentials of the public demo client, whose secret Duende publishes, and files and reads its own refunds. A refund of `order-1003` waits until an approver decides it, which bob does in the portal:

```powershell
$token = (Invoke-RestMethod -Method Post https://demo.duendesoftware.com/connect/token -Body @{ grant_type = 'client_credentials'; client_id = 'interactive.confidential'; client_secret = 'secret'; scope = 'api' }).access_token
$headers = @{ Authorization = "Bearer $token" }
$run = Invoke-RestMethod -Method Post http://localhost:8080/refunds -Headers $headers -ContentType application/json -Body '{"text":"Please refund 300 EUR for order-1003, the jacket does not fit."}'
Invoke-RestMethod http://localhost:8080/refunds/$($run.runId) -Headers $headers
```

The fake payment API answers 30% of the charges after the agent gave up, so some refunds show the check of an unknown outcome in their trace: the agent looks the charge up instead of paying again. By default a scripted chat client reads the requests; to use a real model, set `Model__Provider=OpenAi`, `Model__Name` and `Model__ApiKey` on the `refund-agent` service, and `Model__Endpoint` for Ollama, LM Studio or any other OpenAI-compatible endpoint.

### Crash demo
The script runs the whole demo and fails unless the refund was paid exactly once:

```powershell
./demo/crash-demo.ps1
```

By hand, the same steps are:

1. Ask for a refund of `order-1002`, with the token of the requests above. The compose file makes the agent crash right after the payment API answered the charge, before the journal recorded the call, with `Environment.FailFast`, which ends the process like a killed container. The resumer picks the run up within about 10 seconds, so wait until the agent has exited:

   ```powershell
   $run = Invoke-RestMethod -Method Post http://localhost:8080/refunds -Headers $headers -ContentType application/json -Body '{"text":"Please refund 60 EUR for order-1002, the parcel arrived empty."}'
   while (docker compose ps --status running --quiet refund-agent) { Start-Sleep -Seconds 1 }
   docker compose ps --all refund-agent
   ```

2. The payment API holds one charge for the run:

   ```powershell
   Invoke-RestMethod "http://localhost:8081/charges?idempotencyKey=$($run.runId):pay-refund"
   ```

3. Start the agent again. Once the lease of the crashed host expires, after at most 30 seconds, its resumer takes the run over within its next look, so within about 40 seconds: the payment step has a started record but no outcome, so the agent checks the payment API, finds the charge and completes the run with it. Wait until the run leaves `Running`:

   ```powershell
   docker compose start refund-agent
   do { Start-Sleep -Seconds 2; try { $status = (Invoke-RestMethod http://localhost:8080/refunds/$($run.runId) -Headers $headers).status } catch { $status = $null } } while ($null -eq $status -or $status -eq 'Running')
   Invoke-RestMethod http://localhost:8080/refunds/$($run.runId) -Headers $headers
   Invoke-RestMethod "http://localhost:8081/charges?idempotencyKey=$($run.runId):pay-refund"
   ```

The run completes with the charge of step 2, and the payment API still holds exactly one charge for it. A real crash works the same way: `docker compose kill refund-agent` in the middle of a refund stops the host without a graceful shutdown, and `docker compose start refund-agent` lets the resumer finish the run. In the dashboard, the trace of the resumed run links to the trace of the request that started it.

`docker compose down --volumes` removes the services and the journal. The schema of the journal changed until 0.1.0 under the same initial migration, so a journal created by an earlier build must be removed this way before the sample runs again.

## Portal
The portal on `http://localhost:8082` shows the refunds to the people they belong to. Users sign in at Duende's public demo IdentityServer as **alice** (password `alice`) or **bob** (password `bob`); bob also approves refunds above 100 EUR. [docs/WALKTHROUGH.md](docs/WALKTHROUGH.md) follows both through it, with screenshots.

![Alice files two refunds; the large one waits for an approval](docs/images/portal-alice.gif)

![Bob approves the large refund, and the agent pays it](docs/images/portal-bob.gif)

```mermaid
sequenceDiagram
    participant Browser as Browser<br/>React app
    participant Bff as Portal<br/>Duende BFF
    participant Idp as Demo IdentityServer
    participant Agent as Refund agent
    Browser->>Bff: /bff/login
    Bff->>Idp: authorization code with PKCE
    Idp-->>Bff: code, then tokens
    Note over Bff: tokens stay in the server-side session;<br/>the browser gets a session cookie only
    Browser->>Bff: /api/refunds with X-CSRF: 1 and the cookie
    Bff->>Agent: /refunds with the user's access token
    Agent-->>Browser: only the caller's own refunds
    Browser->>Bff: /api/summary, before sign-in
    Bff->>Agent: /refunds/summary with a client credentials token
```

- **Backend for frontend:** `AgentLedger.Samples.Portal` serves the React app and handles the sign-in with Duende BFF. The access token never reaches the browser; the app sends `X-CSRF: 1` with every call, which a cross-site form or link cannot send, and the session cookie is SameSite Strict.
- **Two kinds of token:** the calls about a user's refunds carry that user's token; the counts on the landing page carry a client credentials token of the portal itself, so they show before anybody signed in.
- **The refund agent decides who sees what:** a user reads and lists only their own refunds, and the refund of somebody else is a 404. Only approvers decide and settle, never their own refunds, and the decider's name comes from the token.
- **The app:** React 19, Vite, TypeScript, react-router, MUI and TanStack Query, which polls a run while it runs or waits. `npm run check` in `AgentLedger.Samples.Portal/ClientApp` type-checks, tests, lints and builds it, as CI does.
- **Licence:** Duende BFF is free for development, testing and personal projects. The portal runs on your own machine, in the trial mode of the BFF, which logs that it has no licence key.

## TODOs
- [x] #1 Solution skeleton, build settings and CI
- [x] #2 Durable step journal and run resume
- [x] #3 Model calls, tool safety and retry budgets
- [x] #4 PostgreSQL store, background resumer and approvals
- [x] #5 Tracing, the refund agent sample and release 0.1.0
- [x] #17 A portal with sign-in over the refund workflows

## How this project is built
I designed AgentLedger and made every architecture decision; `docs/DESIGN.md` records the decisions and the alternatives I rejected. The implementation is written with agentic AI tooling under my direction, and every change reaches `develop` through a pull request that I review and merge.
