# Design

This document records the decisions behind AgentLedger and the alternatives that were rejected. Each section gives the context, the decision and the alternatives considered. A decision changes only through a pull request that updates this document.

## Table of contents
1. [Purpose](#1-purpose)
2. [A library and a sample host](#2-a-library-and-a-sample-host)
3. [Workflows as plain async methods](#3-workflows-as-plain-async-methods)
4. [Model calls through Microsoft.Extensions.AI](#4-model-calls-through-microsoftextensionsai)
5. [Tool safety](#5-tool-safety)
6. [Human approvals](#6-human-approvals)
7. [Storage](#7-storage)
8. [Recovery after a crash](#8-recovery-after-a-crash)
9. [Observability](#9-observability)
10. [The refund agent sample](#10-the-refund-agent-sample)
11. [Project layout](#11-project-layout)
12. [Build, tests and tooling](#12-build-tests-and-tooling)
13. [Errors](#13-errors)
14. [Branches, issues and releases](#14-branches-issues-and-releases)
15. [Runs, steps and the journal](#15-runs-steps-and-the-journal)
16. [Model calls, tools and retry budgets](#16-model-calls-tools-and-retry-budgets)
17. [The PostgreSQL store, leases, the resumer and approvals](#17-the-postgresql-store-leases-the-resumer-and-approvals)
18. [Tracing, the refund agent sample and release 0.1.0](#18-tracing-the-refund-agent-sample-and-release-010)
19. [A portal with sign-in over the refund workflows](#19-a-portal-with-sign-in-over-the-refund-workflows)

## 1. Purpose
An agent workflow chains model calls and tool calls, and any of them can fail halfway: a process restarts during a deployment, a tool call times out, a host runs out of memory. Most agent frameworks then either start the run again, which repeats work that already happened (a second refund, a second email), or drop the run.

**Decision:** AgentLedger writes each step of a run to a journal, so a run that stops resumes where it stopped. A step that finished is never executed again. A step that was interrupted in the middle of a call that is not safe to repeat is checked or reported as an unknown outcome, and never repeated blindly (section 5).

**Alternatives considered:**
- **Leave retries and deduplication to each tool:** rejected, because every tool author would solve the same problem again, and a crash between a call and its result is invisible to the tool.
- **An existing workflow engine such as Temporal or Durable Functions:** rejected for this library, because each brings a server or a hosting model of its own, while AgentLedger fits into the host and the database a team already runs.

## 2. A library and a sample host
**Decision:** AgentLedger ships as NuGet packages. `AgentLedger.Samples.RefundAgent` shows them in an ASP.NET Core host.

**Alternatives considered:**
- **A hosted service with its own API:** rejected, because it forces a deployment model on every user; a library fits into the host a team already runs.

## 3. Workflows as plain async methods
**Decision:** a workflow is an async C# method. Every side effect runs inside a named step, and the result of the step is written to the journal before the method continues. On resume, the method runs again from the start and every finished step returns its recorded result instead of running. A step that calls a tool which is not safe to retry also writes a `Started` record before the call (section 5). The code between steps must therefore be deterministic: no clock, no random values and no I/O outside a step.

**Alternatives considered:**
- **A declarative graph of nodes and edges:** rejected, because it needs a second language for control flow that C# already has, and it is harder to read and to debug.
- **Snapshots of the whole workflow state:** rejected, because the state of a suspended async method cannot be serialised reliably.

## 4. Model calls through Microsoft.Extensions.AI
**Decision:** model calls go through `IChatClient` from Microsoft.Extensions.AI and are journaled like any other step. A resumed run never sends a prompt again for a step that is already done, so a resume costs nothing for the finished part of the run.

**Alternatives considered:**
- **Semantic Kernel:** rejected, because it brings its own planning and plugin model, and AgentLedger needs only the call itself.
- **One provider's SDK:** rejected, because it ties every user to that provider.

## 5. Tool safety
**Decision:** every tool declares how it behaves on a retry, and the journal records the start of a call before the call is made:
- **Safe to retry:** a read, or a write that the target deduplicates with an idempotency key. It is retried within the step's retry budget.
- **Never retried:** a write that the target does not deduplicate. A timeout or a 5xx is recorded as an unknown outcome, and the run stops with that status instead of calling the tool again.
- **Checkable:** a write that is never retried but can be looked up afterwards. A timeout or a 5xx is recorded as an unknown outcome, and the tool's check decides whether the write happened.
- **Write-ahead record:** before a tool that is not safe to retry is called, the journal records a `Started` entry with the step's idempotency key. A step that has a `Started` entry but no result when the run resumes was interrupted in the middle of the call, so its outcome is unknown: a checkable tool runs its check, and any other tool stops the run with the unknown-outcome status.

Together these rules make every step effectively once: a finished step is never executed again, and an interrupted step is resolved by a check or by a person, never by a blind repeat.

**Alternatives considered:**
- **Retry every failed call:** rejected, because a timeout does not mean the call failed; retrying a payment after a timeout can pay twice.
- **Never retry anything:** rejected, because a transient failure on a read would stop a run that could have finished.
- **Record only the result, after the call:** rejected, because a crash between the call and the record leaves no trace, and the resumed run repeats the call.

## 6. Human approvals
**Decision:** a step can wait for a human approval. The run is stored while it waits, resumes when the approval arrives through the API, and expires after a configured time with an explicit status.

**Alternatives considered:**
- **Keep the run in memory while it waits:** rejected, because an approval can take minutes or days, and a restart in between would lose the run.

## 7. Storage
**Decision:** `AgentLedger.EntityFrameworkCore` stores the journal in PostgreSQL, in a dedicated schema with its own migrations. An in-memory store in `AgentLedger.Core` serves tests and local use; it has no dependency, so it needs no project of its own.

**Alternatives considered:**
- **SQL Server first:** rejected for the first release, because PostgreSQL runs everywhere free of charge, including the CI containers. The store interface keeps a SQL Server store possible.
- **An event store or Redis:** rejected, because most teams already operate a relational database, and its transactions are enough.

## 8. Recovery after a crash
**Decision:** a hosted service in `AgentLedger.Hosting` looks for unfinished runs on a timer and resumes them. A host claims a run with a lease: an owner, an expiry and a fencing token stored on the run. While the run executes, the host renews the lease with a heartbeat, and it stops the work when the lease ends without a renewal. Every journal write checks the fencing token, so a host whose lease was taken over (for example after a long garbage collection pause) can no longer write. A call that was already on its way when the lease ended can still reach its target while another host takes the run over; the tool safety rules in section 5 make that window safe. Section 17 has the details.

**Alternatives considered:**
- **A row lock with `FOR UPDATE SKIP LOCKED`, held for the whole run:** rejected, because a row lock lives only as long as its transaction, and a run that spans minutes of model calls cannot keep a transaction open. `SKIP LOCKED` is still used, but only to pick the runs to claim.
- **Resume only when a caller asks:** rejected, because a run that nobody asks about would stay unfinished.
- **A distributed lock service:** rejected, because the database already holds the lease.

## 9. Observability
**Decision:** runs, steps, model calls and tool calls produce OpenTelemetry traces and metrics. Model calls follow the OpenTelemetry semantic conventions for generative AI. Those conventions are still marked as in development, so attribute names can change; AgentLedger follows the current version and notes every change of it in the changelog. Section 18 sets the spans and metrics.

**Alternatives considered:**
- **Logs only:** rejected, because a run spans many calls and possibly several processes, and only a trace shows it as one unit.

## 10. The refund agent sample
**Decision:** the sample is a refund agent. The model reads the refund request, a tool looks up the order, a human approves refunds above a threshold, and a fake payment API pays the refund and times out at random. The crash demo stops the process in the middle of a run and starts it again; no refund is paid twice. Section 18 sets how the sample runs.

**Alternatives considered:**
- **A chat assistant:** rejected, because it has no side effect that hurts when it is repeated, so it cannot show what the journal prevents.

## 11. Project layout
**Decision:** the projects sit flat at the repository root:
- `AgentLedger.Common`: the contract. Tool authors and store implementers reference only this project.
- `AgentLedger.Core`: the engine.
- `AgentLedger.EntityFrameworkCore`: the PostgreSQL store.
- `AgentLedger.Hosting`: the registration and the background resumer.
- `AgentLedger.Samples.RefundAgent`: the sample host.
- `AgentLedger.Core.Tests`, `AgentLedger.Core.IntegrationTests` and `AgentLedger.CommonTests`: the unit tests, the integration tests and the shared test helpers.

`ProjectDependenciesTests` checks what restore resolved for each project, including transitive packages and shared frameworks, so a shortcut such as the engine depending on ASP.NET Core fails the build pipeline even before any code uses it.

**Alternatives considered:**
- **`src/` and `tests/` folders:** rejected, because the flat layout keeps every project one level deep and the solution file short.
- **One package:** rejected, because a tool author should not need Entity Framework Core to implement a tool.

## 12. Build, tests and tooling
**Decision:**
- **Target:** `net11.0` only, for the libraries, the samples and the tests. Microsoft's [release index](https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json) gives .NET 10, the long-term support release, and .NET 11 the same end of support, 14 November 2028, so staying on .NET 10 buys a host no time. A host on .NET 10 cannot install the packages any more and stays on 0.1.0. The dependencies of the libraries do not move with the target (section 18), and a journal written by 0.1.0 needs no migration.
- **Nullable reference types:** on, because package users rely on the annotations; public methods still check their arguments.
- **Options of the libraries:** `public sealed` classes with settable properties, which the host sets with `services.Configure<T>(...)`, from a configuration section or in code. The properties had `init` in 0.1.0: the source generator of the configuration binder skips those without an error, so a bound value did nothing, and `Configure` with a lambda did not compile. The options of the samples keep `init`, because each sample reads its section itself.
- **Options are checked when the host starts:** a value out of range fails the start with an `OptionsValidationException` that names the option. `LeaseDuration` and `PollInterval` must stay below one day, because a number without a unit, such as `"30"`, reads as 30 days. The values are read once, so a changed configuration file needs a restart; the runner keeps a copy of what it checked.
- **The old way fails loudly:** 0.1.0 read `WorkflowRunnerOptions` and `ResumerOptions` from a service of that type. Such a registration still compiles and would be ignored, so a host that has one does not start, and the message names `services.Configure<T>(...)`. The check can go in 0.3.0.
- **No options class for the PostgreSQL store:** its connection is its only setting, and .NET keeps that under `ConnectionStrings` or in an `NpgsqlDataSource`. `AddAgentLedgerPostgreSql(connectionString)` checks the string without connecting, so a database that is down does not stop the start. `AddAgentLedgerPostgreSql()` takes the data source that the host registered, for passwords that change or a pool shared with other code; a host that registered none does not start.
- **Package versions:** pinned in each project file; there is no central package management. The version of the library itself lives in `Directory.Build.props`.
- **Warnings:** Debug builds treat compiler, analyzer and code style warnings as errors; the `.editorconfig` rules run in the build. A new security advisory against a pinned package stays a warning and is fixed in its own dependency bump.
- **Banned symbols:** `BannedSymbols.txt` rejects `Guid.NewGuid()` in favour of `Guid.CreateVersion7()`, and the system clock in favour of `TimeProvider`, so expiry and timeouts can be tested with a fake clock.
- **Tests:** xUnit v3, NSubstitute and Shouldly; the integration tests start PostgreSQL with Testcontainers. `run-tests.ps1` and `run-tests.sh` run every test project the same way locally and in GitHub Actions, where `run-tests.sh` runs on Linux and `run-tests.ps1` on Windows, each in Debug and Release.

**Alternatives considered:**
- **The libraries on `net10.0`, everything else on .NET 11:** rejected, although one `net10.0` package serves hosts on both. It keeps the code on the APIs of .NET 10 and needs both runtimes on every machine and in CI to test what it promises, for a release whose support ends on the same day.
- **Both targets, `net10.0` and `net11.0`:** rejected, because every library is then built, packed and tested twice, while the `net11.0` build would contain the same code as the `net10.0` one. It would not force a newer EF Core on a host by itself; only higher package versions for `net11.0` would.
- **An `Action<T>` parameter on each registration method:** rejected, because it would be a second way to do what `Configure<T>` does.
- **Fixed section names that the library binds itself:** rejected, because the library would need the configuration binder, and the host loses the choice where its settings live.
- **Options with `init` properties, as in 0.1.0:** replaced, because a host that binds them through the source generator runs with the defaults and nothing says so.
- **Keeping `AddAgentLedgerResumer(options)` next to `Configure<ResumerOptions>`:** rejected, because two sources for one option need a rule for which one wins.
- **`PostgreSqlStoreOptions` with a `ConnectionString`:** rejected until the store has a setting of its own, because it would be a third place for the connection.
- **docker-compose for the test database:** rejected, because Testcontainers starts and removes the database from the test itself, so the scripts need nothing but Docker.
- **One decision record file per decision:** rejected in favour of this single document, which keeps every decision and its alternatives readable in one place.

## 13. Errors
**Decision:** normal outcomes, including an unknown outcome of a tool call, are returned as closed records. Failures are thrown as `AgentLedgerException` with an error code: `AGL`, then `C` for a caller mistake or `S` for an internal failure, then a 4-digit error and a 2-digit variant, for example `AGLC0101-01`.
- The type is sealed and its constructor is public, but it accepts only the codes of `ErrorCodes`. `IJournalStore` asks a store for this exception with codes such as `AGLS0301-01`, so the author of a store has to be able to create it. A code of their own is refused with an `ArgumentException`, so every code a caller meets is documented.
- `StepFailedException`, `ToolOutcomeUnknownException` and `WorkflowSuspendedException` have public constructors as well, so a test can run a workflow on an `IWorkflowContext` of its own that fails a step.
- What a workflow throws itself fails its run, also when it is one of these exceptions (section 15).
- The packages of one release belong together, and those of 0.1.0 must not be mixed with later ones: `AgentLedger.Hosting` 0.1.0 calls internals that are gone, and the stores of 0.1.0 do not implement the changed `IJournalStore`. NuGet restores such a mix without an error, and it fails at run time.
- No package shows its internals to another one; only the test project sees them. What Hosting needs of the engine is public API of `WorkflowRunner` (section 17), which package validation watches, and the small check of workflow classes is one source file compiled into both assemblies.
- Every code, including the `S` codes for internal failures, is a public constant in `ErrorCodes`, so a caller can match on it, log it and quote it to support. Each code is a permanent part of the public API.
- Every code is listed in `ErrorCodes.json`, and `ErrorCodesTests` fails when the source and the register disagree.

**Alternatives considered:**
- **One exception type per failure:** rejected, because a code survives serialisation across process boundaries and an exception type does not.
- **An internal constructor, as in 0.1.0:** replaced. It was chosen because a code outside the register would break the promise that every code is documented. The check in the constructor keeps that promise, while the internal constructor kept the author of a store from fulfilling the contract of `IJournalStore`.
- **A constructor for any code:** still rejected, for the reason above.
- **`InternalsVisibleTo` between the packages, as in 0.1.0:** replaced, because package validation does not see internal members: a host with two versions of the packages restored them and failed with a `MethodAccessException` at run time.
- **`WorkflowTypes` as public API:** rejected, because only Hosting needs it, and every public member has to be kept.

## 14. Branches, issues and releases
**Decision:** `develop` is the default branch and `main` holds the releases. Every milestone has an issue; the work happens on `feature/<issue>-Short-Title-Case-Summary` and reaches `develop` through a pull request. A release goes through `release/x.y.z`, is tagged `vx.y.z-rc.N` while it is tested and `vx.y.z` when it ships; every tag publishes the packages of its version as files of its GitHub release, a release candidate as a prerelease. The release branch renames `## vNext` in `CHANGELOG.md` to the version, such as `## 0.1.0`, before the first tag, and the release takes its notes from that section and stops when it is missing or holds no text. The merge of `main` back into `develop` after a release opens a new `## vNext` and sets `AgentLedgerApiBaseline` in `Directory.Build.props` to the version just released.

**Alternatives considered:**
- **Trunk-based development, with short-lived branches straight into `main`:** rejected, because a release is cut from `develop` after a round of testing, and `main` always matches the latest published package.

## 15. Runs, steps and the journal
**Decision:**
- **Workflows:** a workflow is a class that implements `IWorkflow<TInput, TOutput>` exactly once: a `Name`, stored on every run, and `RunAsync(context, input, cancellationToken)`. A host registers it with `AddAgentLedgerWorkflow<TWorkflow>()`, which refuses a class that implements the interface twice with `AGLC0101-02`, and the catalog finds it again by the name stored on a run.
- **Starting and resuming:** `IWorkflowRunner.StartAsync(workflow, input)` starts a run and executes it inline, so it returns the id once the run completes, fails or its host stops. It refuses a workflow that the catalog does not know under its name, as the same class, with `AGLC0101-01` before anything is stored, because such a run could never be resumed. `ResumeAsync(runId)` continues a run after its last recorded step, and `GetRunAsync(runId)` reads a run.
- **The id of a run from the caller:** `EnqueueAsync` and `StartAsync` have an overload with the run id, so a caller that did not get the answer sends the same request again instead of creating a second run. The id is the primary key of the store, so the store decides who creates the run, also between two hosts, and no column and no migration are needed.

| The run with the id | `StartAsync` | `EnqueueAsync` |
|---|---|---|
| does not exist | creates and executes it | stores it |
| belongs to another workflow or has another input | `AGLC0305-01`, the run is unchanged | the same |
| is running and nobody holds it: only enqueued, or its host crashed and the lease ended | goes on after its last recorded step | returns the id |
| executes on another host, or its host crashed and the lease is still live | returns the id without waiting | returns the id |
| executes in this runner, or another caller of this runner is about to create it | returns the id without waiting | returns the id |
| waits for an approval before its deadline | returns the id | returns the id |
| waits for an approval after its deadline | ends it as expired | returns the id |
| completed, failed, expired, or has an unknown outcome | returns the id, executes nothing | returns the id |

- **What follows from the table:** a repeated `StartAsync` never fails because it is a repeat, unlike `ResumeAsync`, which refuses a run that somebody executes. The id alone therefore does not say that the run ended; `GetRunAsync` does. A run can be running while nobody executes it: the first of two callers failed after the second one had its id, or the store lost the answer of the first and its lease is still live. The resumer or the next call goes on with it; a host without a resumer has to call again.
- **The same request:** the same workflow name and the same input, compared as JSON by value: the order of properties does not matter and `1.0` equals `1`. An input type that gained a property since the first call makes the inputs differ, because nobody can tell whether the old run would do what is asked now. A false conflict is loud; the run of another request would be a silent mistake.
- **The scope of an id:** the whole store, across workflows, for as long as the run is stored; the library never deletes one. The id is a part of every idempotency key, `{runId}:{stepName}`, so an id that is used again for other work, in another database or after the rows were deleted, repeats keys that a payment provider may still know. Any GUID but the empty one is accepted; only a version 7 one sorts by creation time.
- **One caller per run:** two callers that execute one run at once would both run its next step. The runner executes a run only under a lease on it (section 17), so it refuses a run that another caller or another host executes with `AGLC0302-01`.
- **Creating a run once:** `IJournalStore.CreateRunAsync` answers with `RunCreation`: `Created`, with the lease the caller asked for, or `AlreadyExists`, and then the first run stays as it is. The check of the id and the write are one atomic operation, so of two callers that create one run at the same moment exactly one creates it.
- **A scope per execution:** every resume creates the workflow in a new service scope and disposes the scope when the execution ends, so a workflow can depend on scoped services such as a `DbContext`.
- **Step identity:** every step has an explicit name. A name used again in the same run is recorded as `name#2`, `name#3` and so on. On resume, the code must reach the recorded steps in the same order with the same names and must not finish before the last recorded step; otherwise the resume stops with `AGLC0201-01` and the run stays running, so the code it belongs to can still resume it.
- **Values:** inputs, step results and outputs are stored as JSON with System.Text.Json and read back as the type the code expects. A workflow gets its input and every step value as the journal reads them back, on the first attempt as well, so it sees the same values and types on the first attempt as on a replay.
- **Strict reads:** a recorded member that the type does not know, a missing constructor parameter without a default and a completed step without a value fail with `AGLC0202-01`, and so does any other exception of a read. Left to its defaults, System.Text.Json reads a renamed property as 0 or `null`, and a run resumed with a wrong amount instead of stopping. The run stays running and goes on once the type can read the value; [USAGE.md](USAGE.md#changing-a-type-while-runs-are-unfinished) lists the ways to change a type. Only the reads are strict: the written JSON is the one of 0.1.0, because a writer that refuses a value would lose the result of work that is done.
- **What stays tolerant:** the types of AgentLedger, such as `ApprovalDecision`, and those of Microsoft.Extensions.AI skip a member they do not know, wherever they appear in a value. They change with the package and not with the workflow, so a member that a later version adds must not stop a run on a host that is not upgraded yet or was rolled back. A constructor parameter that its type leaves out when it is `null` or the default (`JsonIgnoreCondition.WhenWritingNull` and `WhenWritingDefault`) may be missing, because that is how such a value is recorded.
- **What still reads without an error:** the JSON shows no trace of these changes, so the workflow gets a default, or the recorded value as it is:
  - a new property that is neither `required` nor a constructor parameter, and a new parameter that has a default or is left out when it is empty;
  - a property that is now `[JsonIgnore]` or whose setter became private or is gone, and a collection without a setter;
  - a `null`, for a whole value as well as for a property that is not nullable;
  - a number of an enum that has another meaning now, or none;
  - the parts of a value tuple and the fields of a type, which JSON never stores: they are lost on the first attempt already, so the first run shows it.
- **A value that cannot be read back on the first attempt:** the work is done, so the step is recorded as completed with its JSON before the value is read. The read fails with `AGLC0202-01`, the run stays running, and nothing runs again once the type is fixed. A value that cannot be written as JSON fails the step, the same way on every attempt. An input is read back before its run is stored, and `StartAsync` and `EnqueueAsync` refuse one that cannot be read, because its run could start and never resume.
- **Journal model:** a run holds its id, workflow name, input, status, output or error and timestamps. A step holds its position, name, status (`Started`, `Completed` or `Failed`), result or error and timestamps. `Started` is part of the model already; it is written from #3, before a call to a tool that is not safe to retry (section 5). The states have fixed numbers, because a store may save the number.
- **Store contract:** `IJournalStore` appends a step at the position the step states and fails with `AGLS0101-01` when the position is taken; the check and the write are one atomic operation. The fencing token of section 8 builds on it.
- **Failures:** only the code of the workflow fails a run. A step whose action throws is recorded as failed and throws `StepFailedException`, on the first attempt and on every replay, so a workflow that catches it takes the same branch every time; a workflow that does not catch it fails with the error of the step. A failed run is a normal outcome: it is returned, not thrown. Retries arrive with #3.
- **An exception of the library that the workflow throws itself:** an `AgentLedgerException` passes and leaves the run running only when a step of the context raised it, or the runner after the workflow returned. One that the code of the workflow created fails the run like any other exception: it would come back on every resume, and the resumer would execute the run for ever. The same holds for the exceptions of a waiting and an unknown step, which count only when the journal holds such a step.
- **What does not fail a run:** a store that fails to write is passed on as `AGLS0201-01`, a journal mismatch as `AGLC0201-01`, and in both cases the run stays running, so it can be resumed once the cause is fixed. A host that stops, or whose lease on the run ends, leaves the run running as well: no new step starts, and a step that throws meanwhile is not recorded, because an error during a shutdown is usually caused by the shutdown.
- **A stop the workflow cannot swallow:** the context remembers what cut an execution off: a host that stops, a lease that ended, a journal mismatch, a value that cannot be read, a store that fails, and the mistakes in a tool or a chat client (`AGLC0401-01`, `AGLC0401-02` and `AGLC0402-01`). Every further step throws it again, and the run ends with it and stays running, whether the workflow lets the exception through, catches it or wraps it. A workflow can also look at its token between two steps and return a part of its result, which nobody can tell from a workflow that finished in the same moment. So a workflow that returns after its host was asked to stop, or after its lease ended, is not stored as completed: the next resume replays its steps, which runs nothing again, and stores the outcome then.
- **Error messages:** a recorded error keeps the type name and the message of the exception, without the stack trace. The message is stored as it is, so exceptions that steps throw should not carry secrets or personal data.
- **Determinism:** `context.GetUtcNowAsync()` and `context.NewIdAsync()` record the time and a new id as steps, so a resumed run sees the values of its first attempt. Steps run one at a time; a step that starts while another step runs fails the run.
- **Effectively once, so far:** a step that finished is never executed again. A plain step runs again on resume when its host stops in the middle of its body, or when the process ends between the body and its record, because nothing marks its start; section 5 closes that gap for tools that are not safe to retry.

**Alternatives considered:**
- **`StartAsync<TWorkflow>(input)`, as first planned:** replaced by `StartAsync(workflow, input)`, because C# cannot infer the input and output types from a workflow type argument alone, so every call would have needed all three type arguments.
- **Delegates registered by name:** rejected, because a class is easier to find, to test and to give dependencies.
- **Step positions without names:** rejected, because a code change would replay the wrong results silently instead of failing.
- **A binary format for the journal:** rejected, because JSON can be read while a run is debugged.
- **Reading with the defaults of System.Text.Json, as in 0.1.0:** replaced, because a property renamed during a deployment resumed as its default, and a run completed with it.
- **`JsonSerializerOptions.Strict`:** rejected, because it also refuses a `null` in a property that is not nullable and a JSON element with a key twice. Both are values that an API really answered, not values that a change of the code made up.
- **Every property required through the contract of the type:** rejected, because a type may leave out empty properties on purpose, and a new optional property would stop every unfinished run.
- **A model response checked as strictly:** rejected, because an update of Microsoft.Extensions.AI that adds a member could then not be rolled back while runs are unfinished. Its JSON has to hold `messages` instead, so the recorded result of another step is refused.
- **A failed step for a value that cannot be read back, as in 0.1.0:** replaced, because the step failed for good although only its type has to change, and its work was lost.
- **A switch that turns the strict reads off:** rejected, because `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]` does it for the one type that needs it, where the next reader of the code sees it.
- **Last write wins in the store:** rejected, because two hosts could overwrite each other's steps.
- **Steps that run in parallel:** postponed, because their positions would depend on the order in which they finish.
- **The original exception type on a replay:** rejected, because the original exception no longer exists on a replay; the journal keeps only its type name and message, so both attempts throw `StepFailedException`.
- **A store failure as a failure of the run:** rejected, because a database that is gone for a moment would fail runs whose workflow did nothing wrong, for good.
- **Leaving a swallowed stop to the author of the workflow:** rejected, because a `catch` around a step would store a run as completed with its fallback value while the rest of its work was never done, and nothing would show it.
- **Storing a run that returned just before its host stopped:** rejected, because the library cannot know whether the workflow finished or gave up; completing it one resume later costs a replay, and a run stored as completed too early loses work for good.
- **A separate idempotency key, a string next to the run id:** rejected, because it needs a column, a unique index, a migration and rules for its length and scope, for a guarantee the primary key gives already. A caller that has only a string derives the id from it; [USAGE.md](USAGE.md#the-id-of-a-run) shows how.
- **An optional `Guid?` parameter instead of overloads:** rejected, because it would stand before the token and break every caller that passes the token by position.
- **`AGLC0302-01` for a start that meets a run in execution:** rejected, because sending a request again is no mistake, and the caller could not tell it from one.
- **A second caller that waits for the first:** rejected, because a client that gave up and calls again would hold a request open for the whole run.
- **An exception for a run that exists already:** rejected, because it is a normal outcome; PostgreSQL answers it without the errors that a violated primary key leaves in the log.
- **Workflows resolved from the root service provider:** rejected, because every resume would leave the disposable dependencies of a workflow in the root container until the host stops, and scoped dependencies could not be resolved at all.

## 16. Model calls, tools and retry budgets
**Decision:**
- **Model calls:** `context.CallModelAsync(name, chatClient, messages, options, budget)` sends the messages through an `IChatClient` in a named step and journals the `ChatResponse`. A model call is safe to retry, so it runs within a retry budget; an `HttpRequestException` with a 4xx status is not retried, except 408 and 429, because the provider answers it the same way every time. `AgentLedger.Common` references `Microsoft.Extensions.AI.Abstractions` 11.0.0 for it, the first version of the .NET 11 family, so a host is not pulled onto a later one; on .NET 11 the package brings no further dependency.
- **Tool calls of the model:** the chat client must not invoke functions itself. The workflow calls each tool the model asks for with `CallToolAsync`, so every tool call is a step of its own with the rules of its safety. A client with `FunctionInvokingChatClient` fails with `AGLC0402-01` before the call, and a response with function results fails the step, because the functions ran already.
- **What is stored of a model call:** only the response, with the JSON options of Microsoft.Extensions.AI, because its content types are polymorphic. The messages are not stored: they are often large, they may contain personal data, and the code builds them the same way on every attempt. A response with a content type of its own, which those options do not know, cannot be stored, and the step fails; the model is not asked again.
- **The tool contract:** `ITool<TInput, TOutput>` has a name, a `ToolPolicy` and `InvokeAsync(input, call)`; `ICheckableTool<TInput, TOutput>` adds `CheckAsync(input, call)`, which answers with the closed `ToolCheck`: `Done(output)`, `NotDone` or `Unknown`. The policy names the safety (`SafeToRetry`, `NeverRetried` or `Checkable`) and the budgets; a checkable tool without a check fails with `AGLC0401-02`.
- **Idempotency key:** `{runId}:{stepName}`. It is the same on every attempt and every resume, so a target that deduplicates sees one request, and it reads well in the logs of the target.
- **Write-ahead record:** a call to a tool that is never retried or checkable is appended as `Started` before the call, and `IJournalStore.CompleteStepAsync` replaces that record with the outcome, in one atomic operation that fails with `AGLS0101-03` when the position holds no started step of that name. A step thus changes at most once after it is appended. A host that stops between the record and the call leaves a call that was never made looking like an interrupted one; it is settled as an unknown outcome, which is cautious but never wrong.
- **The lease between the record and the call:** the record is accepted as long as no other host claimed the run, also when the store took longer to write it than the lease lasts. The runner therefore reads its clock once more after the record and before the call; when the lease is over, the call is not made and the run stays running. The next host finds a started record without an outcome and settles it like an interrupted call: a checkable tool is checked, and a tool that is never retried stops the run with an unknown outcome although it was not called.
- **Unknown outcomes:** for a tool that is not safe to retry, every exception means that the outcome is unknown, including a timeout and a host that stops in the middle of the call, except `ToolRejectedException`, which a tool throws when the target answered that the call did nothing. A call that took effect but whose output cannot be written as JSON is an unknown outcome as well, because a failed step would invite another call. A checkable tool is then checked within its check budget, on the token of the run only, so a workflow that gave up waiting does not skip the check: `Done` completes the step with the output the target knows, and `NotDone` fails it, so the workflow decides whether to call again under another step name. `Unknown`, a check that keeps failing and a tool that is never retried stop the run with `RunStatus.OutcomeUnknown` and the step with `StepStatus.OutcomeUnknown`. A started record without an outcome, left by a stopping host or a store that failed, is settled the same way on resume.
- **An output that cannot be read back:** the call answered, or its check found that it took effect, and the journal holds the output, so the outcome is known. The step completes with the JSON, the read fails with `AGLC0202-01`, and the run stays running. The tool is never called again, and the run goes on once the output type can read the record (section 15). A person cannot settle such a step; only the code can be fixed.
- **`NotDone` must be certain:** a call made again under another step name gets another idempotency key, so a first request that is still on its way would take effect as well. A check answers `NotDone` only when the call can no longer take effect, for example when the target confirmed that it voided the key, and `Unknown` otherwise. A resumer checks a started call only after the lease of the host that made it ended (section 17). That host lets go of the call at about the same moment, but its request can still be on its way or be worked on by the target, and a process that is paused right before the call makes it when it wakes up; both are one more reason for `NotDone` to be certain.
- **An unknown outcome ends the run:** the context remembers it, every further step throws it again, and the runner ends the run with `RunStatus.OutcomeUnknown` whether the workflow lets the exception through, catches it or wraps it. A person settles it with `IWorkflowRunner.SettleOutcomeAsync` (section 17); until then `ResumeAsync` returns the run as it is.
- **Retry budgets:** `RetryBudget` sets the number of attempts, the timeout of each attempt and the base delay of an exponential, jittered wait. Polly (`Polly.Core`, in `AgentLedger.Core` only) runs the budget on the `TimeProvider` of the runner, so the tests move a fake clock through the timeouts. The timeout ends the wait for a call also when the call ignores its token; the abandoned call keeps running, and for a tool that is not safe to retry its outcome is unknown. Tools that are safe to retry, model calls and checks are retried; a tool that is not safe to retry has exactly one attempt, and any other budget fails with `AGLC0401-01`. Only the outcome is journaled; every failed attempt is logged.
- **Default budgets:**

| Call | Attempts | Timeout of an attempt | Base delay |
|------|----------|-----------------------|------------|
| Model call | 3 | 100 s, the default timeout of `HttpClient`, so a long completion is never cut shorter than the client would cut it | 2 s, enough for most rate limits to clear |
| Tool, safe to retry | 3 | 30 s, far longer than a healthy read takes | 1 s |
| Tool, never retried or checkable | 1 | 30 s, long enough for a payment API and short enough that a call that hangs becomes an unknown outcome while the run is watched | none |
| Check | 3 | 10 s, ample for one lookup | 1 s |

**Alternatives considered:**
- **A chat client that journals every call by itself:** rejected, because its steps would get hidden names, and their positions would depend on what happens inside the client pipeline.
- **Function invocation inside the model step:** rejected, because a step that is interrupted would run all its tools again, and their safety rules would not apply.
- **Storing the prompt next to the response:** rejected for the journal; the traces of #5 show the messages of a call while it is debugged.
- **The safety told by the interface alone:** rejected, because the safety should be readable on the tool itself, next to its budgets.
- **A second record for the outcome of a started call:** rejected, because the positions in the journal would no longer match the calls of the workflow.
- **Calling a tool again after its check answered `NotDone`:** rejected as an automatic step, because the first request could still be on its way to the target; the workflow can decide it.
- **`Microsoft.Extensions.Resilience`:** rejected, because it would bring dependency injection and telemetry packages into the engine; `Polly.Core` alone is enough.
- **A hand-written retry loop:** rejected, because Polly already handles jitter, timeouts and the fake clock.
- **The fresh value on the first attempt:** rejected, because a replay reads the journal, and the arguments of a tool request, for one, come back as JSON elements instead of numbers and objects.
- **A failed step for an output that cannot be stored:** rejected, because the call took effect, and a failed step invites another call.
- **An unknown outcome for an output that cannot be read back, as in 0.1.0:** replaced, because nothing about the call is unknown, and a person would have to type in an output that the journal already holds. Strict reads would also have turned payments that succeeded into unknown outcomes.

## 17. The PostgreSQL store, leases, the resumer and approvals
**Decision:**
- **The store:** `AgentLedger.EntityFrameworkCore` implements `IJournalStore` on PostgreSQL with EF Core and Npgsql, in the `agentledger` schema with its own migration history. A host registers it with `AddAgentLedgerPostgreSql(connectionString)`, or without an argument for its own `NpgsqlDataSource` (section 12), and creates the tables with `MigrateAgentLedgerDatabaseAsync()` at startup or with the idempotent SQL script of `dotnet ef migrations script --idempotent`. The store is a singleton that opens a short context per operation from a pooled factory.
- **JSON as text:** inputs, results and outputs are stored in `text` columns, not `jsonb`, because `jsonb` reorders the keys of an object, and System.Text.Json expects the type marker of a polymorphic value, such as the content of a model response or an approval decision, as the first key.
- **Times in UTC:** Npgsql writes only UTC times to a `timestamp with time zone`, so the context converts every time to UTC on the way in, and the claims convert their raw SQL parameters; a clock with another offset stores the same instants.
- **Records that grow:** `WorkflowRun` and `StepRecord` are records with `required init` properties, so a field added later, such as the deadline of an approval, does not break the code that creates them.
- **Leases and fencing:** the runner executes a run only under a lease: an owner, an expiry and a fencing token that every claim raises. Starting a run stores it with the lease of the runner, resuming claims it first, and a run that another lease holds is refused with `AGLC0302-01`. Every write carries the token, and the store refuses a write under an old token with `AGLS0301-01`, so a host whose lease was taken over can no longer write. The expiry does not decide about writes: the outcome of a call that did finish is accepted as long as nobody claimed the run, because refusing it would turn a known result into an unknown one.
- **Two clocks that are never compared:** the store decides when a run can be claimed, and the host decides when it stops.
  - **The store** takes the owner and the duration of a lease (`LeaseRequest`) and no time of the host. It sets the expiry when it creates a run with a lease, claims or renews, and judges it, by one clock for all hosts: PostgreSQL by `clock_timestamp()`, the in-memory store by the `TimeProvider` it is created with. A host whose clock runs ahead can no longer take a live lease. `RunLease.ExpiresAt` is a time of the store, for logs only.
  - **The host** counts the duration from the moment before it asked the store, with its own `TimeProvider`, so its lease is over before the one in the store. A store that answers late leaves less of the lease, and one that answers after the whole duration leaves none: nothing executes.
  - **The exception** is the deadline of an approval. The host that stored the approval set it by its own clock, and the runner judges it by its clock, so `ClaimRunsAsync` still takes the time of the host for it. If the database judged it, a host that is behind would claim the run, find the approval not expired, and give it back at every look.
- **Leases that end on time:** one loop per run, `LeaseKeeper`, renews the lease and ends it.
  - The first renewal is due 10 seconds after the lease was asked for, for a lease of 30 seconds, and the runner refuses a heartbeat longer than half the lease. A renewal that fails in any way, a timeout that reads as a cancellation included, is tried again after half of the time that is left, at least a second by default: with a store that is down, the attempts come after 10, 20, 25, 27.5, 28.75 and 29.75 seconds.
  - Every renewal is waited for at most one heartbeat and never longer than the lease lasts, so a connection that hangs cannot hold up the end of the lease. A store that blocks the thread instead of returning its task would hold it up; then only the checks below are left.
  - When the lease ends, the token of the run is cancelled. Model calls, tool calls and checks are let go at about that moment, also when they ignore their token. A plain step that ignores its token runs to its end, because disposing the services of the workflow under running code would be worse; no further step starts after it.
  - New work never starts after the end: before every new step, every check, every approval and every call that is not safe to retry, the runner reads the clock and does not rely on the token, because after a pause the work can go on before a timer fires. The caller gets `AGLS0301-01` and the run stays running.
  - The host reads two clocks, the timestamp and the time of day, and the one that says more counts. The timestamp does not count the time a machine was suspended on every operating system, and the time of day can be set back. The price is that a time of day that is set forward by more than the time left ends a healthy lease; the run then goes on with its next resume.
- **An expired lease is not renewed:** its host stopped working on the run, so a late renewal answers as if another host had taken the lease. The renewal in PostgreSQL locks the row before it reads the clock: a write to the journal holds the same lock, and a plain `UPDATE` would judge the lease by the time before its wait.
- **What stays open:** a pause of the process between the last look at the clock and an unsafe call, and a target that still works on a request the host let go. No check on the host closes these; the started record and a check that answers `NotDone` only when it is certain (section 16) keep them safe. A database clock that jumps forward, for example after a failover to another server, ends leases early, and the fencing token and the same rules cover it. Hosts on 0.1.0 still claim by their own clock, so the guarantee starts when the last of them is gone.
- **Atomic checks in PostgreSQL:** an append, a completion and a run update lock the row of their run (`FOR UPDATE`) and check the token and the position under the lock. A claim is one `UPDATE ... RETURNING`, and the claim of a resumer selects its candidates with `FOR UPDATE SKIP LOCKED`, so two resumers never get one run and neither waits for the other.
- **The resumer:** `AddAgentLedgerResumer()` adds a hosted service that looks every 10 seconds and claims as many runs as it has free slots, at most 10 per look and 4 at once by default, so at most 4: running runs whose lease expired or that were enqueued, decided or settled, and waiting runs whose deadline passed. It claims the runs that changed least recently first, and a claim counts as a change, so a run that fails on every resume and stays running, as section 15 requires, waits behind the others instead of taking every claim. The claim and the slots do not take the stopping token, so a host that stops right after a claim gives every claimed run back at once, provided the claim finishes within the shutdown timeout of the host; a claim that the database holds longer leaves its leases to expire, as after a crash. `IWorkflowRunner.EnqueueAsync` stores a run without executing it and returns its id at once, for the resumer. A generic host also checks the options and the names of the registered workflows when it starts, and builds the runner with its store, so a wrong value, a duplicated name and a missing data source fail the start.
- **The API of a resumer:** `WorkflowRunner.ClaimRunsAsync(maxCount)` claims runs under leases of the runner, and `ResumeClaimedAsync(lease)` executes one and releases its lease. They are on the class and not on `IWorkflowRunner`, because only a resumer needs them. `ResumeClaimedAsync` renews the lease before it executes anything, so a lease that expired or that another host took over ends with `AGLS0301-01` and no step runs; the store judges that by its clock, so a caller may take its time. It costs one more write per claimed run. A claim that cannot be used, because the host is stopping or the store fails, is given back, and the same lease passed in twice executes the run once.
- **Approvals:** `context.WaitForApprovalAsync(name, request, expiresAfter)` stores the step as waiting, with the request and a deadline recorded on the first attempt, and the run stops with the status `Waiting`; it holds no lease and no thread while it waits. `IWorkflowRunner.DecideAsync` records an `ApprovalDecision`, approved or rejected with who decided, and sets the run running again for the next resume, which hands the decision to the workflow. The step keeps the request next to the decision, so the journal shows what was approved. Who may decide is the host's to check.
- **Two writes, the run first:** a decision and a settlement each write the run and the step. The run is set running first, so a store that fails between the two writes leaves a running run whose step still waits or still has an unknown outcome; the next resume restores the state, and the call can be sent again. The other order would leave a waiting run whose step has its decision, which no call could move before its deadline. A waiting run whose deadline passed while no step waits or expired goes on with its decision instead of expiring.
- **Expiry:** a run whose deadline passed without a decision ends with the status `Expired` and an error that names the approval, and the workflow does not go on. A decision after the deadline, while the run still waits, is refused with `AGLC0303-03` and expires the run as well; once a resumer expired the run, a decision is refused with `AGLC0303-01`, and with `AGLC0302-01` while a resumer holds the run.
- **Settling an unknown outcome:** `IWorkflowRunner.SettleOutcomeAsync` records what a person found out about a call whose outcome stayed unknown: `TookEffect` completes the step with the output, so the workflow goes on without calling the tool again, and `DidNotTakeEffect` fails the step, so the workflow decides. The steps of a tool that is not safe to retry record the name of its output type, with its namespace and type arguments but without assembly versions, so a deployment between the stop and the settlement does not change it, and a `TookEffect` of another type is refused with `AGLC0304-02` before anything is written, because its output would fail on every resume or read back with another meaning. An output of the right type that cannot be read back from JSON is refused with `AGLC0202-01`, and the outcome stays unknown as well.
- **Integration tests:** `AgentLedger.Core.IntegrationTests` runs against PostgreSQL in Testcontainers, from the pinned image `postgres:18.7-alpine`, with one container per test run and a fresh database per test. The Windows jobs of CI skip them, because Windows runners cannot start Linux containers.

**Alternatives considered:**
- **`jsonb` columns:** rejected, because they reorder the keys of an object, which breaks the type marker of polymorphic values; nothing queries inside the JSON today.
- **A row lock held for the whole run:** rejected, as in section 8, because a run that waits minutes for a model cannot keep a transaction open; the lease lives in columns instead.
- **The clock of each host for the leases:** used in 0.1.0 and replaced, because two hosts with clocks a minute apart could execute one run at the same time. The fake clock of the tests does not reach the clock of the database, which was the reason for it; the runner still stops by its `TimeProvider`, and the tests of the PostgreSQL store move the expiry in the table instead.
- **No lease check right before an unsafe call:** decided in 0.1.0 and reversed, because the fencing token under the row lock proves only that nobody claimed the run before the write. A started record that takes longer to write than the lease lasts is accepted, and the tool was called after the lease had ended. The check costs an unknown outcome for a call that was not made, in that rare case; a pause after the check stays open, as before.
- **The expiry of the lease compared with the clock of the host before a claimed run executes:** rejected, because the two clocks are never compared; the renewal asks the one that counts.
- **The moment of the claim as a parameter of `ResumeClaimedAsync`:** used while the method was internal and rejected for a public one, because a caller that passes a wrong moment would execute a run under a lease that is over.
- **The polling loop in `AgentLedger.Core`:** rejected, because a background service belongs to a host, and the engine works without one.
- **The time of the host as a parameter that the store ignores:** rejected, because it would mislead the authors of other stores, and a changed signature shows them the new contract when they compile.
- **`CancelAfter` for the end of the lease:** rejected, because an exception of a cancellation callback on the thread of a timer ends the process, and with it every other run of the host.
- **A second task that only watches the clock:** rejected, because a loop that waits for each renewal no longer than the lease lasts ends it at the same moment.
- **Stopping some seconds before the expiry:** rejected, because the lease of the host is over first anyway; a margin would only shorten every lease.
- **One store operation for both writes of a decision:** rejected, because writing the run first makes a failure between the writes recoverable without changing the store contract.
- **An attempt limit that fails a run that keeps failing:** rejected, because section 15 keeps such a run running until its cause is fixed; the order of the claims keeps it from blocking the others.
- **Handing an expired approval to the workflow as an answer:** rejected, because a workflow that forgets the case would leave the run in limbo; an expired approval ends the run.
- **A default deadline for approvals:** rejected, because how long a person may take depends on the decision.
- **Two stacked pull requests for the store and the approvals:** rejected, because they belong to one issue.

## 18. Tracing, the refund agent sample and release 0.1.0
**Decision:**
- **No OpenTelemetry dependency in the library:** AgentLedger emits its telemetry through the `ActivitySource` and `Meter` of the .NET runtime, as Microsoft recommends for libraries. `AgentLedgerDiagnostics` names both, so a host subscribes with `AddSource` and `AddMeter`. The meter comes from the `IMeterFactory` of the host when there is one.
- **Spans on the generative AI conventions:** each execution of a run is an `invoke_workflow {workflow}` span with `gen_ai.operation.name` and `gen_ai.agent.name`; a tool call is an `execute_tool {tool}` span with `gen_ai.tool.name` and `gen_ai.tool.type`; any other step is a `step {name}` span. The reference is semantic-conventions-genai 0.1.0, whose documents are all marked as in development. Attributes of AgentLedger itself, such as the run id, the outcome and the safety of a tool, live under `agentledger.*`.
- **No inference span of its own:** the step span of a model call is the parent of the `chat {model}` span that `UseOpenTelemetry()` of Microsoft.Extensions.AI records, so the token usage is recorded once, by the chat client.
- **Replays and resumes:** a replayed step did no work and gets no span; the run span counts the replayed steps. A run stores the W3C trace context of the span that created it, the request that enqueued it or its first execution, and every later execution links to that trace instead of joining it, because a resume can come hours later on another host. An execution is a resume when the run was claimed before, which the fencing token of its lease tells: an enqueued run is stored with token 0, a started run with 1, and every claim raises it. The first execution of an enqueued run is no resume; one after a crash, a decision, a settlement or for an expiry is. The signal is close, not exact: a claim given back without executing anything, such as one a stopping resumer gives back, marks the next first execution as a resume, which telemetry can bear; an exact signal would need a marker of its own on the run.
- **Starts that execute nothing:** a start under an id whose run ended or executes elsewhere gets no span and no duration. The span of a new run begins before the run is created, because the run stores it, so a store that fails there is an error on the span. A host that loses the race for a new run takes the recorded flag from its span again, and exporters drop it.
- **Errors and outcomes:** the run span is an error only when the run failed or AgentLedger itself failed, a lost lease included; a stopped host, a waiting approval and an expiry are outcomes, not errors. An unknown outcome is an error on its tool span, where it happened. The heartbeat of a run started inline runs inside its span, so its renewals show up there; on a resumed run they belong to no span.
- **Retries:** each failed attempt that is tried again is an `agentledger.retry` event on the span of its step, with the attempt and the type of the error.
- **No content:** spans and metrics carry no inputs, outputs or exception messages, because those can hold personal data; an error is named by its type or AgentLedger error code. Message content stays opt-in on the chat client.
- **Metrics:** `agentledger.run.duration` and `agentledger.step.duration` in seconds, `agentledger.run.resumes`, `agentledger.lease.lost` and `agentledger.tool.outcome_unknown`, with tags of low cardinality only: never a run id. Token metrics stay with Microsoft.Extensions.AI. Every log line of an execution is in a scope with the run id and the workflow name.
- **The sample:** the model step reads the request as structured output, `look-up-order` is safe to retry, refunds above 100 EUR wait for an approval, and `pay-refund` is checkable. A scripted chat client reads the requests by default, so the sample needs no API key; `Model:Provider=OpenAi` uses any OpenAI-compatible endpoint.
- **The fake payment API as a service of its own:** it charges every call without deduplicating it, records a charge before it answers, answers 30% of the charges after the agent gave up, and lists the charges of an idempotency key, which is the check. Its charges survive a crash of the agent, which is what the crash demo counts.
- **Docker Compose:** the agent, the payment API, PostgreSQL and the Aspire dashboard, on pinned images; the services run on the chiseled ASP.NET Core image as a non-root user, with an exec-form entrypoint. The sample keeps database spans only inside another span, so the queries of the resumer do not bury the traces of the runs.
- **A deterministic crash:** `Demo:CrashAfterPaymentOfOrder` ends the host with `Environment.FailFast` right after the payment API answered the charge of one order, before the tool returns and so before the journal records it; the payment API answers that order on time (`FakePayments:OnTimeOrders`), so the crash never races the check of a late answer. `demo/crash-demo.ps1` runs the demo and fails unless the payment API holds exactly one charge for the run, and a CI job runs it on Linux.
- **Packages:** `AgentLedger.Common`, `AgentLedger.Core`, `AgentLedger.Hosting` and `AgentLedger.EntityFrameworkCore`, with the symbols embedded in the assemblies, the repository commit for Source Link and package validation. The symbols are embedded because a `.snupkg` needs a symbol server, which a folder of packages does not have. The packages carry a README of their own, because package managers render neither Mermaid nor relative images.
- **API compatibility:** package validation compares the public API of each package with the same package of the release that `AgentLedgerApiBaseline` names, 0.1.0 for now. The CI pack and the release download those packages from that GitHub release and hand them to the pack as files, so the SDK never looks for them in a package source, where anyone could publish a package under these names. A break fails the pack; a deliberate one, which a 0.x minor version may make, goes into a `CompatibilitySuppressions.xml` of its project, so the review sees it. The first one is the dropped `net10.0` (`PKV006`). Package validation compares only frameworks that both packages have, so with 0.1.0 as the baseline it compares no API at all; the target `CompareApiAcrossFrameworks` in `Directory.Build.targets` compares the `net10.0` assembly of the baseline with the new `net11.0` one instead, and stops by itself once the baseline is a release for .NET 11. A local pack without the downloaded packages skips both.
- **Publishing:** a `v*` tag runs `release.yml`: a test job without the tokens that publish, then a publish job in the `release` environment, which needs the approval of the owner. The publish job reads the notes from the section of the version in the changelog and stops when it is missing or holds no text, packs with the version of the tag, and creates the GitHub release with the packages as its files. A run again after a failure uploads only the packages the release is missing, so a package a host may have restored already is never replaced by another build of the same version. `v0.1.0-rc.1` publishes the prerelease `0.1.0-rc.1`, and `v0.1.0` publishes `0.1.0`.
- **Installing:** a host downloads the packages of a release into a folder and adds it as a package source, with a package source mapping that restores `AgentLedger.*` from that folder only; [USAGE.md](USAGE.md#installation) shows the `nuget.config`.
- **Dependency floors:** the libraries ask for the lowest .NET 11 versions, `Microsoft.Extensions.AI.Abstractions` 11.0.0 and `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, which brings EF Core 11, and for `Polly.Core` 8.9.1, so a host is not forced onto later patches. The versions for .NET 10 would work too, but a host on .NET 11 would then start on EF Core 10, and one on EF Core 11 would have to reference the Npgsql provider itself. The abstractions of logging, dependency injection and hosting are part of .NET 11, so the libraries reference no packages for them. The integration tests run the store on these lowest versions; the refund agent runs it on the latest patch of EF Core 11, which the crash demo covers.

**Alternatives considered:**
- **An `AgentLedger.OpenTelemetry` package with an `AddAgentLedger()` helper:** rejected for now, because two public constants do the same without another package.
- **An inference span of AgentLedger for model calls:** rejected, because the chat client records one already, and two would count the tokens twice.
- **Resumed executions inside the trace that created the run:** rejected, because a trace that spans hours and hosts is hard to read and some backends drop it; a link keeps the executions apart and connected.
- **`gen_ai.*` metrics:** rejected for now, because semantic-conventions-genai 0.1.0 renamed them, and Microsoft.Extensions.AI still emits the old names.
- **A fake payment API inside the agent:** rejected, because the crash would wipe the charges that prove no refund was paid twice.
- **Killing the container at a random moment for the demo:** rejected for the script, because the moment between the charge and its record lasts milliseconds; [USAGE.md](USAGE.md#crash-demo) still shows `docker compose kill` by hand.
- **Publishing to nuget.org:** postponed, because an account there needs a Microsoft account. The packages are ready for it: moving there takes a push step with trusted publishing, so no API key is stored.
- **GitHub Packages:** rejected, because restoring from it needs a GitHub token, even for a public package.
- **Project references to a clone of the repository:** rejected, because a host would get no versions and would build the libraries with the warning rules of this repository.
- **Only `0.1.0-preview.1`:** rejected, because the issue asks for 0.1.0; the release candidate is the preview.

## 19. A portal with sign-in over the refund workflows
The refund agent answered anybody who reached it, and nothing tied a run to a person. The portal shows the workflows to the people they belong to, and the backend for frontend pattern behind it.

**Decision:**
- **Identity:** the portal signs users in at Duende's public demo IdentityServer (`https://demo.duendesoftware.com`) with the client `interactive.confidential`: authorization code with PKCE, the scopes `openid profile email api`, and the demo users alice and bob. Duende publishes the client secret, so it is in `appsettings.json` with a comment saying so. The client allows no refresh token, so a session lasts as long as its access token, one hour, and the portal then signs the user in again.
- **Backend for frontend:** `AgentLedger.Samples.Portal` hosts the React app and Duende BFF 4. The access and identity tokens stay in a server-side session; the browser holds only a session cookie, SameSite Strict, with the `__Host-` prefix over HTTPS. Every call from the app carries `X-CSRF: 1`, which a cross-site form or link cannot send. With a connection string the sessions and the Data Protection keys live in PostgreSQL, in the `portal` schema, so a restart keeps everybody signed in.
- **Two kinds of token:** `/api/refunds` is forwarded to the refund agent with the token of the signed-in user, so the agent sees who calls. `/api/summary` is forwarded with a client credentials token of the portal's own client, so the landing page shows the counts before anybody signed in.
- **The refund agent's API:** it accepts only access tokens of the demo IdentityServer for the audience `api`, of type `at+jwt` and with the scope `api`; `/health` stays open. The caller is the `sub` of a user, or `client:` and the `client_id` of a machine.
- **Ownership in the sample:** the table `refunds.requests` records who filed each run; without a database a list in memory does. The agent makes the id of the run and writes the record first, then enqueues the run under that id, so no refund executes without an owner. A caller lists and reads only their own refunds; the refund of somebody else is answered like one that does not exist, with a 404, so nobody learns which run ids exist.
- **Approvers:** `Refunds:Approvers` names the subjects that may approve and settle; the compose file names bob. The decider and the settler come from the token, not from the request body. An approver may not decide or settle their own refund, so nobody approves a payment to themselves, and their inbox leaves their own refunds out. A run without an ownership record cannot be decided or settled at all, so the check fails closed.
- **Input limits:** a refund text holds at most 2,000 characters, a comment, a reason and a charge id at most 500, so a caller cannot fill the journal and the table with a single request.
- **The library stays as it is:** it has no query for runs, so the sample lists its own records and reads the status of each run, at most 200 of the newest. The summary reuses its counts for 5 seconds; the approvals of an approver are read on every call, which is fine for one approver and a page that refreshes on demand.
- **Browser protections:** every answer of the portal carries a Content Security Policy that allows only its own scripts and forbids framing, so a hostile page cannot trick an approver into a click on Approve; Emotion, under MUI, injects its styles at runtime, so styles may be inline. A sign-in that fails or is cancelled at the provider returns the user to the landing page instead of an error.
- **The React app:** React 19, Vite 8, TypeScript 6.0 (typescript-eslint supports nothing newer yet), react-router, MUI and TanStack Query, which keeps the server state and polls a run every 2 seconds while it runs or waits. It is tested with Vitest, Testing Library and MSW, and checked with ESLint and Prettier; `npm run check` runs it all, in CI too.
- **The crash demo:** the agent needs a token now, so the script gets a client credentials token of the demo client first. The CI job therefore depends on the demo IdentityServer being up.
- **Licence:** Duende BFF is free for development, testing and personal projects. The portal is a demo that runs on the machine of whoever looks at it, never a hosted service, and runs in the trial mode of the BFF.

**Alternatives considered:**
- **Keycloak or another identity provider in the compose file:** rejected, because a realm, its clients and its users are setup that shows nothing about the portal; the demo IdentityServer has clients and users ready.
- **A token endpoint and a user service written for the sample:** rejected, because an identity provider of our own is code a reviewer must trust, and it proves less than a real one.
- **Cookies, OpenID Connect and YARP without Duende BFF:** rejected for this sample, because the session store, the token handling and the anti-forgery check would be code of our own that Duende BFF already gets right.
- **A query API for runs in the library:** rejected for now, because a new member of `IJournalStore` breaks every store implemented outside the library; it is worth its own milestone.
- **Redux with sagas for the state of the app:** rejected, because the app keeps no client state worth a store; TanStack Query covers the server state.
- **A switch that turns the authentication of the agent off for the crash demo:** rejected, because a switch that disables security is a trap.
- **Writing the ownership record after the run:** used until the caller could choose the run id, and replaced. When the write of the record failed, the run executed without an owner: at or below the approval threshold the refund was paid and no list showed it, and above it nobody could decide it, so it expired.
- **Removing the record when the run cannot be enqueued:** rejected, because a journal that lost its answer may have stored the run, which would then have no owner. A record without a run pays nothing; the lists, the approvals and the summary skip it, although it takes one of the places they read.
- **Enqueuing the runs of such records later:** rejected, because the caller got an error and may have filed the refund again, so it would be paid twice.
- **A key from the client for `POST /refunds`:** not done. A client that repeats a request whose answer was lost still files a second refund, because every request gets a new run id; an `Idempotency-Key` header with one GUID per form would close that.
- **Recording the decider by subject:** not done in the sample, which records the display name from the token, `Approved by Bob Smith.`, because the demo users have fixed names. A real deployment records the subject too, since names are free text and need not be unique.
- **Data Protection keys protected at rest:** not done in the sample, which stores the keys in PostgreSQL unencrypted, next to the sessions they protect, and logs a warning about it. Whoever reads that table can decrypt the sessions and the access tokens in them; a real deployment protects the keys with a certificate or a key vault, and gives the portal its own database role.
