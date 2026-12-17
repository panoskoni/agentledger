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
    // callers in this process apart before either of them holds the lease. The value is the fencing
    // token of a claimed lease that was passed in, and 0 for a run the runner claims itself.
    private readonly ConcurrentDictionary<Guid, long> _activeRuns = new();

    private readonly string _owner;

    /// <param name="journal">The store of the runs.</param>
    /// <param name="catalog">Finds the workflow of a stored run.</param>
    /// <param name="timeProvider">The clock of the steps, and of the moment this runner stops when a lease ends; the store judges the leases by its own.</param>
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
        // A copy, because the checks below must hold for as long as the runner works: a lease that
        // changes under a running heartbeat would end too late.
        _options = options is null
            ? new WorkflowRunnerOptions()
            : new WorkflowRunnerOptions { Owner = options.Owner, LeaseDuration = options.LeaseDuration, HeartbeatInterval = options.HeartbeatInterval };
        _telemetry = new RunTelemetry(meterFactory);

        // At most half the lease, so after one renewal that fails there is time for more attempts
        // before the lease ends; the default of a third leaves a margin.
        if (_options.HeartbeatInterval <= TimeSpan.Zero || _options.HeartbeatInterval > _options.LeaseDuration / 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"The heartbeat interval must be positive and at most half the lease duration of {_options.LeaseDuration}, but it is {_options.HeartbeatInterval}.");
        }

        // The store refuses a blank owner, so every claim would fail.
        if (_options.Owner is not null && string.IsNullOrWhiteSpace(_options.Owner))
        {
            throw new ArgumentException("The owner must not be blank; leave it null for a generated name.", nameof(options));
        }

        _owner = _options.Owner ?? $"{Environment.MachineName}/{Guid.CreateVersion7(timeProvider.GetUtcNow()):N}";
    }

    // The lease this runner asks the store for.
    private LeaseRequest LeaseRequest => new() { Owner = _owner, Duration = _options.LeaseDuration };

    public async Task<Guid> EnqueueAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default)
    {
        await EnsureStartableAsync(workflow, cancellationToken);

        // Stored without a lease, so the first resumer that looks claims it.
        var (run, _) = CreateRun(workflow, input, NewRunId());
        if (await _journal.CreateRunAsync(run, lease: null, cancellationToken) is not RunCreation.Created)
        {
            throw RunExistsException(run);
        }

        _logger.LogInformation("Enqueued run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);

        return run.RunId;
    }

    public async Task<Guid> EnqueueAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, Guid runId, CancellationToken cancellationToken = default)
    {
        EnsureNotEmpty(runId);
        await EnsureStartableAsync(workflow, cancellationToken);
        var (run, _) = CreateRun(workflow, input, runId);
        await StoreOnceAsync(run, cancellationToken);

        return runId;
    }

    public async Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default)
    {
        await EnsureStartableAsync(workflow, cancellationToken);

        var (run, storedInput) = CreateRun(workflow, input, NewRunId());
        ClaimLocally(run.RunId);
        try
        {
            await ExecuteNewRunAsync(workflow, run, storedInput, mayExist: false, cancellationToken);
        }
        finally
        {
            ReleaseLocally(run.RunId);
        }

        return run.RunId;
    }

    public async Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, Guid runId, CancellationToken cancellationToken = default)
    {
        EnsureNotEmpty(runId);
        await EnsureStartableAsync(workflow, cancellationToken);

        var (requested, storedInput) = CreateRun(workflow, input, runId);
        if (!_activeRuns.TryAdd(runId, 0))
        {
            // Another caller of this runner works on the run, or is about to create it. The run is
            // left to that caller, but it is stored first, without a lease: the store then decides
            // who created it, and nobody gets the id of a run that does not exist because the other
            // caller failed.
            await StoreOnceAsync(requested, cancellationToken);
            return runId;
        }

        try
        {
            // Read before the run is created, because the span of an execution begins before the
            // creation, and a request sent again usually executes nothing.
            var stored = await _journal.GetRunAsync(runId, cancellationToken);
            if (stored is null)
            {
                if (await ExecuteNewRunAsync(workflow, requested, storedInput, mayExist: true, cancellationToken))
                {
                    return runId;
                }

                // Another host created the run between the read and the creation.
                stored = await GetExistingRunAsync(runId, cancellationToken);
            }

            EnsureSameRequest(stored, requested);
            await ContinueIfFreeAsync(stored, cancellationToken);
        }
        finally
        {
            ReleaseLocally(runId);
        }

        return runId;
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

            var askedAt = HostMoment.Now(_timeProvider);
            var lease = await _journal.TryClaimRunAsync(runId, LeaseRequest, cancellationToken)
                ?? throw new AgentLedgerException(
                    ErrorCodes.RunAlreadyActive,
                    $"Run {runId} is executing under the lease of another host; it can be resumed once that lease ends.");

            return await ResumeUnderLeaseAsync(lease, askedAt, RunTelemetry.TriggerCaller, cancellationToken);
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
            var askedAt = HostMoment.Now(_timeProvider);
            var lease = await _journal.TryClaimRunAsync(runId, LeaseRequest, cancellationToken)
                ?? throw new AgentLedgerException(
                    ErrorCodes.RunAlreadyActive,
                    $"Run {runId} is held by another caller or host; the decision can be sent again once it is free.");

            return await RunUnderLeaseAsync(lease, askedAt, (_, token) => RecordDecisionAsync(lease, stepName, decision, token), cancellationToken);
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

            var askedAt = HostMoment.Now(_timeProvider);
            var lease = await _journal.TryClaimRunAsync(runId, LeaseRequest, cancellationToken)
                ?? throw new AgentLedgerException(
                    ErrorCodes.RunAlreadyActive,
                    $"Run {runId} is held by another caller or host; the settlement can be sent again once it is free.");

            return await RunUnderLeaseAsync(lease, askedAt, (_, token) => RecordSettlementAsync(lease, stepName, settlement, token), cancellationToken);
        }
        finally
        {
            ReleaseLocally(runId);
        }
    }

    /// <summary>
    /// Claims runs that need a host under leases of this runner: runs whose host crashed, enqueued,
    /// decided and settled runs, and waiting runs whose deadline passed. For a resumer, such as the
    /// one of AgentLedger.Hosting.
    /// </summary>
    /// <remarks>
    /// Pass every lease to <see cref="ResumeClaimedAsync"/> at once, also when the host is stopping:
    /// it gives the claim back then. A lease that is dropped blocks its run until it expires.
    /// </remarks>
    /// <param name="maxCount">The most runs to claim; at least 1.</param>
    /// <param name="cancellationToken">Stops the claim. A claim that is cancelled after the store made it leaves its leases to expire.</param>
    /// <returns>A lease per claimed run; none when no run needs a host.</returns>
    public Task<IReadOnlyList<RunLease>> ClaimRunsAsync(int maxCount, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);

        return _journal.ClaimRunsAsync(LeaseRequest, _timeProvider.GetUtcNow(), maxCount, cancellationToken);
    }

    /// <summary>
    /// Executes a run that <see cref="ClaimRunsAsync"/> claimed, and releases its lease at the end.
    /// </summary>
    /// <remarks>
    /// - The lease is renewed first, so a lease that expired meanwhile, or that another host took over,
    ///   executes nothing. The store decides that by its own clock, so it does not matter how long ago
    ///   the claim was made.
    /// - A run that this runner executes already is left alone.
    /// </remarks>
    /// <param name="lease">The lease of the claim.</param>
    /// <param name="cancellationToken">Stops the execution; the run stays running and its lease is released.</param>
    /// <returns>The run as it is after the execution, or <c>null</c> when this runner executes it already.</returns>
    /// <exception cref="AgentLedgerException"><c>AGLS0301-01</c> when the lease expired or another host claimed the run since.</exception>
    public async Task<WorkflowRun?> ResumeClaimedAsync(RunLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);

        if (!_activeRuns.TryAdd(lease.RunId, lease.FencingToken))
        {
            // A caller of this runner is executing the run already, although its lease expired;
            // the claim is given back, so the run is not blocked until this lease expires too. The
            // same lease passed in twice is the one the run executes under, so it is kept.
            if (_activeRuns.TryGetValue(lease.RunId, out var activeToken) && activeToken == lease.FencingToken)
            {
                return null;
            }

            await ReleaseLeaseAsync(lease);
            return null;
        }

        try
        {
            var askedAt = HostMoment.Now(_timeProvider);
            var renewed = await RenewClaimAsync(lease, cancellationToken);

            return await ResumeUnderLeaseAsync(renewed, askedAt, RunTelemetry.TriggerResumer, cancellationToken);
        }
        finally
        {
            ReleaseLocally(lease.RunId);
        }
    }

    // A claim that cannot be used is given back, so the run is free for the next host at once: when
    // the host is stopping, and when the store fails. Giving back a lease that is over changes
    // nothing.
    private async Task<RunLease> RenewClaimAsync(RunLease lease, CancellationToken cancellationToken)
    {
        RunLease? renewed = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            renewed = await _journal.RenewLeaseAsync(lease, _options.LeaseDuration, cancellationToken);
        }
        finally
        {
            if (renewed is null)
            {
                await ReleaseLeaseAsync(lease);
            }
        }

        if (renewed is null)
        {
            _telemetry.CountLeaseLost();
            throw new AgentLedgerException(
                ErrorCodes.LeaseLost,
                $"The lease of {lease.Owner} on run {lease.RunId} was over before the run was resumed: it expired, or another host claimed the run since. Nothing was executed.");
        }

        return renewed;
    }

    private static void EnsureNotEmpty(Guid runId)
    {
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("The id of a run must not be empty.", nameof(runId));
        }
    }

    // The same id means the same request only when the workflow and the input are the same too.
    // Returning the id of a run that does other work would hide a mistake of the caller.
    private static void EnsureSameRequest(WorkflowRun stored, WorkflowRun requested)
    {
        if (!string.Equals(stored.WorkflowName, requested.WorkflowName, StringComparison.Ordinal))
        {
            throw new AgentLedgerException(
                ErrorCodes.RunIdConflict,
                $"The run {stored.RunId} exists already and belongs to workflow '{stored.WorkflowName}', not '{requested.WorkflowName}'; use a new id for a new run.");
        }

        if (!JournalSerializer.AreEqual(stored.InputJson, requested.InputJson))
        {
            throw new AgentLedgerException(
                ErrorCodes.RunIdConflict,
                $"The run {stored.RunId} of workflow '{stored.WorkflowName}' exists already with another input; use a new id for a new run.");
        }
    }

    private async Task<WorkflowRun> GetExistingRunAsync(Guid runId, CancellationToken cancellationToken)
    {
        return await _journal.GetRunAsync(runId, cancellationToken)
            ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");
    }

    // Stores a run whose id the caller chose, without a lease, unless the same run is stored already.
    private async Task StoreOnceAsync(WorkflowRun run, CancellationToken cancellationToken)
    {
        if (await _journal.CreateRunAsync(run, lease: null, cancellationToken) is RunCreation.Created)
        {
            _logger.LogInformation("Enqueued run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);
            return;
        }

        EnsureSameRequest(await GetExistingRunAsync(run.RunId, cancellationToken), run);
        _logger.LogInformation("Run {RunId} of workflow {WorkflowName} was requested again; it is stored already.", run.RunId, run.WorkflowName);
    }

    // Creates a run under a lease of this runner and executes it; the caller holds the run locally.
    // The run is stored together with the lease, so no other host and no resumer can take it before
    // this runner executes it. Returns false, without a trace of an execution, when the run existed
    // already and that may happen.
    private async Task<bool> ExecuteNewRunAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, WorkflowRun requested, TInput input, bool mayExist, CancellationToken cancellationToken)
    {
        // The span of the first execution starts before the run is stored, so the run stores it as
        // the trace every later execution links to. The creation is a part of the execution: a store
        // that fails to create the run ends the span as an error.
        using var activity = RunTelemetry.StartRun(requested, resumed: false);
        var run = requested with { TraceParent = RunTelemetry.CurrentTraceParent() };

        var executed = await TrackExecutionAsync(activity, run.WorkflowName, async () =>
        {
            var askedAt = HostMoment.Now(_timeProvider);
            var creation = await _journal.CreateRunAsync(run, LeaseRequest, cancellationToken);
            if (creation is not RunCreation.Created created)
            {
                return mayExist ? null : throw RunExistsException(run);
            }

            var lease = created.Lease
                ?? throw new InvalidOperationException($"The journal store created run {run.RunId} without the lease it was asked for.");
            _logger.LogInformation("Started run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);

            return await RunUnderLeaseAsync(
                lease,
                askedAt,
                (keeper, token) => ExecuteAsync(workflow, run, input, recordedSteps: [], lease.FencingToken, keeper, activity, token),
                cancellationToken);
        });

        return executed is not null;
    }

    // Goes on with a run that a caller started again, when nobody executes it; the caller holds the
    // run locally. A run that another host executes is left to it: starting a run again is no mistake,
    // so it is not refused as a resume is.
    private async Task ContinueIfFreeAsync(WorkflowRun run, CancellationToken cancellationToken)
    {
        if (run.Status is not RunStatus.Running && !IsExpired(run))
        {
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} was started again; it is {Status}, so nothing is executed.", run.RunId, run.WorkflowName, run.Status);
            return;
        }

        var askedAt = HostMoment.Now(_timeProvider);
        if (await _journal.TryClaimRunAsync(run.RunId, LeaseRequest, cancellationToken) is not { } lease)
        {
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} was started again; it is left to the host that holds its lease.", run.RunId, run.WorkflowName);
            return;
        }

        await ResumeUnderLeaseAsync(lease, askedAt, RunTelemetry.TriggerCaller, cancellationToken);
    }

    // A run is resumed by the class the catalog finds under its name, so a workflow that the catalog
    // does not know, or knows as another class, is not started: its run could never be resumed, or
    // would be resumed by other code with an input of another type.
    private async Task EnsureStartableAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflow.Name);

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

    private Guid NewRunId()
    {
        return Guid.CreateVersion7(_timeProvider.GetUtcNow());
    }

    // Gives the run together with its input as a resume reads it, so the first execution sees the same
    // values as every later one. An input that cannot be read back, or that loses a value in JSON, is
    // refused before anything is stored: its run could never resume, or would work with defaults.
    private (WorkflowRun Run, TInput StoredInput) CreateRun<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, Guid runId)
    {
        var now = _timeProvider.GetUtcNow();
        var inputJson = JournalSerializer.Serialize(input);
        var storedInput = JournalSerializer.ReadBack(input, inputJson, $"the input of a new run of workflow '{workflow.Name}'");

        var run = new WorkflowRun
        {
            RunId = runId,
            WorkflowName = workflow.Name,
            InputJson = inputJson,
            Status = RunStatus.Running,
            CreatedAt = now,
            UpdatedAt = now,

            // The span that creates the run: the request that enqueued it, or the first execution
            // of a run that starts inline.
            TraceParent = RunTelemetry.CurrentTraceParent()
        };

        return (run, storedInput);
    }

    // For an id that the runner made itself: an existing run then means a clash of two new ids, and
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

        // An output of another type would fail on every resume, or read back with another meaning when
        // the two types look alike, and the step could not be settled again; it is refused before
        // anything is written.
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
                unknown with { Status = StepStatus.Completed, ResultJson = SerializeSettledOutput(tookEffect.Output, run.RunId, stepName), Error = null, CompletedAt = now },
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

    // An output that cannot be read back, or that loses a value in JSON, is refused before anything is
    // written, because the step could not be settled again.
    private static string SerializeSettledOutput<TOutput>(TOutput output, Guid runId, string stepName)
    {
        var json = JournalSerializer.Serialize(output);
        _ = JournalSerializer.ReadBack(output, json, $"the settled output of step '{stepName}' of run {runId}");

        return json;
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
    private Task<WorkflowRun> ResumeUnderLeaseAsync(RunLease lease, HostMoment askedAt, string trigger, CancellationToken cancellationToken)
    {
        return RunUnderLeaseAsync(lease, askedAt, (keeper, token) => ExecuteStoredRunAsync(lease, keeper, trigger, token, hostStopping: cancellationToken), cancellationToken);
    }

    // The work token stops on a host that stops and on a lost lease; the token of the host tells the
    // two apart, so a lost lease is recorded as one on the span of the execution.
    private async Task<WorkflowRun> ExecuteStoredRunAsync(RunLease lease, LeaseKeeper keeper, string trigger, CancellationToken cancellationToken, CancellationToken hostStopping)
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

        return (await TrackExecutionAsync(activity, stored.WorkflowName, async () =>
        {
            try
            {
                return await ExecuteStoredRunAsync(stored, lease, keeper, resumed, activity, cancellationToken);
            }
            catch (OperationCanceledException exception) when (keeper.HasEnded() && !hostStopping.IsCancellationRequested)
            {
                throw keeper.LeaseLost(exception);
            }
        }))!;
    }

    private async Task<WorkflowRun> ExecuteStoredRunAsync(WorkflowRun stored, RunLease lease, LeaseKeeper keeper, bool resumed, Activity? activity, CancellationToken cancellationToken)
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

        return await (Task<WorkflowRun>)resume.Invoke(this, [workflow, run, recordedSteps, lease.FencingToken, keeper, activity, cancellationToken])!;
    }

    // Records how an execution of a run ended, also when it ended with an exception. An execution that
    // returns null did not take place and leaves no trace.
    private async Task<WorkflowRun?> TrackExecutionAsync(Activity? activity, string workflowName, Func<Task<WorkflowRun?>> execution)
    {
        var startedAt = _timeProvider.GetTimestamp();
        try
        {
            var run = await execution();
            if (run is null)
            {
                RunTelemetry.DiscardRun(activity);
                return null;
            }

            _telemetry.EndRun(activity, workflowName, run, _timeProvider.GetElapsedTime(startedAt));

            return run;
        }
        catch (Exception exception)
        {
            _telemetry.EndRun(activity, workflowName, exception, _timeProvider.GetElapsedTime(startedAt));
            throw;
        }
    }

    // Runs the work on a run while a keeper renews the lease, and releases the lease at the end. The
    // work stops when the lease ends: another host may then execute the run.
    private async Task<T> RunUnderLeaseAsync<T>(RunLease lease, HostMoment askedAt, Func<LeaseKeeper, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var keeper = new LeaseKeeper(lease, askedAt, _journal, _timeProvider, _options, _logger);
        using var workCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, keeper.Ended);

        try
        {
            // A store that took longer than the lease to grant it leaves nothing to work with.
            keeper.ThrowIfEnded();

            return await work(keeper, workCancellation.Token);
        }
        catch (AgentLedgerException exception) when (exception.ErrorCode == ErrorCodes.LeaseLost)
        {
            // A check by the clock before a new step, or a write under an old fencing token.
            _telemetry.CountLeaseLost();
            throw;
        }
        catch (OperationCanceledException exception) when (keeper.HasEnded() && !cancellationToken.IsCancellationRequested)
        {
            _telemetry.CountLeaseLost();
            throw keeper.LeaseLost(exception);
        }
        finally
        {
            // The lease is released whatever the keeper did.
            await keeper.DisposeAsync();
            await ReleaseLeaseAsync(lease);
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
            _logger.LogWarning(exception, "The lease of {Owner} on run {RunId} could not be released; it expires on its own within {LeaseDuration}.", lease.Owner, lease.RunId, _options.LeaseDuration);
        }
    }

    // Async, so an input that cannot be read fails the returned task instead of throwing inside the
    // reflection call, which would wrap the exception in a TargetInvocationException.
    private async Task<WorkflowRun> ResumeTypedAsync<TInput, TOutput>(object workflow, WorkflowRun run, IReadOnlyList<StepRecord> recordedSteps, long fencingToken, LeaseKeeper keeper, Activity? activity, CancellationToken cancellationToken)
    {
        var input = JournalSerializer.Deserialize<TInput>(run.InputJson, $"the input of run {run.RunId}");

        return await ExecuteAsync((IWorkflow<TInput, TOutput>)workflow, run, input, recordedSteps, fencingToken, keeper, activity, cancellationToken);
    }

    // Executes the workflow and returns the run as its outcome was stored; the span of the execution
    // gets the count of the steps that were replayed.
    private async Task<WorkflowRun> ExecuteAsync<TInput, TOutput>(
        IWorkflow<TInput, TOutput> workflow,
        WorkflowRun run,
        TInput input,
        IReadOnlyList<StepRecord> recordedSteps,
        long fencingToken,
        LeaseKeeper keeper,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        // Every log line of the execution names the run, so the logs of a run that moved between
        // hosts can be put together.
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["RunId"] = run.RunId, ["WorkflowName"] = run.WorkflowName });
        var context = new WorkflowContext(run.RunId, run.WorkflowName, recordedSteps, _journal, _timeProvider, _logger, _telemetry, fencingToken, keeper, cancellationToken);
        WorkflowRun finished;
        Exception? failure = null;
        var workflowReturned = false;

        // An AgentLedgerException of the library, or of the store behind it, says that the run cannot
        // go on now: it passes through and the run stays running. The context remembers every one
        // that a step raised, and after the workflow returned only the runner raises one. Any other
        // one was made by the code of the workflow and fails the run like every exception of it;
        // passed on, it would come back on every resume, and the run would never end.
        bool IsRaisedByTheLibrary(Exception exception)
        {
            return exception is AgentLedgerException && (workflowReturned || ReferenceEquals(exception, context.Stop));
        }

        try
        {
            var output = await workflow.RunAsync(context, input, cancellationToken);
            workflowReturned = true;
            context.ThrowIfAnOutcomeIsUnknown();
            context.ThrowIfSuspended();
            context.ThrowIfStopped();

            // A workflow can also look at its token between two steps and return early. Nobody can
            // tell that from a workflow that finished in the same moment, so neither is stored as
            // completed: the next resume replays the steps and stores the outcome then.
            cancellationToken.ThrowIfCancellationRequested();
            keeper.ThrowIfEnded();
            context.EnsureEveryRecordedStepWasReplayed();

            finished = run with { Status = RunStatus.Completed, OutputJson = JournalSerializer.Serialize(output), WaitUntil = null, UpdatedAt = _timeProvider.GetUtcNow() };
        }
        catch (Exception exception) when (!IsRaisedByTheLibrary(exception) && (cancellationToken.IsCancellationRequested || keeper.HasEnded()))
        {
            // The host is stopping, or the lease on the run ended. Nothing is marked failed
            // while it stops, because an error during a shutdown is often caused by the shutdown
            // itself; the run stays running, and the next resume continues after its last recorded
            // step and decides.
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} stopped before it finished; it resumes after its last recorded step.", run.RunId, run.WorkflowName);
            if (exception is OperationCanceledException)
            {
                throw;
            }

            throw new OperationCanceledException($"The host stopped, or its lease ended, while run {run.RunId} ran; the run resumes after its last recorded step.", exception, cancellationToken);
        }
        catch (Exception exception) when (!IsRaisedByTheLibrary(exception) && context.UnknownOutcome is { } unknownOutcome)
        {
            // A call that is not safe to retry ended without an answer, and no check could settle
            // it. The run stops instead of calling the tool again; a person settles the outcome.
            // The context remembers the outcome, so a workflow that caught the exception, wrapped
            // it or threw another one still ends here.
            finished = run with { Status = RunStatus.OutcomeUnknown, Error = unknownOutcome.Error, UpdatedAt = _timeProvider.GetUtcNow() };
            failure = unknownOutcome;
        }
        catch (Exception exception) when (!IsRaisedByTheLibrary(exception) && context.Suspension is { } suspension)
        {
            // A step waits for a person. The run is stored as waiting until the deadline and gives
            // up its lease, so it holds no host while the person decides. The context remembers
            // the suspension, so a workflow that caught the exception still ends here.
            finished = run with { Status = RunStatus.Waiting, WaitUntil = suspension.WaitUntil, UpdatedAt = _timeProvider.GetUtcNow() };
            failure = suspension;
        }
        catch (Exception exception) when (!IsRaisedByTheLibrary(exception) && context.Stop is { } stop)
        {
            // The workflow wrapped what cut it off, or threw something else because of it. That is
            // no failure of the workflow, so the run stays running, as it does when the exception
            // passes through.
            _logger.LogWarning(exception, "Run {RunId} of workflow {WorkflowName} was cut off and stays running; its workflow answered with another exception.", run.RunId, run.WorkflowName);
            ExceptionDispatchInfo.Throw(stop);
            throw;
        }
        catch (Exception exception) when (!IsRaisedByTheLibrary(exception))
        {
            // Only the code of the workflow gets here: a step that failed or the workflow itself.
            // A failed workflow is a normal outcome, so it is recorded on the run and not thrown.
            // A journal mismatch, a conflict with another writer, a lost lease and a store that
            // fails are raised by the library instead: they pass on and the run stays running, so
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

        // By the stored status and not by the type of the failure alone, because workflow code can
        // throw the exceptions of a waiting or an unknown step itself, which only fails its run.
        if (failure is null)
        {
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} completed.", run.RunId, run.WorkflowName);
        }
        else if (finished.Status is RunStatus.OutcomeUnknown && failure is ToolOutcomeUnknownException outcomeUnknown)
        {
            _logger.LogWarning(failure, "Run {RunId} of workflow {WorkflowName} stopped, because the outcome of step {StepName} is unknown; a person has to settle it.", run.RunId, run.WorkflowName, outcomeUnknown.StepName);
        }
        else if (finished.Status is RunStatus.Waiting && failure is WorkflowSuspendedException suspension)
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
