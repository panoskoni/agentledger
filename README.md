# AgentLedger

AgentLedger records every step of an AI agent workflow in a journal, so a run that stops halfway (a crash, a deployment, a timeout) resumes where it stopped instead of starting again. Model calls and tool calls are steps like any other: a finished step is never executed again, and a step that was interrupted in the middle of a call that is not safe to repeat is checked instead of called a second time. The library targets .NET 10. It is at milestone #4: runs, steps, model calls, tools with their safety rules and retry budgets, approvals and the background resumer work with the in-memory store and the PostgreSQL store, where hosts that share one database never execute the same run; tracing and the sample arrive with #5 (see [TODOs](#todos)).

## Table of contents
- [Prerequisites](#prerequisites)
- [Installation](#installation)
- [Local development](#local-development)
- [Testing](#testing)
- [Conventions](#conventions)
- [Container build](#container-build)
- [TODOs](#todos)
- [How this project is built](#how-this-project-is-built)

## Prerequisites
- .NET SDK 10.0.401 or a later 10.0 feature band; `global.json` pins the version.
- Docker, for the PostgreSQL integration tests; without it, set `AGENTLEDGER_SKIP_INTEGRATION_TESTS=true` to skip them (see `README.Tests.md`).
- PowerShell 5.1 or later, or Bash, for the test scripts.

## Installation
The packages are not published yet. Version `0.1.0` is planned with #5; until then, reference the projects directly.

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

## Local development
```powershell
git clone https://github.com/panoskoni/agentledger.git
cd agentledger
dotnet build AgentLedger.slnx
dotnet run --project AgentLedger.Samples.RefundAgent --urls http://localhost:5000
```

The sample host then answers on `http://localhost:5000/health` with its status and the time of the check.

| Project | Purpose |
|---------|---------|
| `AgentLedger.Common` | The contract: `IWorkflow`, `IWorkflowContext`, `IWorkflowRunner`, `IJournalStore`, `IWorkflowCatalog`, `ITool` and `ICheckableTool`, the tool policies and retry budgets, the journal models, the error codes and the exceptions. Tool authors and store implementers reference only this project, which depends on `Microsoft.Extensions.AI.Abstractions` and nothing else. |
| `AgentLedger.Core` | The engine: `WorkflowRunner`, the step replay, the tool and model calls with their Polly retry budgets, and the in-memory journal store. |
| `AgentLedger.Hosting` | Registration in a .NET host through `AddAgentLedger()` and `AddAgentLedgerWorkflow<TWorkflow>()`, the background resumer (`AddAgentLedgerResumer()`) and the startup check of the registered workflows. |
| `AgentLedger.EntityFrameworkCore` | The PostgreSQL journal store on EF Core and Npgsql, its migrations, `AddAgentLedgerPostgreSql()` and `MigrateAgentLedgerDatabaseAsync()`. |
| `AgentLedger.Samples.RefundAgent` | An ASP.NET Core host that shows the library on a refund workflow. |
| `AgentLedger.CommonTests` | Shared fakes and workflows for the tests; it contains no tests. |
| `AgentLedger.Core.Tests` | Unit tests, the dependency rules between the projects and the error code checks. |
| `AgentLedger.Core.IntegrationTests` | Tests against PostgreSQL in a container: the store, its leases, and two hosts that share one database. |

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
- Update `CHANGELOG.md` in its own commit.

## Container build
Not available yet: the sample host gets a Dockerfile together with the crash demo in #5.

## TODOs
- [x] #1 Solution skeleton, build settings and CI
- [x] #2 Durable step journal and run resume
- [x] #3 Model calls, tool safety and retry budgets
- [x] #4 PostgreSQL store, background resumer and approvals
- [ ] #5 Tracing, the refund agent sample and release 0.1.0

## How this project is built
I designed AgentLedger and made every architecture decision; `docs/DESIGN.md` records the decisions and the alternatives I rejected. The implementation is written with agentic AI tooling under my direction, and every change reaches `develop` through a pull request that I review and merge.
