# Usage

How to install AgentLedger, write workflows and tools, and run the refund agent sample and its portal. The [README](../README.md) gives the overview; [CONTRIBUTING.md](../CONTRIBUTING.md) covers building and testing the repository.

## Table of contents
- [Installation](#installation)
- [Runs and resumes](#runs-and-resumes)
- [The id of a run](#the-id-of-a-run)
- [Types that survive JSON](#types-that-survive-json)
- [Changing a type while runs are unfinished](#changing-a-type-while-runs-are-unfinished)
- [The PostgreSQL store and the resumer](#the-postgresql-store-and-the-resumer)
- [Options](#options)
- [Approvals](#approvals)
- [Tools and their safety](#tools-and-their-safety)
- [Model calls](#model-calls)
- [Telemetry](#telemetry)
- [Refund agent sample](#refund-agent-sample)
- [Crash demo](#crash-demo)
- [Portal](#portal)
- [Local development](#local-development)

## Installation
The packages are files of each [GitHub release](https://github.com/panoskoni/agentledger/releases) from version 0.1.0 on; they are not on nuget.org. A release candidate such as `0.1.0-rc.1` is a prerelease. The 0.x versions are previews: the API can change between minor versions. Version 0.1.0 targets .NET 10; later versions need .NET 11.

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

`AgentLedger.EntityFrameworkCore` brings EF Core 11 with `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0. A host that still uses EF Core 10 moves to EF Core 11 with it.

Give all AgentLedger packages of a host the same version. Packages of 0.1.0 must not be mixed with later ones: NuGet restores the mix without an error, and the host fails at run time with a `TypeLoadException` or a `MethodAccessException`. A store of your own that was built for 0.1.0 needs the changed `IJournalStore` as well.

## Runs and resumes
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
- A run is executed by one caller at a time. The caller holds a lease on the run and renews it while it executes; another caller or host is refused until the lease ends. A host that cannot renew its lease, for example because the database does not answer, stops the work when the lease ends: `StartAsync` or `ResumeAsync` throws `AgentLedgerException` with `AGLS0301-01`, and the run stays running for the next host.
- A workflow stops by its token, so pass it on. A plain step that ignores its token runs to its end even after the lease ended, while another host may start the step again; a tool call and a model call are let go.
- A workflow cannot swallow a stop. When the host stops, the lease ends, the store fails or the journal does not match the code, the run stays running even when the workflow catches the exception and returns a value. A `catch` around a step should name `StepFailedException`, the only exception that says something about the step.
- An `AgentLedgerException` that the workflow throws itself fails the run like any other exception; only the ones that the library raised leave it running.
- A workflow that returns while its host is stopping is completed by the next resume, which replays its steps and runs none of them again.
- The in-memory store keeps runs only while the process lives; the PostgreSQL store keeps them in a database that several hosts can share.

## The id of a run
A caller that loses the answer of `EnqueueAsync` or `StartAsync` cannot know whether the run exists. It chooses the id itself, keeps it, and sends the same request again:

```csharp
var runId = Guid.CreateVersion7();
await confirmations.SaveAsync(orderId, runId, cancellationToken);
await runner.EnqueueAsync(workflow, orderId, runId, cancellationToken);
```

- The same id with the same workflow and input is the same request: it returns the first run, also when two hosts get it at the same moment. Another workflow or another input is refused with `AGLC0305-01`, and the first run stays as it is.
- The inputs are compared as JSON. An input type that gained a property since the first call makes them differ, so a request that is repeated across such a deployment is refused.
- `StartAsync` goes on with a run that nobody executes, such as the run of a host that crashed. A run that another caller or host executes is left to it and the call returns at once, so read the state with `GetRunAsync` instead of assuming that the run ended.
- A run that failed is not executed again under its id. A new attempt is new work and needs a new id.
- A start can return a run that is still `Running` and that nobody executes any more, for example when the first of two callers failed. The resumer goes on with it; without one, call `StartAsync` or `ResumeAsync` again.
- Never use an id again for other work, not even in another database: the idempotency keys of the tool calls start with it, and a payment provider that still knows a key answers with the old payment.
- Do not take the id from an untrusted client without checking who owns it, because `AGLC0305-01` tells that a run exists.

A caller that has only a string, such as the id of a message, derives the id from it. The result is the same on every delivery of the message:

```csharp
var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{workflow.Name}\n{messageId}")).AsSpan(0, 16);
hash[6] = (byte)((hash[6] & 0x0F) | 0x80); // Version 8: an id with a layout of its own.
hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // The variant of the standard.
var runId = new Guid(hash, bigEndian: true);
```

## Types that survive JSON
The input of a run, every step result and every tool output are stored as JSON with System.Text.Json and read back, so their types need public properties with a public setter, `init` or a constructor parameter. Records do this by themselves. A loss that can be told in advance fails with `AGLC0202-01` before anything happens:

- **An input and a settled output** are read back and compared. One that loses a value is refused before anything is stored, and the message names the place, such as `$.OrderId`. Typical causes are a value tuple, a public field, an internal property, a property with a private setter, a collection without a setter, a list or dictionary type with properties of its own, and a derived type behind a declared type without `[JsonDerivedType]`. Computed properties of such a derived type count too, because its type is gone after the read. What a type keeps to itself is not seen: a private field that no property shows, or the text of a `StringBuilder`.
- **A step and a tool** whose result type has a public field do not run; the run stays running until the type is fixed. A value tuple is such a type: return a record, not `(string OrderId, decimal Amount)`.
- **The other losses in a step result are not noticed,** because the value exists only after the work. A property with a private setter is empty on the first attempt as on every later one, so a test that reads the result shows it.
- `[JsonInclude]` on a field or on a property with a private setter stores and reads it, and `[JsonIgnore]` says that the member does not matter. Computed properties need neither.

## Changing a type while runs are unfinished
The input of a run, every step result and every tool output are stored as JSON and read back as the type the code has now. A recorded value that does not match its type fails with `AGLC0202-01` instead of resuming with default values: a recorded member that the type does not know, a missing constructor parameter without a default, or a value of another type. The run stays running with the value in its journal, and the resumer tries it again at every look, so it goes on by itself once a host runs code that can read it.

A resume never reads the values of a run that ended, so only unfinished runs matter. These changes keep them readable:

| Change of the type | What keeps the recorded values readable |
|---|---|
| A property or a parameter gets another name | keep the recorded name with `[JsonPropertyName("Amount")]`, or `[property: JsonPropertyName("Amount")]` on a parameter |
| A parameter is added | give it a default value, such as `string Currency = "EUR"` |
| A property is removed, also a computed one | `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]` on the type until the unfinished runs ended, or a `[JsonExtensionData]` property |
| The type belongs to another package that may change it | return a record of your own from the step |
| Anything else, such as a type that is no longer polymorphic | let the unfinished runs end first, or deploy the old type again |

- **During a rolling deployment,** a step that the new code recorded with a new member is refused on a host that still runs the old code; its run goes on when a new host claims it.
- **A type that JSON cannot read back,** such as an interface, a type that refuses its own values or a parameter with a plain `[JsonIgnore]`, fails with the same code on the first attempt. The step is recorded and does not run again, so a payment is not repeated; fix the type and the run goes on. `StartAsync` and `EnqueueAsync` refuse such an input before they store anything. [Types that survive JSON](#types-that-survive-json) has the types that lose values without an error.
- **Not every change is noticed.** A new property that is neither `required` nor a constructor parameter reads as its default, and so does one that is now `[JsonIgnore]` or lost its public setter. A recorded `null` stays `null`, and an enum keeps its number whatever it means now. Mark a new property as `required` when a default would be wrong.
- The responses of models and the approval decisions skip members that a later version of their package added, so a package can be upgraded and rolled back while runs are unfinished.

## The PostgreSQL store and the resumer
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
- A host with its own `NpgsqlDataSource` registers it and calls `AddAgentLedgerPostgreSql()` without a connection string. `services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString))` needs no further package; `AddNpgsqlDataSource` comes with the package `Npgsql.DependencyInjection`. The data source must reach the primary server, because claims and steps are written.
- The resumer looks for work every 10 seconds and executes at most 4 runs at once by default; [`ResumerOptions`](#options) changes both. A host that crashed keeps its lease for at most 30 seconds; the next look of another host's resumer with a free slot then takes its runs over, so within about 40 seconds by default.
- The store judges the leases by a clock of its own: the clock of the database, so the clocks of the hosts do not have to agree for them. The deadline of an approval is judged by the clock of the host, so keep the hosts in sync for it.
- `new InMemoryJournalStore()` judges its leases by the system clock. A test that moves a fake clock to let a lease expire passes the same clock to the store, `new InMemoryJournalStore(timeProvider)`; `AddAgentLedger()` does that with the registered `TimeProvider`.
- A store of your own implements `IJournalStore`: it sets and judges every lease by one clock that all hosts share, refuses to renew a lease that expired, and answers the creation of a run that exists with `RunCreation.AlreadyExists`. It throws `AgentLedgerException` with the codes that the contract names; its constructor accepts the codes in `ErrorCodes`. The comments on the interface hold the full contract.
- A resumer of your own claims runs with `WorkflowRunner.ClaimRunsAsync` and passes every lease to `ResumeClaimedAsync`, which renews it first and executes nothing when it is over.

## Options
The host sets the options with the standard `Configure`, from its configuration or in code, before or after the registration of AgentLedger:

```csharp
services.Configure<WorkflowRunnerOptions>(configuration.GetSection("AgentLedger:Runner"));
services.Configure<ResumerOptions>(options => options.MaxConcurrentRuns = 8);
```

```json
{
  "AgentLedger": {
    "Runner": { "LeaseDuration": "00:01:00", "HeartbeatInterval": "00:00:20" }
  }
}
```

| Option | Default | Rule |
|--------|---------|------|
| `WorkflowRunnerOptions.Owner` | the machine name and a new GUID | not blank; a name of its own for every process |
| `WorkflowRunnerOptions.LeaseDuration` | 30 seconds | above zero and below one day; hosts that share a database may have different ones |
| `WorkflowRunnerOptions.HeartbeatInterval` | 10 seconds | above zero and at most half of `LeaseDuration` |
| `ResumerOptions.PollInterval` | 10 seconds | above zero and below one day |
| `ResumerOptions.MaxRunsPerPoll` | 10 | at least 1 |
| `ResumerOptions.MaxConcurrentRuns` | 4 | at least 1 |

- A value that breaks its rule fails the start of the host with an `OptionsValidationException`. Write a duration with its units: `"30"` reads as 30 days.
- The values are read once, so a changed configuration needs a restart.
- The section names are the host's choice; the library reads none by itself.
- Version 0.1.0 took a `WorkflowRunnerOptions` from a singleton and `ResumerOptions` as an argument of `AddAgentLedgerResumer`. A host that still registers one of them as a service does not start, and the message names the replacement.

## Approvals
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
- A run that stopped with `RunStatus.OutcomeUnknown` waits for a person who looked the call up elsewhere, such as in the dashboard of the payment provider. `SettleOutcomeAsync` records what they found and the run goes on: with `OutcomeSettlement<TOutput>.TookEffect` the step returns the output given, and with `DidNotTakeEffect` it throws `StepFailedException` with the reason, which the workflow may catch. `TOutput` must be the output type of the tool; a `TookEffect` of another type is refused with `AGLC0304-02`, one that cannot be read back from JSON or loses a value in it with `AGLC0202-01`, and the outcome stays unknown.

## Tools and their safety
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

A workflow calls the tool through its context:

```csharp
var charge = await context.CallToolAsync(chargeCard, new ChargeRequest(request.OrderId, request.Amount), cancellationToken);
```

- A tool that is safe to retry is retried within its budget. A tool that is never retried or checkable gets a started record before its one call, so a call that times out, fails or is cut off by a stopping host is never made again: a checkable tool is checked, and an outcome that stays unknown stops the run with `RunStatus.OutcomeUnknown`.
- The idempotency key of a call is `{runId}:{stepName}`, the same on every attempt and every resume.
- `RetryBudget` sets the attempts, the timeout of each attempt and the wait between them; the defaults explain every timeout value in a comment.

## Model calls
A workflow asks the model through its context:

```csharp
var response = await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, request.Text)], cancellationToken: cancellationToken);
```

- A model call is retried within its budget, and its response is journaled, so a resumed run never sends the prompt of a finished step again. The chat client must not invoke functions itself; the workflow calls each tool the model asks for with `CallToolAsync`.
- Without a `budget` argument, a model call uses `RetryBudget.ModelCall`.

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

## Refund agent sample
`compose.yaml` runs the sample with everything it needs: the [portal](#portal) on `http://localhost:8082`, the refund agent on `http://localhost:8080`, the fake payment API on `http://localhost:8081`, PostgreSQL for the journal, the owners of the refunds and the sessions of the portal, and the Aspire dashboard with the traces, metrics and logs of the agent and the payment API on `http://localhost:18888`.

```powershell
docker compose up --detach --build --wait
```

The command returns once PostgreSQL and the three hosts pass their health checks. Their images have no shell, so each host checks itself: `dotnet AgentLedger.Samples.RefundAgent.dll --check-health` ends with 0 when the host in the same container answers `/health`, and with 1 otherwise.

The demo shop has four orders:

| Order | Total | What a refund shows |
|-------|-------|---------------------|
| `order-1001` | 40 EUR | Paid at once, below the approval threshold of 100 EUR. |
| `order-1002` | 60 EUR | The crash demo: the host crashes right after the payment. |
| `order-1003` | 450 EUR | Waits for a person to approve it. |
| `order-1004` | 80 EUR | Is paid without an answer, so the payment stays unknown until a person settles it. |

The refund agent accepts only access tokens of Duende's demo IdentityServer with the scope `api`, issued to a client that `Authentication:AllowedClients` names: by default the public demo client `interactive.confidential`, which the portal uses too. A token of another client gets a 403, and the agent does not start without a client in the list. The portal is the easy way in; a machine caller gets a token with the client credentials of that client, whose secret Duende publishes, and files and reads its own refunds. A refund of `order-1003` waits until an approver decides it, which bob does in the portal:

```powershell
$token = (Invoke-RestMethod -Method Post https://demo.duendesoftware.com/connect/token -Body @{ grant_type = 'client_credentials'; client_id = 'interactive.confidential'; client_secret = 'secret'; scope = 'api' }).access_token
$headers = @{ Authorization = "Bearer $token" }
$run = Invoke-RestMethod -Method Post http://localhost:8080/refunds -Headers $headers -ContentType application/json -Body '{"text":"Please refund 300 EUR for order-1003, the jacket does not fit."}'
Invoke-RestMethod http://localhost:8080/refunds/$($run.runId) -Headers $headers
```

The fake payment API answers 30% of the charges after the agent gave up, so some refunds show the check of an unknown outcome in their trace: the agent looks the charge up instead of paying again. The charge of `order-1004` never gets an answer in time, and its lookups fail with 503 for 60 seconds (`FakePayments:UnansweredOrders` and `FakePayments:LookupOutage`), so its refund stops as `OutcomeUnknown` up to about 20 seconds after the request: up to 10 until the resumer picks the run up, and about 10 for the charge and its checks. The compose file sets this up; without it, the order is refunded like any other.

Approvers settle such a payment in the portal or with two calls, which need the token of an approver:

- `GET /refunds/settlements` lists the refunds whose payment is unknown, newest first, with the idempotency key to look up at the payment provider. It leaves out the refunds of the caller, and reads the requests of every age until it found `limit` of them, 50 by default and at most.
- `POST /refunds/{runId}/settlement` takes `{ "tookEffect": true, "chargeId": "..." }` for a payment that was made, or `{ "tookEffect": false, "reason": "..." }` for one that was not. The agent checks both at the payment API. It answers 400 for a charge of another refund, for a missing reason and for a body without `tookEffect`, 409 with the `chargeId` when a charge exists after all, and 502 when the payment API does not answer; the payment then stays unknown.

By default a scripted chat client reads the requests; to use a real model, set `Model__Provider=OpenAi`, `Model__Name` and `Model__ApiKey` on the `refund-agent` service, and `Model__Endpoint` for Ollama, LM Studio or any other OpenAI-compatible endpoint.

## Crash demo
The script runs the whole demo and fails unless the refund was paid exactly once:

```powershell
./demo/crash-demo.ps1
```

By hand, the same steps are:

1. Ask for a refund of `order-1002`, with the token of the requests in [Refund agent sample](#refund-agent-sample). The compose file makes the agent crash right after the payment API answered the charge, before the journal recorded the call, with `Environment.FailFast`, which ends the process like a killed container. The resumer picks the run up within about 10 seconds, so wait until the agent has exited:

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
The portal on `http://localhost:8082` shows the refunds to the people they belong to. Users sign in at Duende's public demo IdentityServer as **alice** (password `alice`) or **bob** (password `bob`); bob also approves refunds above 100 EUR and settles payments whose outcome is unknown. [WALKTHROUGH.md](WALKTHROUGH.md) follows both through it, with screenshots.

```mermaid
sequenceDiagram
    autonumber
    participant Browser as Browser (React app)
    participant Bff as Portal (Duende BFF)
    participant Idp as Demo IdentityServer
    participant Agent as Refund agent
    Note over Browser,Agent: Sign-in
    Browser->>Bff: GET /bff/login
    Bff->>Idp: Authorization code with PKCE
    Idp-->>Bff: Code, then tokens
    Note over Bff: Tokens stay in the server-side session.<br/>The browser holds only a session cookie.
    Note over Browser,Agent: The refunds of the signed-in user
    Browser->>Bff: GET /api/refunds (cookie, X-CSRF: 1)
    Bff->>Agent: GET /refunds (user access token)
    Agent-->>Bff: Only the caller's own refunds
    Bff-->>Browser: Refunds
    Note over Browser,Agent: Counts on the landing page, before sign-in
    Browser->>Bff: GET /api/summary
    Bff->>Agent: GET /refunds/summary (client credentials token)
    Agent-->>Bff: Counts
    Bff-->>Browser: Counts
```

- **Backend for frontend:** `AgentLedger.Samples.Portal` serves the React app and handles the sign-in with Duende BFF. The access token never reaches the browser; the app sends `X-CSRF: 1` with every call, which a cross-site form or link cannot send, and the session cookie is SameSite Strict.
- **Two kinds of token:** the calls about a user's refunds carry that user's token; the counts on the landing page carry a client credentials token of the portal itself, so they show before anybody signed in. That call is the only open one: another method or a path below `/api/summary` is a 404.
- **The refund agent decides who sees what:** a user reads and lists only their own refunds, and the refund of somebody else is a 404. Only approvers decide and settle, never their own refunds, and the decider's name comes from the token.
- **The app:** React 19, Vite, TypeScript, react-router, MUI and TanStack Query, which polls a run every 2 seconds while it runs or waits, and every 30 while its payment is unknown. `npm run check` in `AgentLedger.Samples.Portal/ClientApp` checks the generated API types, type-checks, tests, lints and builds it, as CI does.
- **An ended session:** a session lasts one hour. When it ends, the open page stays with what was typed on it, and a banner offers the sign-in in a new tab.
- **Licence:** Duende BFF is free for development, testing and personal projects. The portal runs on your own machine, in the trial mode of the BFF, which logs that it has no licence key.

## Local development
The sample runs without Docker too, with the journal in memory. After [building the solution](../CONTRIBUTING.md#building), start the fake payment API and the refund agent in two terminals:

```powershell
$env:FakePayments__UnansweredOrders__0 = "order-1004"
dotnet run --project AgentLedger.Samples.FakePayments --urls http://localhost:8081
```

```powershell
dotnet run --project AgentLedger.Samples.RefundAgent --urls http://localhost:8080
```

The variable makes the payment of `order-1004` stay unknown, as in the compose file; leave it out to have that order refunded like the others. The refund agent then answers on `http://localhost:8080/health`; [Refund agent sample](#refund-agent-sample) shows the requests to try. The crash demo needs the PostgreSQL journal of the compose file, because a journal in memory dies with the process.

The portal runs from source too, with its sessions in memory, next to the refund agent. Install the packages of the React app once, then start the host; it starts the Vite dev server of the app and opens the browser:

```powershell
npm ci --prefix AgentLedger.Samples.Portal/ClientApp
dotnet run --project AgentLedger.Samples.Portal --launch-profile http
```

Without Bob's subject in `Refunds:Approvers` nobody can approve; start the refund agent with `--Refunds:Approvers:0 2` to make bob an approver. Only users can be approvers: the agent does not start when the list names a machine, as `client:<client_id>` or as one of `Authentication:AllowedClients`.
