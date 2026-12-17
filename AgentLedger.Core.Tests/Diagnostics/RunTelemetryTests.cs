using System.Diagnostics;
using System.Diagnostics.Metrics;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Tools;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Diagnostics;
using AgentLedger.Core.Options;
using AgentLedger.Core.Services;
using AgentLedger.Core.Stores;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Core.Tests.Diagnostics;

// The spans and metrics of runs and steps, read back through a listener and a meter factory of the
// test's own, so tests that run at the same time do not see each other's telemetry.
public sealed class RunTelemetryTests : IDisposable
{
    private const string WorkflowName = "telemetry";

    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid s_chosenRunId = Guid.Parse("019c0a00-0000-7000-8000-000000000001");
    private static readonly WorkflowRunnerOptions s_runnerOptions = new() { Owner = "this-host" };
    private static readonly TimeSpan s_leaseDuration = s_runnerOptions.LeaseDuration;

    private readonly InMemoryJournalStore _journal;
    private readonly FakeTimeProvider _timeProvider = new(s_startTime);

    // The store judges its leases by a clock of its own, as a database does.
    private readonly FakeTimeProvider _storeClock = new(s_startTime);
    private readonly StepCounter _counter = new();
    private readonly DictionaryWorkflowCatalog _catalog = new();
    private readonly SpanRecorder _spans = new();
    private readonly ServiceProvider _metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly WorkflowRunner _sut;

    public RunTelemetryTests()
    {
        _journal = new InMemoryJournalStore(_storeClock);
        _sut = CreateRunner(_journal);
    }

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region StartAsync

    // A trace must show a run as one unit: a span for the run, with a span for every step under it,
    // named as the generative AI conventions name an agent workflow and a tool call.
    [Fact]
    public async Task StartAsync_GivenAWorkflowWithSteps_ShouldRecordARunSpanWithAChildSpanPerStep()
    {
        // Arrange
        var findOrder = new DelegateTool<string, string>("find-order", ToolPolicy.SafeToRetry, (orderId, _, _) => Task.FromResult($"{orderId} for 25 EUR"));
        var chatClient = new FakeChatClient().Answer("The order qualifies for a refund.");
        var workflow = new DelegateWorkflow<string, string>(WorkflowName, async (context, input, token) =>
        {
            var orderId = await context.StepAsync("normalise-order-id", _ => Task.FromResult(input.ToUpperInvariant()), token);
            var order = await context.CallToolAsync(findOrder, orderId, token);
            var response = await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, order)], cancellationToken: token);
            return response.Text;
        });
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        var runId = await _sut.StartAsync(workflow, "order-1", TestToken);

        // Assert
        var spans = _spans.SpansOf(trace.TraceId);
        var runSpan = spans.Single(span => span.DisplayName == $"invoke_workflow {WorkflowName}");
        runSpan.ParentSpanId.ShouldBe(trace.SpanId);
        runSpan.GetTagItem("gen_ai.operation.name").ShouldBe("invoke_workflow");
        runSpan.GetTagItem("gen_ai.agent.name").ShouldBe(WorkflowName);
        runSpan.GetTagItem("agentledger.run.id").ShouldBe(runId.ToString());
        runSpan.GetTagItem("agentledger.run.resumed").ShouldBe(false);
        runSpan.GetTagItem("agentledger.run.outcome").ShouldBe(nameof(RunStatus.Completed));
        spans.Where(span => span.ParentSpanId == runSpan.SpanId).Select(span => span.DisplayName)
            .ShouldBe(["step normalise-order-id", "execute_tool find-order", "step read-request"]);
        var toolSpan = spans.Single(span => span.DisplayName == "execute_tool find-order");
        toolSpan.GetTagItem("gen_ai.operation.name").ShouldBe("execute_tool");
        toolSpan.GetTagItem("gen_ai.tool.name").ShouldBe("find-order");
        toolSpan.GetTagItem("gen_ai.tool.type").ShouldBe("function");
        toolSpan.GetTagItem("agentledger.tool.safety").ShouldBe(nameof(ToolSafety.SafeToRetry));
        spans.Single(span => span.DisplayName == "step read-request").GetTagItem("agentledger.step.kind").ShouldBe("model");
    }

    // Later executions link to the trace that created the run, so the run must store that trace:
    // for a run that starts inline, the span of its first execution.
    [Fact]
    public async Task StartAsync_ShouldStoreTheRunSpanAsTheTraceOfTheRun()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        var runId = await _sut.StartAsync(workflow, 2, TestToken);

        // Assert
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().TraceParent.ShouldBe(runSpan.Id);
    }

    // A failure must show as an error in the trace, but its message can hold personal data, so no
    // span may carry it; the type of the exception names the error instead.
    [Fact]
    public async Task StartAsync_GivenAFailingStep_ShouldMarkTheSpansAsErrorsWithoutTheMessage()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>(WorkflowName, async (context, _, token) =>
            await context.StepAsync<int>("charge", _ => throw new InvalidOperationException("The card of alice@example.com was declined."), token));
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        await _sut.StartAsync(workflow, 1, TestToken);

        // Assert
        var spans = _spans.SpansOf(trace.TraceId);
        spans.ShouldAllBe(span => span.Status == ActivityStatusCode.Error);
        spans.ShouldAllBe(span => Equals(span.GetTagItem("error.type"), typeof(InvalidOperationException).FullName));
        spans.Single(span => span.DisplayName == "step charge").GetTagItem("agentledger.step.outcome").ShouldBe("Failed");
        var tagValues = spans.SelectMany(span => span.TagObjects).Select(tag => Convert.ToString(tag.Value) ?? string.Empty).ToList();
        tagValues.ShouldNotContain(value => value.Contains("alice@example.com"));
        spans.ShouldAllBe(span => string.IsNullOrEmpty(span.StatusDescription));
    }

    // An unknown outcome waits for a person, so it must stand out in the trace and be counted.
    [Fact]
    public async Task StartAsync_GivenACallThatTimesOutAfterCharging_ShouldRecordAndCountTheUnknownOutcome()
    {
        // Arrange
        using var unknownOutcomes = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.tool.outcome_unknown");
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = new DelegateWorkflow<PaymentRequest, PaymentReceipt>(WorkflowName, (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        await _sut.StartAsync(workflow, new PaymentRequest("order-1", 25.00m), TestToken);

        // Assert
        var toolSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"execute_tool {FakePaymentTool.ToolName}");
        toolSpan.GetTagItem("agentledger.step.outcome").ShouldBe("OutcomeUnknown");
        toolSpan.Status.ShouldBe(ActivityStatusCode.Error);
        var measurement = unknownOutcomes.GetMeasurementSnapshot().ShouldHaveSingleItem();
        measurement.Value.ShouldBe(1);
        measurement.Tags["gen_ai.tool.name"].ShouldBe(FakePaymentTool.ToolName);
    }

    // A retry is invisible in the journal, which keeps only the outcome; the trace must show it.
    [Fact]
    public async Task StartAsync_GivenAToolThatFailsOnce_ShouldAddARetryEventToItsSpan()
    {
        // Arrange
        var attempts = 0;
        var policy = new ToolPolicy(ToolSafety.SafeToRetry, new RetryBudget(MaxAttempts: 3, AttemptTimeout: TimeSpan.FromSeconds(30), BaseDelay: TimeSpan.Zero));
        var tool = new DelegateTool<string, string>("find-order", policy, (orderId, _, _) =>
            ++attempts == 1 ? throw new TimeoutException("The order service did not answer.") : Task.FromResult(orderId));
        var workflow = new DelegateWorkflow<string, string>(WorkflowName, (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        await _sut.StartAsync(workflow, "order-1", TestToken);

        // Assert
        var retry = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == "execute_tool find-order").Events.ShouldHaveSingleItem();
        retry.Name.ShouldBe("agentledger.retry");
        retry.Tags.ShouldContain(tag => tag.Key == "agentledger.attempt" && Equals(tag.Value, 1));
        retry.Tags.ShouldContain(tag => tag.Key == "error.type" && Equals(tag.Value, typeof(TimeoutException).FullName));
    }

    // A run that waits for a person is not an error; its approval step must say that it waits.
    [Fact]
    public async Task StartAsync_GivenAnApprovalStep_ShouldRecordAWaitingStepAndRun()
    {
        // Arrange
        var workflow = new RefundApprovalWorkflow(_counter);
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        await _sut.StartAsync(workflow, 25m, TestToken);

        // Assert
        var spans = _spans.SpansOf(trace.TraceId);
        var approval = spans.Single(span => span.DisplayName == $"step {RefundApprovalWorkflow.ApprovalName}");
        approval.GetTagItem("agentledger.step.kind").ShouldBe("approval");
        approval.GetTagItem("agentledger.step.outcome").ShouldBe("Waiting");
        spans.ShouldAllBe(span => span.Status != ActivityStatusCode.Error);
        spans.Single(span => span.DisplayName == $"invoke_workflow {RefundApprovalWorkflow.WorkflowName}").GetTagItem("agentledger.run.outcome").ShouldBe(nameof(RunStatus.Waiting));
    }

    // The durations are what a dashboard shows first, by workflow, kind of step and outcome.
    [Fact]
    public async Task StartAsync_ShouldRecordTheDurationsOfTheRunAndItsSteps()
    {
        // Arrange
        var meterFactory = _metrics.GetRequiredService<IMeterFactory>();
        using var runDurations = new MetricCollector<double>(meterFactory, AgentLedgerDiagnostics.MeterName, "agentledger.run.duration");
        using var stepDurations = new MetricCollector<double>(meterFactory, AgentLedgerDiagnostics.MeterName, "agentledger.step.duration");
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);

        // Act
        await _sut.StartAsync(workflow, 3, TestToken);

        // Assert
        var run = runDurations.GetMeasurementSnapshot().ShouldHaveSingleItem();
        run.Tags["agentledger.workflow.name"].ShouldBe(CountingWorkflow.WorkflowName);
        run.Tags["agentledger.run.outcome"].ShouldBe(nameof(RunStatus.Completed));
        var steps = stepDurations.GetMeasurementSnapshot();
        steps.Count.ShouldBe(3);
        steps.ShouldAllBe(step => Equals(step.Tags["agentledger.step.kind"], "step") && Equals(step.Tags["agentledger.step.outcome"], "Completed"));
    }

    // A lost lease means two hosts fought over a run; operators must see how often that happens,
    // and the span of the execution must name it.
    [Fact]
    public async Task StartAsync_WhenAnotherHostTakesOverTheLease_ShouldCountAndRecordTheLostLease()
    {
        // Arrange
        using var leasesLost = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.lease.lost");
        var workflow = new DelegateWorkflow<int, int>(WorkflowName, async (context, _, token) =>
            await context.StepAsync("slow-step", async _ =>
            {
                await TakeOverAsync(context.RunId);
                return 1;
            }, token));
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, 1, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        leasesLost.GetMeasurementSnapshot().ShouldHaveSingleItem().Value.ShouldBe(1);
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {WorkflowName}");
        runSpan.GetTagItem("agentledger.run.outcome").ShouldBe("Error");
        runSpan.GetTagItem("error.type").ShouldBe(ErrorCodes.LeaseLost);
    }

    // The heartbeat is the other way a lease is found lost; it must be counted and named as well.
    [Fact]
    public async Task StartAsync_WhenTheHeartbeatFindsTheLeaseTakenOver_ShouldCountAndRecordTheLostLease()
    {
        // Arrange
        using var leasesLost = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.lease.lost");
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>(WorkflowName, async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-the-model", async stepToken =>
            {
                stepEntered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stepToken);
                return 1;
            }, token);
        });
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();
        var start = _sut.StartAsync(workflow, 1, TestToken);
        await stepEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);
        await TakeOverAsync(runId);

        // Act
        _timeProvider.Advance(s_runnerOptions.HeartbeatInterval);
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => start.WaitAsync(TimeSpan.FromSeconds(30), TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        leasesLost.GetMeasurementSnapshot().ShouldHaveSingleItem().Value.ShouldBe(1);
        var spans = _spans.SpansOf(trace.TraceId);
        spans.Single(span => span.DisplayName == $"invoke_workflow {WorkflowName}").GetTagItem("error.type").ShouldBe(ErrorCodes.LeaseLost);
        spans.Single(span => span.DisplayName == "step wait-for-the-model").GetTagItem("agentledger.step.outcome").ShouldBe("Stopped");
    }

    // A database that is down shows first where runs are created. The failed start must be an error in
    // the trace and in the metrics, or a dashboard would show a host that does nothing as healthy.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_WhenTheStoreFailsToCreateTheRun_ShouldRecordAFailedExecution(bool callerChoosesTheId)
    {
        // Arrange
        using var runDurations = new MetricCollector<double>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.duration");
        var journal = new FaultyJournalStore(_journal);
        journal.BeforeNextCreation(() => throw new TimeoutException("The database did not answer."));
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();
        var sut = CreateRunner(journal);

        // Act
        await Should.ThrowAsync<TimeoutException>(() => callerChoosesTheId
            ? sut.StartAsync(workflow, 2, s_chosenRunId, TestToken)
            : sut.StartAsync(workflow, 2, TestToken));

        // Assert
        var runSpan = _spans.SpansOf(trace.TraceId).ShouldHaveSingleItem();
        runSpan.Status.ShouldBe(ActivityStatusCode.Error);
        runSpan.GetTagItem("error.type").ShouldBe(typeof(TimeoutException).FullName);
        runDurations.GetMeasurementSnapshot().ShouldHaveSingleItem().Tags["agentledger.run.outcome"].ShouldBe("Error");
    }

    // A request sent again for a run that ended executes nothing, so it must not count as an
    // execution, or the number of runs would grow with every retry of a client.
    [Fact]
    public async Task StartAsync_GivenARunThatCompleted_ShouldRecordNoExecution()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        await _sut.StartAsync(workflow, 2, s_chosenRunId, TestToken);
        using var runDurations = new MetricCollector<double>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.duration");
        using var trace = _spans.StartTrace();

        // Act
        await _sut.StartAsync(workflow, 2, s_chosenRunId, TestToken);

        // Assert
        _spans.SpansOf(trace.TraceId).ShouldBeEmpty();
        runDurations.GetMeasurementSnapshot().ShouldBeEmpty();
    }

    // A host that loses the race for a new run began a span already. The host that won executes the
    // run and records it; a second execution in the telemetry would look like a run executed twice.
    [Fact]
    public async Task StartAsync_WhenAnotherHostStartsTheRunFirst_ShouldRecordNoExecution()
    {
        // Arrange
        using var runDurations = new MetricCollector<double>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.duration");
        var journal = new FaultyJournalStore(_journal);
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var runOfTheOtherHost = new WorkflowRun { RunId = s_chosenRunId, WorkflowName = workflow.Name, InputJson = "2", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime };
        Task<RunCreation>? created = null;
        journal.BeforeNextCreation(() => created = _journal.CreateRunAsync(runOfTheOtherHost, RequestOf("another-host"), TestToken));
        using var trace = _spans.StartTrace();

        // Act
        await CreateRunner(journal).StartAsync(workflow, 2, s_chosenRunId, TestToken);

        // Assert
        (await created.ShouldNotBeNull()).ShouldBeOfType<RunCreation.Created>();
        workflow.LastRunId.ShouldBe(Guid.Empty);
        _spans.SpansOf(trace.TraceId).ShouldBeEmpty();
        runDurations.GetMeasurementSnapshot().ShouldBeEmpty();
    }

    // When the run of the race was only enqueued, this host executes it: one execution, beside the
    // span that was taken back and not under it.
    [Fact]
    public async Task StartAsync_WhenAnotherHostEnqueuesTheRunFirst_ShouldRecordOneExecution()
    {
        // Arrange
        using var runDurations = new MetricCollector<double>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.duration");
        var journal = new FaultyJournalStore(_journal);
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        Task<Guid>? enqueued = null;
        journal.BeforeNextCreation(() => enqueued = _sut.EnqueueAsync(workflow, 2, s_chosenRunId, TestToken));
        using var trace = _spans.StartTrace();

        // Act
        await CreateRunner(journal).StartAsync(workflow, 2, s_chosenRunId, TestToken);

        // Assert
        (await enqueued.ShouldNotBeNull()).ShouldBe(s_chosenRunId);
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        runSpan.ParentSpanId.ShouldBe(trace.SpanId);
        runSpan.GetTagItem("agentledger.run.outcome").ShouldBe(nameof(RunStatus.Completed));
        runDurations.GetMeasurementSnapshot().ShouldHaveSingleItem();
    }

    #endregion

    #region ResumeAsync

    // A resume can happen hours later on another host, in a trace of its own; it must link to the
    // trace of the first execution and show only the steps it executed, not the replayed ones.
    [Fact]
    public async Task ResumeAsync_AfterAStop_ShouldRecordOnlyTheExecutedStepsAndLinkToTheFirstTrace()
    {
        // Arrange
        using var resumes = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.resumes");
        using var crashPlan = new CrashPlan(crashBeforeStep: 2);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        ActivityTraceId firstTrace;
        using (var trace = _spans.StartTrace())
        {
            firstTrace = trace.TraceId;
            await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 4, crashPlan.HostStopping));
        }

        using var resumeTrace = _spans.StartTrace();

        // Act
        await _sut.ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        var stopped = _spans.SpansOf(firstTrace).Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        stopped.GetTagItem("agentledger.run.outcome").ShouldBe("Stopped");
        stopped.Status.ShouldBe(ActivityStatusCode.Unset);
        var spans = _spans.SpansOf(resumeTrace.TraceId);
        var runSpan = spans.Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        runSpan.GetTagItem("agentledger.run.resumed").ShouldBe(true);
        runSpan.GetTagItem("agentledger.steps.replayed").ShouldBe(2);
        runSpan.Links.ShouldHaveSingleItem().Context.TraceId.ShouldBe(firstTrace);
        spans.Where(span => span.ParentSpanId == runSpan.SpanId).Select(span => span.DisplayName).ShouldBe(["step step-2", "step step-3"]);
        resumes.GetMeasurementSnapshot().ShouldHaveSingleItem().Tags["agentledger.resume.trigger"].ShouldBe("caller");
    }

    // A caller that stops a resume, such as a host that shuts down, is not a lost lease: the caller
    // must get its cancellation back, and the span must say the execution stopped.
    [Fact]
    public async Task ResumeAsync_WhenTheCallerStopsIt_ShouldRecordAStopNotALostLease()
    {
        // Arrange
        using var leasesLost = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.lease.lost");
        using var hostStopping = new CancellationTokenSource();
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflow = new DelegateWorkflow<int, int>(WorkflowName, async (context, _, token) =>
            await context.StepAsync("wait-for-the-model", async stepToken =>
            {
                stepEntered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stepToken);
                return 1;
            }, token));
        _catalog.Add(workflow);
        var runId = await _sut.EnqueueAsync(workflow, 1, TestToken);
        using var trace = _spans.StartTrace();
        var resume = _sut.ResumeAsync(runId, hostStopping.Token);
        await stepEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Act
        await hostStopping.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(() => resume.WaitAsync(TimeSpan.FromSeconds(30), TestToken));
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {WorkflowName}");
        runSpan.GetTagItem("agentledger.run.outcome").ShouldBe("Stopped");
        runSpan.Status.ShouldBe(ActivityStatusCode.Unset);
        leasesLost.GetMeasurementSnapshot().ShouldBeEmpty();
    }

    // A failed step is replayed like a completed one: the workflow gets the same failure without
    // executing the step, so it counts as replayed.
    [Fact]
    public async Task ResumeAsync_GivenACaughtFailedStep_ShouldCountItAsReplayed()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 1);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>(WorkflowName, async (context, _, token) =>
        {
            runId = context.RunId;
            try
            {
                await context.StepAsync<int>("charge", _ => throw new InvalidOperationException("The card was declined."), token);
            }
            catch (StepFailedException)
            {
                // The workflow goes on without the charge.
            }

            return await context.StepAsync("notify", stepToken =>
            {
                crashPlan.CrashIfDue(1, stepToken);
                return Task.FromResult(1);
            }, token);
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 1, crashPlan.HostStopping));
        using var trace = _spans.StartTrace();

        // Act
        await _sut.ResumeAsync(runId, TestToken);

        // Assert
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {WorkflowName}");
        runSpan.GetTagItem("agentledger.steps.replayed").ShouldBe(1);
    }

    // A host can crash before the first step of a run; the next execution recovers the run, so it
    // is a resume, although it replays nothing.
    [Fact]
    public async Task ResumeAsync_AfterAStopBeforeTheFirstStep_ShouldCountAResume()
    {
        // Arrange
        using var resumes = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.resumes");
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 2, crashPlan.HostStopping));
        using var trace = _spans.StartTrace();

        // Act
        await _sut.ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        runSpan.GetTagItem("agentledger.run.resumed").ShouldBe(true);
        runSpan.GetTagItem("agentledger.steps.replayed").ShouldBe(0);
        resumes.GetMeasurementSnapshot().ShouldHaveSingleItem().Value.ShouldBe(1);
    }

    // A lost lease must read the same in the trace however the execution began; on a resumed run
    // the heartbeat finds it and the span must name it, not report a host that stopped.
    [Fact]
    public async Task ResumeAsync_WhenTheHeartbeatFindsTheLeaseTakenOver_ShouldRecordTheLostLease()
    {
        // Arrange
        using var leasesLost = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.lease.lost");
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflow = new DelegateWorkflow<int, int>(WorkflowName, async (context, _, token) =>
            await context.StepAsync("wait-for-the-model", async stepToken =>
            {
                stepEntered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stepToken);
                return 1;
            }, token));
        _catalog.Add(workflow);
        var runId = await _sut.EnqueueAsync(workflow, 1, TestToken);
        using var trace = _spans.StartTrace();
        var resume = _sut.ResumeAsync(runId, TestToken);
        await stepEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);
        await TakeOverAsync(runId);

        // Act
        _timeProvider.Advance(s_runnerOptions.HeartbeatInterval);
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => resume.WaitAsync(TimeSpan.FromSeconds(30), TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {WorkflowName}");
        runSpan.GetTagItem("agentledger.run.outcome").ShouldBe("Error");
        runSpan.GetTagItem("error.type").ShouldBe(ErrorCodes.LeaseLost);
        runSpan.Status.ShouldBe(ActivityStatusCode.Error);
        leasesLost.GetMeasurementSnapshot().ShouldHaveSingleItem().Value.ShouldBe(1);
    }

    #endregion

    #region ResumeClaimedAsync

    // The resumer runs outside any request, so its execution is the root of a trace of its own; it
    // must link to the trace of the first execution and say that the resumer started it.
    [Fact]
    public async Task ResumeClaimedAsync_AfterAStop_ShouldStartARootSpanThatLinksToTheFirstTrace()
    {
        // Arrange
        using var resumes = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.resumes");
        using var crashPlan = new CrashPlan(crashBeforeStep: 1);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        ActivityTraceId firstTrace;
        using (var trace = _spans.StartTrace())
        {
            firstTrace = trace.TraceId;
            await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 2, crashPlan.HostStopping));
        }

        var lease = (await _journal.TryClaimRunAsync(workflow.LastRunId, RequestOf("this-host"), TestToken)).ShouldNotBeNull();

        // Act
        await _sut.ResumeClaimedAsync(lease, TestToken);

        // Assert
        var runSpan = _spans.SpansOfRun(workflow.LastRunId).Single(span => span.ParentSpanId == default);
        runSpan.TraceId.ShouldNotBe(firstTrace);
        runSpan.Links.ShouldHaveSingleItem().Context.TraceId.ShouldBe(firstTrace);
        resumes.GetMeasurementSnapshot().ShouldHaveSingleItem().Tags["agentledger.resume.trigger"].ShouldBe("resumer");
    }

    // A claim that was over before it was used is a lost lease like any other, so operators see it,
    // but no run was executed, so there is no execution to trace.
    [Fact]
    public async Task ResumeClaimedAsync_GivenAnExpiredLease_ShouldCountALostLeaseWithoutASpan()
    {
        // Arrange
        using var leasesLost = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.lease.lost");
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var runId = await _sut.EnqueueAsync(workflow, 2, TestToken);
        var lease = (await _sut.ClaimRunsAsync(maxCount: 1, TestToken)).ShouldHaveSingleItem();
        _storeClock.Advance(s_leaseDuration);

        // Act
        await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeClaimedAsync(lease, TestToken));

        // Assert
        leasesLost.GetMeasurementSnapshot().ShouldHaveSingleItem().Value.ShouldBe(1);
        _spans.SpansOfRun(runId).ShouldBeEmpty();
    }

    #endregion

    #region AddRetryEvent

    // A host that records no spans of AgentLedger still has spans of its own, such as the span of a
    // request; a retry of a step must not end up as an event on one of them.
    [Fact]
    public void AddRetryEvent_GivenASpanOfAnotherSource_ShouldLeaveItAlone()
    {
        // Arrange
        using var source = new ActivitySource("AgentLedger.Tests.Host");
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => candidate == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var hostSpan = source.StartActivity("GET /refunds").ShouldNotBeNull();

        // Act
        RunTelemetry.AddRetryEvent(1, new TimeoutException(), TimeSpan.Zero);

        // Assert
        hostSpan.Events.ShouldBeEmpty();
    }

    #endregion

    #region EnqueueAsync

    // A run executed in the trace that created it is already part of that trace; a link to its own
    // trace would only point back at itself.
    [Fact]
    public async Task EnqueueAsync_ThenResumeAsyncInTheSameTrace_ShouldNotLinkToItsOwnTrace()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();
        var runId = await _sut.EnqueueAsync(workflow, 2, TestToken);

        // Act
        await _sut.ResumeAsync(runId, TestToken);

        // Assert
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        runSpan.ParentSpanId.ShouldBe(trace.SpanId);
        runSpan.Links.ShouldBeEmpty();
    }

    // The first execution of an enqueued run is not a resume, or every enqueued run would look like
    // a recovery and hide the runs that were really recovered.
    [Fact]
    public async Task EnqueueAsync_WhenTheRunFirstExecutes_ShouldNotCountAResume()
    {
        // Arrange
        using var resumes = new MetricCollector<long>(_metrics.GetRequiredService<IMeterFactory>(), AgentLedgerDiagnostics.MeterName, "agentledger.run.resumes");
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var runId = await _sut.EnqueueAsync(workflow, 2, TestToken);
        using var trace = _spans.StartTrace();

        // Act
        await _sut.ResumeAsync(runId, TestToken);

        // Assert
        var runSpan = _spans.SpansOf(trace.TraceId).Single(span => span.DisplayName == $"invoke_workflow {CountingWorkflow.WorkflowName}");
        runSpan.GetTagItem("agentledger.run.resumed").ShouldBe(false);
        resumes.GetMeasurementSnapshot().ShouldBeEmpty();
    }

    // An enqueued run executes later on whichever host claims it; it must store the trace of the
    // request that enqueued it, so that execution links back to the request.
    [Fact]
    public async Task EnqueueAsync_ShouldStoreTheTraceOfTheCaller()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        using var trace = _spans.StartTrace();

        // Act
        var runId = await _sut.EnqueueAsync(workflow, 2, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().TraceParent.ShouldBe(trace.Id);
    }

    #endregion

    public void Dispose()
    {
        _spans.Dispose();
        _metrics.Dispose();
    }

    private WorkflowRunner CreateRunner(IJournalStore journal)
    {
        return new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance, s_runnerOptions, _metrics.GetRequiredService<IMeterFactory>());
    }

    private static LeaseRequest RequestOf(string owner)
    {
        return new LeaseRequest { Owner = owner, Duration = s_leaseDuration };
    }

    // Another host takes the run over: by the clock of the store the lease of this runner expired,
    // while the clock of this runner did not move.
    private async Task TakeOverAsync(Guid runId)
    {
        _storeClock.Advance(TimeSpan.FromMinutes(5));
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldNotBeNull();
    }
}
