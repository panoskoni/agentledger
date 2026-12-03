using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;

namespace AgentLedger.Core.Services;

/// <summary>
/// The journal of one run while its workflow executes: recorded steps are replayed in order, and
/// every new step is appended once it finishes.
/// </summary>
/// <remarks>
/// The context holds the token of the run: once it is cancelled the host is stopping, and no new
/// step starts.
/// </remarks>
internal sealed class WorkflowContext(
    Guid runId,
    IReadOnlyList<StepRecord> recordedSteps,
    IJournalStore journal,
    TimeProvider timeProvider,
    CancellationToken runCancellationToken) : IWorkflowContext
{
    private const string ReservedPrefix = "agentledger:";
    private const string UtcNowStepName = ReservedPrefix + "utc-now";
    private const string NewIdStepName = ReservedPrefix + "new-id";

    private readonly Dictionary<string, int> _occurrences = [];
    private int _nextSequence;
    private int _stepInProgress;

    public Guid RunId { get; } = runId;

    public Task<TResult> StepAsync<TResult>(string name, Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(action);

        if (name.Contains('#') || name.StartsWith(ReservedPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException($"A step name must not contain '#' or start with '{ReservedPrefix}'; '{name}' does.", nameof(name));
        }

        return RunStepAsync(name, action, cancellationToken);
    }

    public Task StepAsync(string name, Func<CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        return StepAsync<object?>(
            name,
            async token =>
            {
                await action(token);
                return null;
            },
            cancellationToken);
    }

    public Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken = default)
    {
        return RunStepAsync(UtcNowStepName, _ => Task.FromResult(timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task<Guid> NewIdAsync(CancellationToken cancellationToken = default)
    {
        return RunStepAsync(NewIdStepName, _ => Task.FromResult(Guid.CreateVersion7(timeProvider.GetUtcNow())), cancellationToken);
    }

    /// <summary>
    /// Fails when the workflow finished but the journal still holds steps it did not reach,
    /// because then the code changed after the run started.
    /// </summary>
    public void EnsureEveryRecordedStepWasReplayed()
    {
        if (_nextSequence < recordedSteps.Count)
        {
            throw new AgentLedgerException(
                ErrorCodes.JournalMismatch,
                $"Run {RunId} finished after {_nextSequence} steps, but the journal holds {recordedSteps.Count}; the workflow code changed after the run started.");
        }
    }

    // Steps run one at a time: the position of a step is its place in the order of calls, and two
    // steps that overlap would get their positions in a different order on every attempt.
    private async Task<TResult> RunStepAsync<TResult>(string name, Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stepInProgress, 1) == 1)
        {
            throw new InvalidOperationException("Steps run one at a time; await each step before the next one starts.");
        }

        try
        {
            var stepName = NextStepName(name);
            var sequence = _nextSequence++;

            if (sequence < recordedSteps.Count)
            {
                return Replay<TResult>(recordedSteps[sequence], stepName);
            }

            return await ExecuteAsync(stepName, sequence, action, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _stepInProgress, 0);
        }
    }

    private async Task<TResult> ExecuteAsync<TResult>(string stepName, int sequence, Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
    {
        // A host that is stopping starts no new step, also when the action would ignore its token.
        // Recorded steps are still replayed, because a replay runs nothing.
        runCancellationToken.ThrowIfCancellationRequested();

        // The action stops with the run as well as with the token of the step, so a workflow that
        // passes no token to a step can still be stopped.
        using var stepCancellation = CancellationTokenSource.CreateLinkedTokenSource(runCancellationToken, cancellationToken);
        var startedAt = timeProvider.GetUtcNow();
        TResult result;
        string resultJson;

        try
        {
            result = await action(stepCancellation.Token);

            // Inside the try, because a result that cannot be stored fails the step the same way
            // on every attempt.
            resultJson = JournalSerializer.Serialize(result);
        }
        catch (Exception exception) when (runCancellationToken.IsCancellationRequested)
        {
            // The host is stopping, and an error during a shutdown is often caused by the shutdown
            // itself: a closed socket, a disposed client. It says nothing about the step, so the
            // step is not recorded and runs again on resume.
            throw new OperationCanceledException(
                $"The host stopped while step '{stepName}' of run {RunId} ran; the step runs again on resume.",
                exception,
                runCancellationToken);
        }
        catch (Exception exception)
        {
            // The failure goes into the journal, so a resumed run gets the same StepFailedException
            // instead of running the step again. CancellationToken.None, because the record must
            // be written even when the host is stopping.
            var error = RecordedError.From(exception);
            var failed = new StepRecord(RunId, sequence, stepName, StepStatus.Failed, ResultJson: null, error, startedAt, timeProvider.GetUtcNow());
            await JournalWriter.WriteAsync(() => journal.AppendStepAsync(failed, CancellationToken.None), $"the failure of step '{stepName}' of run {RunId}");
            throw new StepFailedException(stepName, error, exception);
        }

        // CancellationToken.None, because a step that finished must be recorded even when the host
        // is stopping; otherwise it would run again on resume.
        var completed = new StepRecord(RunId, sequence, stepName, StepStatus.Completed, resultJson, Error: null, startedAt, timeProvider.GetUtcNow());
        await JournalWriter.WriteAsync(() => journal.AppendStepAsync(completed, CancellationToken.None), $"step '{stepName}' of run {RunId}");

        return result;
    }

    private TResult Replay<TResult>(StepRecord recorded, string stepName)
    {
        if (!string.Equals(recorded.Name, stepName, StringComparison.Ordinal))
        {
            throw new AgentLedgerException(
                ErrorCodes.JournalMismatch,
                $"Step {recorded.Sequence} of run {RunId} is '{stepName}' in the code but '{recorded.Name}' in the journal; the workflow code changed after the run started.");
        }

        return recorded.Status switch
        {
            StepStatus.Completed => JournalSerializer.Deserialize<TResult>(recorded.ResultJson, $"step '{recorded.Name}' of run {RunId}"),
            StepStatus.Failed => throw new StepFailedException(recorded.Name, recorded.Error ?? new RecordedError("Unknown", "The step failed without a recorded error.")),
            _ => throw new AgentLedgerException(
                ErrorCodes.UnexpectedStepState,
                $"Step '{recorded.Name}' of run {RunId} is {recorded.Status} in the journal, and this version replays only completed and failed steps.")
        };
    }

    private string NextStepName(string name)
    {
        var occurrence = _occurrences.GetValueOrDefault(name) + 1;
        _occurrences[name] = occurrence;

        return occurrence == 1 ? name : $"{name}#{occurrence}";
    }
}
