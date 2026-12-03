using System.Reflection;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using Microsoft.Extensions.Logging;

namespace AgentLedger.Core.Services;

/// <summary>
/// Starts and resumes workflow runs on top of the journal.
/// </summary>
public class WorkflowRunner(
    IJournalStore journal,
    IWorkflowCatalog catalog,
    TimeProvider timeProvider,
    ILogger<WorkflowRunner> logger) : IWorkflowRunner
{
    private static readonly MethodInfo s_resumeTypedMethod =
        typeof(WorkflowRunner).GetMethod(nameof(ResumeTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    public async Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);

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

        await journal.CreateRunAsync(run, cancellationToken);
        logger.LogInformation("Started run {RunId} of workflow {WorkflowName}.", run.RunId, run.WorkflowName);

        await ExecuteAsync(workflow, run, input, recordedSteps: [], cancellationToken);

        return run.RunId;
    }

    public async Task<WorkflowRun> ResumeAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var run = await journal.GetRunAsync(runId, cancellationToken)
            ?? throw new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");

        if (run.Status is not RunStatus.Running)
        {
            return run;
        }

        var workflow = catalog.FindWorkflow(run.WorkflowName)
            ?? throw new AgentLedgerException(
                ErrorCodes.WorkflowNotRegistered,
                $"No workflow is registered under the name '{run.WorkflowName}', so run {runId} cannot be resumed.");

        var recordedSteps = await journal.GetStepsAsync(runId, cancellationToken);
        logger.LogInformation(
            "Resuming run {RunId} of workflow {WorkflowName} after {StepCount} recorded steps.",
            run.RunId,
            run.WorkflowName,
            recordedSteps.Count);

        // The input and output types of the workflow are known only at run time here, so the typed
        // execution is entered through reflection, once per resume.
        var workflowInterface = GetWorkflowInterface(workflow.GetType(), run.WorkflowName);
        var resume = s_resumeTypedMethod.MakeGenericMethod(workflowInterface.GetGenericArguments());
        await (Task)resume.Invoke(this, [workflow, run, recordedSteps, cancellationToken])!;

        return (await journal.GetRunAsync(runId, cancellationToken))!;
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return journal.GetRunAsync(runId, cancellationToken);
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
        var context = new WorkflowContext(run.RunId, recordedSteps, journal, timeProvider, cancellationToken);
        WorkflowRun finished;
        Exception? failure = null;

        try
        {
            var output = await workflow.RunAsync(context, input, cancellationToken);
            context.EnsureEveryRecordedStepWasReplayed();

            finished = run with { Status = RunStatus.Completed, OutputJson = JournalSerializer.Serialize(output), UpdatedAt = timeProvider.GetUtcNow() };
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested && exception is not AgentLedgerException)
        {
            // The host is stopping. Nothing is marked failed while it stops, because an error during
            // a shutdown is often caused by the shutdown itself; the run stays running, and the next
            // resume continues after its last recorded step and decides.
            logger.LogInformation("Run {RunId} of workflow {WorkflowName} stopped before it finished; it resumes after its last recorded step.", run.RunId, run.WorkflowName);
            if (exception is OperationCanceledException)
            {
                throw;
            }

            throw new OperationCanceledException($"The host stopped while run {run.RunId} ran; the run resumes after its last recorded step.", exception, cancellationToken);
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
            logger.LogInformation("Run {RunId} of workflow {WorkflowName} completed.", run.RunId, run.WorkflowName);
        }
        else
        {
            logger.LogWarning(failure, "Run {RunId} of workflow {WorkflowName} failed.", run.RunId, run.WorkflowName);
        }
    }

    private static Type GetWorkflowInterface(Type workflowType, string workflowName)
    {
        return workflowType
            .GetInterfaces()
            .FirstOrDefault(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IWorkflow<,>))
            ?? throw new AgentLedgerException(
                ErrorCodes.WorkflowTypeInvalid,
                $"The workflow registered as '{workflowName}' ({workflowType.Name}) does not implement IWorkflow<TInput, TOutput>.");
    }
}
