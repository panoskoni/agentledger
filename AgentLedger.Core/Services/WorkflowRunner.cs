using System.Collections.Concurrent;
using System.Reflection;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentLedger.Core.Services;

/// <summary>
/// Starts and resumes workflow runs on top of the journal.
/// </summary>
public class WorkflowRunner(
    IJournalStore journal,
    IWorkflowCatalog catalog,
    TimeProvider timeProvider,
    ILogger<WorkflowRunner>? logger = null) : IWorkflowRunner
{
    private static readonly MethodInfo s_resumeTypedMethod =
        typeof(WorkflowRunner).GetMethod(nameof(ResumeTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    // Logging is optional: a host that registers no logging gets a runner that logs nothing.
    private readonly ILogger _logger = logger ?? NullLogger<WorkflowRunner>.Instance;

    // The runs this runner executes right now. Two callers that execute one run at once would both
    // run its next step, so the second caller is refused until runs get leases across hosts.
    private readonly ConcurrentDictionary<Guid, byte> _activeRuns = new();

    public async Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflow.Name);

        // A run is resumed by the class the catalog finds under its name, so a workflow that the
        // catalog does not know, or knows as another class, is not started: its run could never be
        // resumed, or would be resumed by other code with an input of another type.
        var registeredType = await catalog.FindWorkflowTypeAsync(workflow.Name, cancellationToken);
        if (registeredType != workflow.GetType())
        {
            throw new AgentLedgerException(
                ErrorCodes.WorkflowNotRegistered,
                registeredType is null
                    ? $"No workflow is registered under the name '{workflow.Name}', so a run of {workflow.GetType().Name} could not be resumed; register it before starting runs."
                    : $"The name '{workflow.Name}' is registered for {registeredType.Name}, not {workflow.GetType().Name}, so a run of it would be resumed by another class.");
        }

        var now = timeProvider.GetUtcNow();
        var run = new WorkflowRun(
            RunId: Guid.CreateVersion7(now),
            WorkflowName: workflow.Name,
            InputJson: JournalSerializer.Serialize(input),
            Status: RunStatus.Running,
            OutputJson: null,
            Error: null,
            CreatedAt: now,
            UpdatedAt: now);

        // Claimed before the run is stored, so no caller can resume it before this one executes it.
        Claim(run.RunId);
        try
        {
            await journal.CreateRunAsync(run, cancellationToken);
            _logger.LogInformation("Started run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);

            await ExecuteAsync(workflow, run, input, recordedSteps: [], cancellationToken);
        }
        finally
        {
            Release(run.RunId);
        }

        return run.RunId;
    }

    public async Task<WorkflowRun> ResumeAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        // Claimed before the run is read, so a run that another caller finished meanwhile is read in
        // its final state and returned as it is.
        Claim(runId);
        try
        {
            return await ResumeClaimedAsync(runId, cancellationToken);
        }
        finally
        {
            Release(runId);
        }
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return journal.GetRunAsync(runId, cancellationToken);
    }

    private void Claim(Guid runId)
    {
        if (!_activeRuns.TryAdd(runId, 0))
        {
            throw new AgentLedgerException(
                ErrorCodes.RunAlreadyActive,
                $"Run {runId} is executing in this runner already; a run is executed by one caller at a time.");
        }
    }

    private void Release(Guid runId)
    {
        _activeRuns.TryRemove(runId, out _);
    }

    private async Task<WorkflowRun> ResumeClaimedAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await journal.GetRunAsync(runId, cancellationToken)
            ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");

        if (run.Status is not RunStatus.Running)
        {
            return run;
        }

        // Disposed when the execution ends, together with the services the workflow was created with.
        await using var workflowScope = await catalog.CreateWorkflowScopeAsync(run.WorkflowName, cancellationToken)
            ?? throw new AgentLedgerException(
                ErrorCodes.WorkflowNotRegistered,
                $"No workflow is registered under the name '{run.WorkflowName}', so run {runId} cannot be resumed.");
        var workflow = workflowScope.Workflow;

        var recordedSteps = await journal.GetStepsAsync(runId, cancellationToken);
        _logger.LogInformation(
            "Resuming run {RunId} of workflow {WorkflowName} after {StepCount} recorded steps.",
            run.RunId,
            run.WorkflowName,
            recordedSteps.Count);

        // The input and output types of the workflow are known only at run time here, so the typed
        // execution is entered through reflection, once per resume.
        var workflowInterface = WorkflowTypes.GetWorkflowInterface(workflow.GetType());
        var resume = s_resumeTypedMethod.MakeGenericMethod(workflowInterface.GetGenericArguments());
        await (Task)resume.Invoke(this, [workflow, run, recordedSteps, cancellationToken])!;

        return (await journal.GetRunAsync(runId, cancellationToken))!;
    }

    // Async, so an input that cannot be read fails the returned task instead of throwing inside the
    // reflection call, which would wrap the exception in a TargetInvocationException.
    private async Task ResumeTypedAsync<TInput, TOutput>(object workflow, WorkflowRun run, IReadOnlyList<StepRecord> recordedSteps, CancellationToken cancellationToken)
    {
        var input = JournalSerializer.Deserialize<TInput>(run.InputJson, $"the input of run {run.RunId}");

        await ExecuteAsync((IWorkflow<TInput, TOutput>)workflow, run, input, recordedSteps, cancellationToken);
    }

    private async Task ExecuteAsync<TInput, TOutput>(
        IWorkflow<TInput, TOutput> workflow,
        WorkflowRun run,
        TInput input,
        IReadOnlyList<StepRecord> recordedSteps,
        CancellationToken cancellationToken)
    {
        var context = new WorkflowContext(run.RunId, recordedSteps, journal, timeProvider, _logger, cancellationToken);
        WorkflowRun finished;
        Exception? failure = null;

        try
        {
            var output = await workflow.RunAsync(context, input, cancellationToken);
            context.ThrowIfAnOutcomeIsUnknown();
            context.EnsureEveryRecordedStepWasReplayed();

            finished = run with { Status = RunStatus.Completed, OutputJson = JournalSerializer.Serialize(output), UpdatedAt = timeProvider.GetUtcNow() };
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested && exception is not AgentLedgerException)
        {
            // The host is stopping. Nothing is marked failed while it stops, because an error during
            // a shutdown is often caused by the shutdown itself; the run stays running, and the next
            // resume continues after its last recorded step and decides.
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
            finished = run with { Status = RunStatus.OutcomeUnknown, Error = unknownOutcome.Error, UpdatedAt = timeProvider.GetUtcNow() };
            failure = unknownOutcome;
        }
        catch (Exception exception) when (exception is not AgentLedgerException)
        {
            // Only the code of the workflow gets here: a step that failed or the workflow itself.
            // A failed workflow is a normal outcome, so it is recorded on the run and not thrown.
            // A journal mismatch, a conflict with another writer and a store that fails are
            // AgentLedgerExceptions instead: they pass on and the run stays running, so it can be
            // resumed once the cause is fixed.
            var error = exception is StepFailedException stepFailure ? stepFailure.Error : RecordedError.From(exception);
            finished = run with { Status = RunStatus.Failed, Error = error, UpdatedAt = timeProvider.GetUtcNow() };
            failure = exception;
        }

        // CancellationToken.None, because the outcome must be stored even when the host is stopping.
        await JournalWriter.WriteAsync(() => journal.UpdateRunAsync(finished, CancellationToken.None), $"the outcome of run {run.RunId}");

        if (failure is null)
        {
            _logger.LogInformation("Run {RunId} of workflow {WorkflowName} completed.", run.RunId, run.WorkflowName);
        }
        else if (failure is ToolOutcomeUnknownException outcomeUnknown)
        {
            _logger.LogWarning(failure, "Run {RunId} of workflow {WorkflowName} stopped, because the outcome of step {StepName} is unknown; a person has to settle it.", run.RunId, run.WorkflowName, outcomeUnknown.StepName);
        }
        else
        {
            _logger.LogWarning(failure, "Run {RunId} of workflow {WorkflowName} failed.", run.RunId, run.WorkflowName);
        }
    }
}
