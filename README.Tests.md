# Tests

How the tests are organised, named and run.

## Table of contents
- [Test projects](#test-projects)
- [Libraries](#libraries)
- [Running the tests](#running-the-tests)
- [Conventions](#conventions)

## Test projects
| Project | What it covers |
|---------|----------------|
| `AgentLedger.Core.Tests` | The runner, the step replay and the in-memory store: a stop at the start of every step of a run (`ResumeAsync_GivenAStopAtTheStartOfEachStep_ShouldRunEveryStepExactlyOnce`), a record lost between a step and the journal, a store that fails to write, a host that stops before or during a step, a caught step failure on both attempts and two callers for one run. The tool and model calls: a payment whose answer was lost is checked instead of charged again (`CallToolAsync_GivenAPaymentThatTimesOutAfterCharging_ShouldCheckInsteadOfChargingAgain`), a host or a store that fails in the middle of a charge, checks that cannot tell or keep failing, a call that hangs into its timeout, retry budgets, a replayed model response and the refusal of a client that invokes functions. The leases: a heartbeat that keeps a long run, a renewal that hangs or fails until the lease ends and stops the step in time, to the millisecond in `LeaseKeeperTests`, a host that was suspended, a started record that outlives the lease (`CallToolAsync_WhenTheStartedRecordOutlivesTheLease_ShouldNotCallTheTool`), a call, a check and an approval that do not begin once the lease is over, and a second host refused while the first holds the run. Workflows that catch a stop, a store failure or a mistake in a tool and still do not complete their run, and one that throws an exception of the library itself and fails. The run ids that a caller chooses: a request sent again for a run in every state, a lost answer, another input or workflow, two callers of one runner, and another host that creates the run first. A claimed lease that expired, was taken over or is passed in twice. The reads of the journal: a step of every kind as 0.1.0 recorded it (`ResumeAsync_GivenAJournalOfVersion010_ShouldReplayEveryStepWithItsValue`), the changes of a type that are refused and the ones that are not noticed (`JournalSerializerTests`), what an input or a settled output loses in JSON and what only looks different after a round trip (`LostValuesTests`), a step and a tool that do not run because JSON would drop a field of their result, and a payment whose output cannot be read back and is never made again. Approvals that wait, are decided, rejected or expire, a late decision, and settlements of an unknown outcome. The background resumer, which executes enqueued runs, carries decided runs on and ends expired ones. The telemetry: a run span with a span per step, named by the generative AI conventions, a resume that links to the first trace and shows only the steps it executed (`ResumeAsync_AfterAStop_ShouldRecordOnlyTheExecutedStepsAndLinkToTheFirstTrace`), errors without their messages, retry events, a store that fails to create a run, a repeated start that leaves no trace, and the durations and counters. The options in a generic host: every property bound from a section by the source generator, and a start that fails for each value out of range and for options registered the way of 0.1.0 (`HostOptionsTests`). Also the hosting registration with a scope per execution, the dependency rules between the projects (`ProjectDependenciesTests`), the packages that show their internals to nobody but tests (`PublicSurfaceTests`) and the error code register (`ErrorCodesTests`). |
| `AgentLedger.Core.IntegrationTests` | The PostgreSQL store against a real database in a container: the migrations, the fencing token that refuses the writes of a host whose lease was taken over, one creation and one claim among many concurrent ones, leases judged by the clock of the database also for a host whose clock is ahead, a renewal that waits for a lock past the expiry, `FOR UPDATE SKIP LOCKED`, and JSON that comes back exactly from the text columns. Two hosts with their resumers on one database execute every step of 20 runs exactly once (`Resumers_OnTwoHostsSharingOneDatabase_ShouldExecuteEveryStepExactlyOnce`), and a host takes over the run of a host that died once its lease expired. Eight callers on two hosts start one run id at the same moment, twenty times, and every step runs once (`StartAsync_OnTwoHostsWithOneRunId_ShouldExecuteEveryStepExactlyOnce`). The registration of the store: a malformed connection string and a missing data source fail the start, a database that is down does not, and a data source of the host carries the journal. Approvals and their expiry on the real store. |
| `AgentLedger.Samples.RefundAgent.Tests` | The refund agent API in the test process, with tokens signed by a key of the tests, the in-memory journal and request store and a stubbed payment API. Authentication: 401 without a token, for a token that is not an access token or is for another audience, and 403 without the scope `api`. Ownership: a user lists only their own refunds and gets 404 on the refund of another user (`GetRefundAsync_GivenTheRefundOfAnotherUser_ShouldReturnNotFound`), while an approver reads every refund. The approver policy: only approvers reach the approvals, the decisions and the settlements, and a decision is recorded under the name from the token. The owner is stored before the run, and a journal that fails or loses its answer leaves no refund that is paid without an owner. The summary with a client token, `/refunds/me`, a machine caller that files and reads its refund, and the error of a failed run given without its message. Also the in-memory request store and the rules that name the caller (`CallerTests`). |
| `AgentLedger.Samples.Portal/ClientApp` (Vitest) | The React app of the portal, with the calls to the BFF answered by MSW: every call carries `X-CSRF: 1` and the cookie, a 401 sends the user to sign-in, the list of refunds, the details page that stops polling once a run ended, and the Approvals link and page that only an approver sees. `npm run check` runs them with the type check, the lint and the build; the Playwright walkthrough in `e2e` needs the live demo IdentityServer and runs by hand only. |
| `AgentLedger.CommonTests` | Shared helpers: `CountingWorkflow`, `DelegateWorkflow`, `CrashPlan` (stops the host at the start of a chosen step), `FaultyJournalStore` (fails a chosen write once, the way a database fails for a moment, acts right before or after a run is created, and lets renewals hang or fail), `FakePaymentTool` (a payment API that charges every call and times out, hangs or rejects on demand, with a check by idempotency key), `DelegateTool`, `FakeChatClient` (answers from a script and counts the requests), `SpanRecorder` (keeps the spans of the trace a test started, so tests that run at the same time do not mix), `StepCounter` and `DictionaryWorkflowCatalog`. It contains no tests, so the scripts skip it. |

The folders inside a test project mirror the folders of the project under test.

## Libraries
- **xUnit v3** for the tests. The test projects are built on Microsoft.Testing.Platform, and the .NET SDK runs such projects with `dotnet test` only when `global.json` names it as the test runner.
- **Shouldly** for the assertions.
- **`Microsoft.Extensions.TimeProvider.Testing`** (`FakeTimeProvider`) for anything that depends on time, including the Polly timeouts of the retry budgets. The tests that spend a budget use one without a wait between attempts, so they need no clock at all.
- **Microsoft.Extensions.AI** for `FunctionInvokingChatClient`, which the library itself does not reference; a test proves that a client built with it is refused.
- **NSubstitute** for substitutes.
- **`Microsoft.AspNetCore.Mvc.Testing`** (`WebApplicationFactory`) for the refund agent API, which the tests call over an in-memory server.
- **`Microsoft.Extensions.Diagnostics.Testing`** (`MetricCollector`) for the metrics. Each test passes the runner a meter factory of its own, so it sees only its own measurements.
- **Microsoft.Testing.Extensions.TrxReport and CodeCoverage** for the TRX report and the Cobertura coverage file of every test project.
- **Testcontainers** for PostgreSQL in the integration tests. One container, on the pinned image `postgres:18.7-alpine`, serves the whole run, and every test gets a database of its own.

The integration tests run on the lowest package versions the libraries ask for: EF Core 11.0.0 and Npgsql 11.0.0, which come with the store, and Microsoft.Extensions.AI 11.0.0. The other test projects use later patches, and the refund agent runs the store on EF Core 11.0.1, which the crash demo covers.

## Running the tests
```powershell
./run-tests.ps1
./run-tests.ps1 -Configuration Release
```

- The scripts build the solution and start each test assembly through the dotnet host. That also works on machines whose security policy blocks new executables, where `dotnet test` cannot start the test executable.
- The scripts fail when they find no test project, so a renamed folder cannot turn into a green run with zero tests.
- Every test project writes a TRX report and a Cobertura coverage file to `TestResults/<project>`; CI uploads the folder of every job, also after a failure.
- `dotnet test --solution AgentLedger.slnx` runs the same tests where the test executables are allowed to start.
- The integration tests need Docker with Linux containers. Where it is missing, set `AGENTLEDGER_SKIP_INTEGRATION_TESTS` to `true` and they are reported as skipped instead of failing.
- CI runs `run-tests.sh` on Linux and `run-tests.ps1` on Windows, each in Debug and Release. The Windows runners cannot start Linux containers, so the Windows jobs skip the integration tests and the Linux jobs run them. Debug treats compiler, analyzer and code style warnings as errors, so a new warning fails the pipeline.
- CI also packs the libraries, which runs the package validation and compares their public API, also across target frameworks, with the packages of the release that `AgentLedgerApiBaseline` in `Directory.Build.props` names, and runs the crash demo of the README (`demo/crash-demo.ps1`) on Linux: the refund agent crashes after a payment, starts again, and the job fails unless the payment API holds exactly one charge.

## Conventions
- Name a test `Method_GivenCondition_ShouldOutcome`, or `Method_ShouldOutcome` when there is no condition. `When...` and `After...` are fine in the middle segment.
- Write a one-line comment above each test that says why the case matters.
- Mark the sections with `// Arrange`, `// Act` and `// Assert`, or `// Act & Assert` when they cannot be separated.
- Group the tests of one method in `#region <Method>` and keep the private helpers at the bottom of the class.
- Build the substitutes and the system under test (`_sut`) in the constructor, with a comment on every default stub.
- Pin GUIDs and dates as `static readonly` fields, and use `FakeTimeProvider` instead of the system clock.
- Assert with Shouldly; check calls with `Received(1)` and `Arg.Is`.
- Pass `TestContext.Current.CancellationToken` to every call that takes a token; the xUnit analyzer enforces it.
- Ship every bug fix with a test that fails without the fix.
