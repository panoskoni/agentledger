using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Diagnostics;
using AgentLedger.Core.Helpers;
using AgentLedger.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentLedger.Core.Services;

/// <summary>
/// Starts and resumes workflow runs on top of the journal.
/// </summary>
/// <remarks>
/// The runner executes a run only under a lease on it, renews the lease while the run executes and
/// releases it at the end, so two hosts that share a store never execute one run at the same time.
/// </remarks>
public class WorkflowRunner : IWorkflowRunner
{
    private static readonly MethodInfo s_resumeTypedMethod =
        typeof(WorkflowRunner).GetMethod(nameof(ResumeTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly IJournalStore _journal;
    private readonly IWorkflowCatalog _catalog;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly WorkflowRunnerOptions _options;
    private readonly RunTelemetry _telemetry;

    // The runs this runner executes right now. The lease keeps other hosts away; this keeps two
    // callers in this process apart before either of them holds the lease.
    private readonly ConcurrentDictionary<Guid, byte> _activeRuns = new();

    /// <param name="journal">The store of the runs.</param>
    /// <param name="catalog">Finds the workflow of a stored run.</param>
    /// <param name="timeProvider">The clock of the steps and the leases.</param>
    /// <param name="logger">Optional: a host that registers no logging gets a runner that logs nothing.</param>
    /// <param name="options">Optional: the lease settings; <c>null</c> for the defaults.</param>
    /// <param name="meterFactory">Optional: the meter factory of the host, which owns the meter of the metrics; <c>null</c> for a meter of the process.</param>
    public WorkflowRunner(
        IJournalStore journal,
        IWorkflowCatalog catalog,
        TimeProvider timeProvider,
        ILogger<WorkflowRunner>? logger = null,
        WorkflowRunnerOptions? options = null,
        IMeterFactory? meterFactory = null)
    {
        _journal = journal;
        _catalog = catalog;
        _timeProvider = timeProvider;
        _logger = logger ?? NullLogger<WorkflowRunner>.Instance;
        _options = options ?? new WorkflowRunnerOptions();
        _telemetry = new RunTelemetry(meterFactory);

        // At most half the lease, so after one renewal that fails, the next one comes no later than
        // about when the lease expires; the default of a third leaves a margin before it.
        if (_options.HeartbeatInterval <= TimeSpan.Zero || _options.HeartbeatInterval > _options.LeaseDuration / 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"The heartbeat interval must be positive and at most half the lease duration of {_options.LeaseDuration}, but it is {_options.HeartbeatInterval}.");
        }

        Owner = _options.Owner ?? $"{Environment.MachineName}/{Guid.CreateVersion7(timeProvider.GetUtcNow()):N}";
    }

    /// <summary>
    /// The name this runner claims runs under.
    /// </summary>
    internal string Owner { get; }

    /// <summary>
    /// The lease this runner asks the store for.
    /// </summary>
    internal LeaseRequest LeaseRequest => new() { Owner = Owner, Duration = _options.LeaseDuration };

    public async Task<Guid> EnqueueAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflow.Name);
        await EnsureRegisteredAsync(workflow, cancellationToken);

        // Stored without a lease, so the first resumer that looks claims it.
        var run = CreateRun(workflow, input);
        if (await _journal.CreateRunAsync(run, lease: null, cancellationToken) is not RunCreation.Created)
        {
            throw RunExistsException(run);
        }

        _logger.LogInformation("Enqueued run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);

        return run.RunId;
    }

    public async Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflow.Name);
        await EnsureRegisteredAsync(workflow, cancellationToken);

        var created = CreateRun(workflow, input);

        // The span of the first execution starts before the run is stored, so the run stores it as
        // the trace every later execution links to.
        using var activity = RunTelemetry.StartRun(created, resumed: false);
        var run = created with { TraceParent = RunTelemetry.CurrentTraceParent() };

        // Claimed before the run is stored, and stored with the lease of this runner, so no caller
        // and no resumer can take the run before this one executes it.
        ClaimLocally(run.RunId);
        try
        {
            await TrackExecutionAsync(activity, run.WorkflowName, async () =>
            {
                var lease = await _journal.CreateRunAsync(run, LeaseRequest, cancellationToken) switch
                {
                    RunCreation.Created { Lease: { } granted } => granted,
                    RunCreation.Created => throw new InvalidOperationException($"The journal store created run {run.RunId} without the lease it was asked for."),
                    _ => throw RunExistsException(run)
                };
                _logger.LogInformation("Started run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);

                return await RunUnderLeaseAsync(
                    lease,
                    token => ExecuteAsync(workflow, run, input, recordedSteps: [], lease.FencingToken, activity, token),
                    cancellationToken);
            });
        }
        finally
        {
            ReleaseLocally(run.RunId);
        }

        return run.RunId;
    }

    public async Task<WorkflowRun> ResumeAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        // Claimed before the run is read, so a run that another caller finished meanwhile is read in
        // its final state and returned as it is.
        ClaimLocally(runId);
        try
        {
            var run = await _journal.GetRunAsync(runId, cancellationToken)
                ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");

            // A finished run and a run that waits for a decision before its deadline have nothing
            // to execute; a run whose approval expired is ended under a lease.
            if (run.Status is not RunStatus.Running && !IsExpired(run))
            {
                return run;
            }

            var lease = await _journal.TryClaimRunAsync(runId, LeaseRequest, cancellationToken)
                ?? throw new AgentLedgerException(
                    ErrorCodes.RunAlreadyActive,
                    $"Run {runId} is executing under the lease of another host; it can be resumed once that lease ends.");

            return await ResumeUnderLeaseAsync(lease, RunTelemetry.TriggerCaller, cancellationToken);
        }
        finally
        {
            ReleaseLocally(runId);
        }
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return _journal.GetRunAsync(runId, cancellationToken);
    }

    public async Task<WorkflowRun> DecideAsync(Guid runId, string stepName, ApprovalDecision decision, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.DecidedBy);

        ClaimLocally(runId);
        try
        {
            var run = await _journal.GetRunAsync(runId, cancellationToken)
                ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");
            EnsureWaiting(run);

            // The decision is written under a lease, so it can never meet a resumer that expires
            // the run at the same moment.
            var lease = await _journal.TryClaimRunAsync(runId, LeaseRequest, cancellationToken)
                ?? throw new AgentLedgerException(
                    ErrorCodes.RunAlreadyActive,
                    $"Run {runId} is held by another caller or host; the decision can be sent again once it is free.");

            return await RunUnderLeaseAsync(lease, token => RecordDecisionAsync(lease, stepName, decision, token), cancellationToken);
        }
        finally
        {
            ReleaseLocally(runId);
        }
    }

    public async Task<WorkflowRun> SettleOutcomeAsync<TOutput>(Guid runId, string stepName, OutcomeSettlement<TOutput> settlement, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        ArgumentNullException.ThrowIfNull(settlement);
        ArgumentException.ThrowIfNullOrWhiteSpace(settlement.SettledBy);

        ClaimLocally(runId);
        try
        {
            var run = await _journal.GetRunAsync(runId, cancellationToken)
                ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");
            EnsureOutcomeUnknown(run);

            var lease = await _journal.TryClaimRunAsync(runId, LeaseRequest, cancellationToken)
                ?? throw new AgentLedgerException(
                    ErrorCodes.RunAlreadyActive,
                    $"Run {runId} is held by another caller or host; the settlement can be sent again once it is free.");

            return await RunUnderLeaseAsync(lease, token => RecordSettlementAsync(lease, stepName, settlement, token), cancellationToken);
        }
        finally
        {
            ReleaseLocally(runId);
        }
    }

    /// <summary>
    /// Resumes a run that a resumer claimed already.
    /// </summary>
    internal async Task<WorkflowRun?> ResumeClaimedAsync(RunLease lease, CancellationToken cancellationToken)
    {
        if (!_activeRuns.TryAdd(lease.RunId, 0))
        {
            // A caller of this runner is executing the run already, although its lease expired;
            // the claim is given back, so the run is not blocked until this lease expires too.
            await ReleaseLeaseAsync(lease);
            return null;
        }

        try
        {
            return await ResumeUnderLeaseAsync(lease, RunTelemetry.TriggerResumer, cancellationToken);
        }
        finally
        {
            ReleaseLocally(lease.RunId);
        }
    }

    // A run is resumed by the class the catalog finds under its name, so a workflow that the catalog
    // does not know, or knows as another class, is not started: its run could never be resumed, or
    // would be resumed by other code with an input of another type.
    private async Task EnsureRegisteredAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, CancellationToken cancellationToken)
    {
        var registeredType = await _catalog.FindWorkflowTypeAsync(workflow.Name, cancellationToken);
        if (registeredType != workflow.GetType())
        {
            throw new AgentLedgerException(
                ErrorCodes.WorkflowNotRegistered,
                registeredType is null
                    ? $"No workflow is registered under the name '{workflow.Name}', so a run of {workflow.GetType().Name} could not be resumed; register it before starting runs."
                    : $"The name '{workflow.Name}' is registered for {registeredType.Name}, not {workflow.GetType().Name}, so a run of it would be resumed by another class.");
        }
    }

    private WorkflowRun CreateRun<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input)
    {
        var now = _timeProvider.GetUtcNow();

        return new WorkflowRun
        {
            RunId = Guid.CreateVersion7(now),
            WorkflowName = workflow.Name,
            InputJson = JournalSerializer.Serialize(input),
            Status = RunStatus.Running,
            CreatedAt = now,
            UpdatedAt = now,

            // The span that creates the run: the request that enqueued it, or the first execution
            // of a run that starts inline.
            TraceParent = RunTelemetry.CurrentTraceParent()
        };
    }

    // The runner makes the id of every run itself, so an existing run means a clash of two new ids;
    // executing it would mix two runs in one journal.
    private static InvalidOperationException RunExistsException(WorkflowRun run)
    {
        return new InvalidOperationException($"A run with the id {run.RunId} exists already, so the new run was not stored.");
    }

    private static void EnsureOutcomeUnknown(WorkflowRun run)
    {
        if (run.Status is not RunStatus.OutcomeUnknown)
        {
            throw new AgentLedgerException(
                ErrorCodes.OutcomeNotUnknown,
                $"Run {run.RunId} is {run.Status}, so it has no unknown outcome to settle.");
        }
    }

    private static void EnsureWaiting(WorkflowRun run)
    {
        if (run.Status is not RunStatus.Waiting)
        {
            throw new AgentLedgerException(
                ErrorCodes.RunNotWaiting,
                $"Run {run.RunId} is {run.Status}, so it does not wait for a decision.");
        }
    }

    private bool IsExpired(WorkflowRun run)
    {
        return run.Status is RunStatus.Waiting && run.WaitUntil <= _timeProvider.GetUtcNow();
    }

    private async Task<WorkflowRun> RecordDecisionAsync(RunLease lease, string stepName, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        // Read again under the lease, because another caller may have decided meanwhile.
        var run = (await _journal.GetRunAsync(lease.RunId, cancellationToken))!;
        EnsureWaiting(run);

        var steps = await _journal.GetStepsAsync(run.RunId, cancellationToken);
        var waiting = steps.FirstOrDefault(step => step.Status is StepStatus.Waiting && string.Equals(step.Name, stepName, StringComparison.Ordinal))
            ?? throw new AgentLedgerException(
                ErrorCodes.ApprovalNotWaiting,
                $"No step of run {run.RunId} waits for an approval under the name '{stepName}'; it may have its decision already.");

        if (IsExpired(run) || waiting.WaitUntil <= _timeProvider.GetUtcNow())
        {
            await ExpireAsync(run, lease.FencingToken);
            throw new AgentLedgerException(
                ErrorCodes.ApprovalExpired,
                $"The approval '{stepName}' of run {run.RunId} expired at {waiting.WaitUntil:O}, so the decision was not recorded and the run ended as expired.");
        }

        var now = _timeProvider.GetUtcNow();

        // The run is set running before the step gets its decision. A store that fails between the
        // two writes leaves a running run whose step still waits, so the next resume stores it as
        // waiting again and the decision can be sent again; the other order would leave a waiting
        // run whose step has its decision, which no call could move on before its deadline.
        var running = run with { Status = RunStatus.Running, WaitUntil = null, UpdatedAt = now };
        await JournalWriter.WriteAsync(() => _journal.UpdateRunAsync(running, lease.FencingToken, CancellationToken.None), $"the state of run {run.RunId}");

        // Serialized as the base type, so the stored JSON says which decision it is.
        var decided = waiting with { Status = StepStatus.Completed, ResultJson = JournalSerializer.Serialize<ApprovalDecision>(decision), CompletedAt = now };
        await JournalWriter.WriteAsync(() => _journal.CompleteStepAsync(decided, lease.FencingToken, CancellationToken.None), $"the decision on step '{stepName}' of run {run.RunId}");
        _logger.LogInformation("{DecidedBy} decided {Decision} on step {StepName} of run {RunId}; the run goes on with its next resume.", decision.DecidedBy, decision.GetType().Name, stepName, run.RunId);

        return running;
    }

    private async Task<WorkflowRun> RecordSettlementAsync<TOutput>(RunLease lease, string stepName, OutcomeSettlement<TOutput> settlement, CancellationToken cancellationToken)
    {
        // Read again under the lease, because another caller may have settled the run meanwhile.
        var run = (await _journal.GetRunAsync(lease.RunId, cancellationToken))!;
        EnsureOutcomeUnknown(run);

        var steps = await _journal.GetStepsAsync(run.RunId, cancellationToken);
        var unknown = steps.FirstOrDefault(step => step.Status is StepStatus.OutcomeUnknown && string.Equals(step.Name, stepName, StringComparison.Ordinal))
            ?? throw new AgentLedgerException(
                ErrorCodes.OutcomeNotUnknown,
                $"Step '{stepName}' of run {run.RunId} has no unknown outcome to settle.");

        // An output of another type would fail on every resume, or read back as default values,
        // and the step could not be settled again; it is refused before anything is written.
        if (settlement is OutcomeSettlement<TOutput>.TookEffect
            && unknown.OutputType is { } outputType
            && !string.Equals(outputType, JournalSerializer.TypeName<TOutput>(), StringComparison.Ordinal))
        {
            throw new AgentLedgerException(
                ErrorCodes.SettlementOutputMismatch,
                $"Step '{stepName}' of run {run.RunId} returns {outputType}, but the settlement gives {JournalSerializer.TypeName<TOutput>()}; settle it with the output type of the tool.");
        }

        var now = _timeProvider.GetUtcNow();
        var settled = settlement switch
        {
            OutcomeSettlement<TOutput>.TookEffect tookEffect =>
                unknown with { Status = StepStatus.Completed, ResultJson = JournalSerializer.Serialize(tookEffect.Output), Error = null, CompletedAt = now },
            OutcomeSettlement<TOutput>.DidNotTakeEffect didNotTakeEffect =>
                unknown with
                {
                    Status = StepStatus.Failed,
                    Error = new RecordedError("AgentLedger.OutcomeSettled", $"{settlement.SettledBy} settled that the call did not take effect: {didNotTakeEffect.Reason}"),
                    CompletedAt = now
                },
            _ => throw new ArgumentException($"{settlement.GetType().Name} is not a settlement AgentLedger knows.", nameof(settlement))
        };

        // The run is set running first, as for a decision: a store that fails between the two
        // writes leaves a step whose outcome is still unknown, so the next resume stops the run
        // with the unknown outcome again and the settlement can be sent again.
        var running = run with { Status = RunStatus.Running, Error = null, UpdatedAt = now };
        await JournalWriter.WriteAsync(() => _journal.UpdateRunAsync(running, lease.FencingToken, CancellationToken.None), $"the state of run {run.RunId}");
        await JournalWriter.WriteAsync(() => _journal.CompleteStepAsync(settled, lease.FencingToken, CancellationToken.None), $"the settlement of step '{stepName}' of run {run.RunId}");
        _logger.LogInformation("{SettledBy} settled step {StepName} of run {RunId} as {Settlement}; the run goes on with its next resume.", settlement.SettledBy, stepName, run.RunId, settlement.GetType().Name);

        return running;
    }

    // Ends a run whose approval passed its deadline without a decision. The waiting step is marked
    // expired first, so a store that fails between the two writes leaves a run that the next
    // resume expires again.
    private async Task<WorkflowRun> ExpireAsync(WorkflowRun run, long fencingToken)
    {
        var now = _timeProvider.GetUtcNow();
        var steps = await _journal.GetStepsAsync(run.RunId, CancellationToken.None);
        var approval = steps.LastOrDefault(step => step.Status is StepStatus.Waiting or StepStatus.Expired);

        if (approval is { Status: StepStatus.Waiting })
        {
            var expiredStep = approval with { Status = StepStatus.Expired, CompletedAt = now };
            await JournalWriter.WriteAsync(() => _journal.CompleteStepAsync(expiredStep, fencingToken, CancellationToken.None), $"the expiry of step '{approval.Name}' of run {run.RunId}");
        }

        var approvalName = approval?.Name ?? "unknown";
        var expired = run with
        {
            Status = RunStatus.Expired,
            Error = new RecordedError("AgentLedger.ApprovalExpired", $"The approval '{approvalName}' expired at {run.WaitUntil:O} without a decision."),
            UpdatedAt = now
        };
        await JournalWriter.WriteAsync(() => _journal.UpdateRunAsync(expired, fencingToken, CancellationToken.None), $"the expiry of run {run.RunId}");
        _logger.LogWarning("Run {RunId} of workflow {WorkflowName} expired, because the approval {StepName} got no decision before {WaitUntil}.", run.RunId, run.WorkflowName, approvalName, run.WaitUntil);

        return expired;
    }

    private void ClaimLocally(Guid runId)
    {
        if (!_activeRuns.TryAdd(runId, 0))
        {
            throw new AgentLedgerException(
                ErrorCodes.RunAlreadyActive,
                $"Run {runId} is executing in this runner already; a run is executed by one caller at a time.");
        }
    }

    private void ReleaseLocally(Guid runId)
    {
        _activeRuns.TryRemove(runId, out _);
    }

    // The trigger says who resumes the run, a caller or the resumer, for the metrics.
    private Task<WorkflowRun> ResumeUnderLeaseAsync(RunLease lease, string trigger, CancellationToken cancellationToken)
    {
        return RunUnderLeaseAsync(lease, token => ExecuteStoredRunAsync(lease, trigger, token, hostStopping: cancellationToken), cancellationToken);
    }

    // The work token stops on a host that stops and on a lost lease; the token of the host tells the
    // two apart, so a lost lease is recorded as one on the span of the execution.
    private async Task<WorkflowRun> ExecuteStoredRunAsync(RunLease lease, string trigger, CancellationToken cancellationToken, CancellationToken hostStopping)
    {
        // Read again under the lease, because another host may have finished the run between the
        // first read and the claim.
        var stored = await _journal.GetRunAsync(lease.RunId, cancellationToken)
            ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {lease.RunId}.");

        // A run that another host finished meanwhile, or that waits before its deadline, has nothing
        // to execute, so it gets no span either.
        if (stored.Status is not RunStatus.Running && !IsExpired(stored))
        {
            return stored;
        }

        // An enqueued run is stored with fencing token 0 and a started run with 1, and every claim
        // raises the token, so a token above 1 means the run was claimed before: a resume, after a
        // crash, a decision, a settlement or for an expiry. The first execution of an enqueued run
        // is not one, unless an earlier claim was given back without executing anything, such as
        // one of a resumer that stopped; for telemetry that is close enough.
        var resumed = lease.FencingToken > 1;
        using var activity = RunTelemetry.StartRun(stored, resumed);
        if (resumed)
        {
            _telemetry.CountResume(stored.WorkflowName, trigger);
        }

        return await TrackExecutionAsync(activity, stored.WorkflowName, async () =>
        {
            try
            {
                return await ExecuteStoredRunAsync(stored, lease, resumed, activity, cancellationToken);
            }
            catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested && !hostStopping.IsCancellationRequested)
            {
                throw LeaseLostException(lease, exception);
            }
        });
    }

    private async Task<WorkflowRun> ExecuteStoredRunAsync(WorkflowRun stored, RunLease lease, bool resumed, Activity? activity, CancellationToken cancellationToken)
    {
        var run = stored;
        if (IsExpired(run))
        {
            var steps = await _journal.GetStepsAsync(run.RunId, cancellationToken);
            if (steps.Any(step => step.Status is StepStatus.Waiting or StepStatus.Expired))
            {
                return await ExpireAsync(run, lease.FencingToken);
            }

            // The deadline passed, but no step waits: the approval has its decision, and only the
            // state of the run was not stored. The run goes on with the decision instead of
            // expiring under an approval that was decided in time.
            run = run with { Status = RunStatus.Running, WaitUntil = null, UpdatedAt = _timeProvider.GetUtcNow() };
            var decidedRun = run;
            await JournalWriter.WriteAsync(() => _journal.UpdateRunAsync(decidedRun, lease.FencingToken, CancellationToken.None), $"the state of run {run.RunId}");
        }

        if (run.Status is not RunStatus.Running)
        {
            return run;
        }

        // Disposed when the execution ends, together with the services the workflow was created with.
        await using var workflowScope = await _catalog.CreateWorkflowScopeAsync(run.WorkflowName, cancellationToken)
            ?? throw new AgentLedgerException(
                ErrorCodes.WorkflowNotRegistered,
                $"No workflow is registered under the name '{run.WorkflowName}', so run {run.RunId} cannot be resumed.");
        var workflow = workflowScope.Workflow;

        var recordedSteps = await _journal.GetStepsAsync(run.RunId, cancellationToken);
        if (resumed)
        {
            _logger.LogInformation("Resuming run {RunId} of workflow {WorkflowName} after {StepCount} recorded steps.", run.RunId, run.WorkflowName, recordedSteps.Count);
        }
        else
        {
            _logger.LogInformation("Executing enqueued run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);
        }

        // The input and output types of the workflow are known only at run time here, so the typed
        // execution is entered through reflection, once per resume.
        var workflowInterface = WorkflowTypes.GetWorkflowInterface(workflow.GetType());
        var resume = s_resumeTypedMethod.MakeGenericMethod(workflowInterface.GetGenericArguments());

        return await (Task<WorkflowRun>)resume.Invoke(this, [workflow, run, recordedSteps, lease.FencingToken, activity, cancellationToken])!;
    }

    private AgentLedgerException LeaseLostException(RunLease lease, Exception innerException)
    {
        return new AgentLedgerException(
            ErrorCodes.LeaseLost,
            $"The lease of {Owner} on run {lease.RunId} was lost: another host took it over, or it could not be renewed before it expired. The run goes on under the next host that claims it.",
            innerException);
    }

    // Records how an execution of a run ended, also when it ended with an exception.
    private async Task<WorkflowRun> TrackExecutionAsync(Activity? activity, string workflowName, Func<Task<WorkflowRun>> execution)
    {
        var startedAt = _timeProvider.GetTimestamp();
        try
        {
            var run = await execution();
            _telemetry.EndRun(activity, workflowName, run, _timeProvider.GetElapsedTime(startedAt));

            return run;
        }
        catch (Exception exception)
        {
            _telemetry.EndRun(activity, workflowName, exception, _timeProvider.GetElapsedTime(startedAt));
            throw;
        }
    }

    // Runs the work on a run while a heartbeat renews the lease, and releases the lease at the end.
    // A lease that another host took over stops the work, because every write would be refused.
    private async Task<T> RunUnderLeaseAsync<T>(RunLease lease, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        using var leaseLost = new CancellationTokenSource();
        using var heartbeatStop = new CancellationTokenSource();
        using var workCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, leaseLost.Token);
        var heartbeat = KeepLeaseAsync(lease, leaseLost, heartbeatStop.Token);

        try
        {
            return await work(workCancellation.Token);
        }
        catch (AgentLedgerException exception) when (exception.ErrorCode == ErrorCodes.LeaseLost)
        {
            // A write under an old fencing token: another host took the run over.
            _telemetry.CountLeaseLost();
            throw;
        }
        catch (OperationCanceledException exception) when (leaseLost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            _telemetry.CountLeaseLost();
            throw LeaseLostException(lease, exception);
        }
        finally
        {
            // The heartbeat never replaces the outcome of the work, and the lease is released
            // whatever the heartbeat did.
            await CancelQuietlyAsync(heartbeatStop, lease);
            await heartbeat.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await ReleaseLeaseAsync(lease);
        }
    }

    private async Task KeepLeaseAsync(RunLease lease, CancellationTokenSource leaseLost, CancellationToken stop)
    {
        var current = lease;

        // By the clock of this host: the expiry in the lease is a time of the store.
        var expiresAt = _timeProvider.GetUtcNow() + _options.LeaseDuration;

        try
        {
            while (true)
            {
                await Task.Delay(_options.HeartbeatInterval, _timeProvider, stop);

                RunLease? renewed;
                try
                {
                    var renewedFrom = _timeProvider.GetUtcNow();
                    renewed = await _journal.RenewLeaseAsync(current, _options.LeaseDuration, stop);
                    expiresAt = renewedFrom + _options.LeaseDuration;
                }
                catch (Exception exception) when (!stop.IsCancellationRequested)
                {
                    // A store that fails for a moment, also with a timeout that reads as a
                    // cancellation, is tried again at the next heartbeat; the lease counts as lost
                    // only once it expired without a renewal.
                    _logger.LogWarning(exception, "The lease of {Owner} on run {RunId} could not be renewed; it expires at {ExpiresAt}.", Owner, lease.RunId, expiresAt);
                    renewed = _timeProvider.GetUtcNow() < expiresAt ? current : null;
                }

                if (renewed is null)
                {
                    _logger.LogWarning("The lease of {Owner} on run {RunId} was lost; this runner stops executing the run.", Owner, lease.RunId);
                    await CancelQuietlyAsync(leaseLost, lease);
                    return;
                }

                current = renewed;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The work ended, so the lease needs no more renewals.
        }
        catch (Exception exception) when (!stop.IsCancellationRequested)
        {
            // A heartbeat that stops renewing would let the lease expire under work that goes on,
            // so the work stops as if the lease were lost. Once the work ended, nothing is left to
            // stop.
            _logger.LogError(exception, "The heartbeat of {Owner} on run {RunId} failed; this runner stops executing the run.", Owner, lease.RunId);
            await CancelQuietlyAsync(leaseLost, lease);
        }
    }

    // The work and the store register callbacks on these tokens, and one that throws must neither
    // end the heartbeat nor skip the release of the lease.
    private async Task CancelQuietlyAsync(CancellationTokenSource source, RunLease lease)
    {
        try
        {
            await source.CancelAsync();
        }
        catch (AggregateException exception)
        {
            _logger.LogWarning(exception, "A cancellation callback of run {RunId} failed while {Owner} stopped working on it.", lease.RunId, Owner);
        }
    }

    // Best effort: a lease that cannot be released expires on its own.
    private async Task ReleaseLeaseAsync(RunLease lease)
    {
        try
        {
            await _journal.ReleaseLeaseAsync(lease, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The lease of {Owner} on run {RunId} could not be released; it expires at {ExpiresAt}.", Owner, lease.RunId, lease.ExpiresAt);
        }
    }

    // Async, so an input that cannot be read fails the returned task instead of throwing inside the
    // reflection call, which would wrap the exception in a TargetInvocationException.
    private async Task<WorkflowRun> ResumeTypedAsync<TInput, TOutput>(object workflow, WorkflowRun run, IReadOnlyList<StepRecord> recordedSteps, long fencingToken, Activity? activity, CancellationToken cancellationToken)
    {
        var input = JournalSerializer.Deserialize<TInput>(run.InputJson, $"the input of run {run.RunId}");

        return await ExecuteAsync((IWorkflow<TInput, TOutput>)workflow, run, input, recordedSteps, fencingToken, activity, cancellationToken);
    }

    // Executes the workflow and returns the run as its outcome was stored; the span of the execution
    // gets the count of the steps that were replayed.
    private async Task<WorkflowRun> ExecuteAsync<TInput, TOutput>(
        IWorkflow<TInput, TOutput> workflow,
        WorkflowRun run,
        TInput input,
        IReadOnlyList<StepRecord> recordedSteps,
        long fencingToken,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        // Every log line of the execution names the run, so the logs of a run that moved between
        // hosts can be put together.
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["RunId"] = run.RunId, ["WorkflowName"] = run.WorkflowName });
        var context = new WorkflowContext(run.RunId, run.WorkflowName, recordedSteps, _journal, _timeProvider, _logger, _telemetry, fencingToken, cancellationToken);
        WorkflowRun finished;
        Exception? failure = null;

        try
        {
            var output = await workflow.RunAsync(context, input, cancellationToken);
            context.ThrowIfAnOutcomeIsUnknown();
            context.ThrowIfSuspended();
            context.ThrowIfStopped();

            // A workflow can also look at its token between two steps and return early. Nobody can
            // tell that from a workflow that finished in the same moment, so neither is stored as
            // completed: the next resume replays the steps and stores the outcome then.
            cancellationToken.ThrowIfCancellationRequested();
            context.EnsureEveryRecordedStepWasReplayed();

            finished = run with { Status = RunStatus.Completed, OutputJson = JournalSerializer.Serialize(output), WaitUntil = null, UpdatedAt = _timeProvider.GetUtcNow() };
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested && exception is not AgentLedgerException)
        {
            // The host is stopping, or another host took over the lease. Nothing is marked failed
            // while it stops, because an error during a shutdown is often caused by the shutdown
            // itself; the run stays running, and the next resume continues after its last recorded
            // step and decides.
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} stopped before it finished; it resumes after its last recorded step.", run.RunId, run.WorkflowName);
            if (exception is OperationCanceledException)
            {
                throw;
            }

            throw new OperationCanceledException($"The host stopped while run {run.RunId} ran; the run resumes after its last recorded step.", exception, cancellationToken);
        }
        catch (Exception exception) when (exception is not AgentLedgerException && context.UnknownOutcome is { } unknownOutcome)
        {
            // A call that is not safe to retry ended without an answer, and no check could settle
            // it. The run stops instead of calling the tool again; a person settles the outcome.
            // The context remembers the outcome, so a workflow that caught the exception, wrapped
            // it or threw another one still ends here.
            finished = run with { Status = RunStatus.OutcomeUnknown, Error = unknownOutcome.Error, UpdatedAt = _timeProvider.GetUtcNow() };
            failure = unknownOutcome;
        }
        catch (Exception exception) when (exception is not AgentLedgerException && context.Suspension is { } suspension)
        {
            // A step waits for a person. The run is stored as waiting until the deadline and gives
            // up its lease, so it holds no host while the person decides. The context remembers
            // the suspension, so a workflow that caught the exception still ends here.
            finished = run with { Status = RunStatus.Waiting, WaitUntil = suspension.WaitUntil, UpdatedAt = _timeProvider.GetUtcNow() };
            failure = suspension;
        }
        catch (Exception exception) when (exception is not AgentLedgerException && context.Stop is { } stop)
        {
            // The workflow wrapped what cut it off, or threw something else because of it. That is
            // no failure of the workflow, so the run stays running, as it does when the exception
            // passes through.
            _logger.LogWarning(exception, "Run {RunId} of workflow {WorkflowName} was cut off and stays running; its workflow answered with another exception.", run.RunId, run.WorkflowName);
            ExceptionDispatchInfo.Throw(stop);
            throw;
        }
        catch (Exception exception) when (exception is not AgentLedgerException)
        {
            // Only the code of the workflow gets here: a step that failed or the workflow itself.
            // A failed workflow is a normal outcome, so it is recorded on the run and not thrown.
            // A journal mismatch, a conflict with another writer, a lost lease and a store that
            // fails are AgentLedgerExceptions instead: they pass on and the run stays running, so
            // it can be resumed once the cause is fixed.
            var error = exception is StepFailedException stepFailure ? stepFailure.Error : RecordedError.From(exception);
            finished = run with { Status = RunStatus.Failed, Error = error, UpdatedAt = _timeProvider.GetUtcNow() };
            failure = exception;
        }
        finally
        {
            RunTelemetry.SetReplayedSteps(activity, context.ReplayedSteps);
        }

        // CancellationToken.None, because the outcome must be stored even when the host is stopping.
        await JournalWriter.WriteAsync(() => _journal.UpdateRunAsync(finished, fencingToken, CancellationToken.None), $"the outcome of run {run.RunId}");

        if (failure is null)
        {
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} completed.", run.RunId, run.WorkflowName);
        }
        else if (failure is ToolOutcomeUnknownException outcomeUnknown)
        {
            _logger.LogWarning(failure, "Run {RunId} of workflow {WorkflowName} stopped, because the outcome of step {StepName} is unknown; a person has to settle it.", run.RunId, run.WorkflowName, outcomeUnknown.StepName);
        }
        else if (failure is WorkflowSuspendedException suspension)
        {
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} waits for a decision on step {StepName} until {WaitUntil}.", run.RunId, run.WorkflowName, suspension.StepName, suspension.WaitUntil);
        }
        else
        {
            _logger.LogWarning(failure, "Run {RunId} of workflow {WorkflowName} failed.", run.RunId, run.WorkflowName);
        }

        return finished;
    }
}
