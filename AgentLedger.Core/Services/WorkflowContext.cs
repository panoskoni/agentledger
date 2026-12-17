using System.Runtime.ExceptionServices;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Diagnostics;
using AgentLedger.Core.Helpers;
using AgentLedger.Core.Policies;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AgentLedger.Core.Services;

/// <summary>
/// The journal of one run while its workflow executes: recorded steps are replayed in order, and
/// every new step is appended once it finishes.
/// </summary>
/// <remarks>
/// - The context holds the token of the run and the keeper of its lease: once the host is stopping
///   or the lease ended, no new step starts.
/// - A call to a tool that is not safe to retry is appended as a started step before the call, and
///   its outcome replaces that record afterwards, so a resumed run never makes such a call twice.
/// </remarks>
internal sealed class WorkflowContext(
    Guid runId,
    string workflowName,
    IReadOnlyList<StepRecord> recordedSteps,
    IJournalStore journal,
    TimeProvider timeProvider,
    ILogger logger,
    RunTelemetry telemetry,
    long fencingToken,
    LeaseKeeper keeper,
    CancellationToken runCancellationToken) : IWorkflowContext
{
    private const string ReservedPrefix = "agentledger:";
    private const string UtcNowStepName = ReservedPrefix + "utc-now";
    private const string NewIdStepName = ReservedPrefix + "new-id";

    private const string FunctionInvokingChatClientTypeName = "Microsoft.Extensions.AI.FunctionInvokingChatClient, Microsoft.Extensions.AI";

    // Kept once found. Until then every model call looks again, because a host can load
    // Microsoft.Extensions.AI after the first model call, for example from a plugin.
    private static Type? s_functionInvokingChatClientType;

    private readonly Dictionary<string, int> _occurrences = [];
    private int _nextSequence;
    private int _stepInProgress;

    public Guid RunId { get; } = runId;

    /// <summary>
    /// The steps this execution replayed from the journal with their final outcome, instead of
    /// executing them.
    /// </summary>
    public int ReplayedSteps { get; private set; }

    public Task<TResult> StepAsync<TResult>(string name, Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken = default)
    {
        ValidateStepName(name);
        ArgumentNullException.ThrowIfNull(action);

        return RunPlainStepAsync(name, action, cancellationToken);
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
        return RunPlainStepAsync(UtcNowStepName, _ => Task.FromResult(timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task<Guid> NewIdAsync(CancellationToken cancellationToken = default)
    {
        return RunPlainStepAsync(NewIdStepName, _ => Task.FromResult(Guid.CreateVersion7(timeProvider.GetUtcNow())), cancellationToken);
    }

    public Task<TOutput> CallToolAsync<TInput, TOutput>(ITool<TInput, TOutput> tool, TInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tool);

        return CallToolAsync(tool.Name, tool, input, cancellationToken);
    }

    public Task<TOutput> CallToolAsync<TInput, TOutput>(string name, ITool<TInput, TOutput> tool, TInput input, CancellationToken cancellationToken = default)
    {
        ValidateStepName(name);
        ArgumentNullException.ThrowIfNull(tool);
        RememberingAStop(() => ValidatePolicy(tool));

        if (tool.Policy.Safety is not ToolSafety.SafeToRetry)
        {
            return RunStepAsync(name, slot => CallUnsafeToolAsync(slot, tool, input, cancellationToken));
        }

        return RunStepAsync(name, slot =>
        {
            if (slot.Recorded is { } recorded)
            {
                return Task.FromResult(Replay<TOutput>(recorded));
            }

            // The attempt counts up on every retry, while the idempotency key stays the same.
            var attempt = 0;
            return ExecuteAsync(
                slot,
                token => tool.InvokeAsync(input, CreateCall(slot.Name, ++attempt), token),
                tool.Policy.Budget,
                exception => exception is not ToolRejectedException,
                format: null,
                StepKind.ToolCall(tool),
                cancellationToken);
        });
    }

    public Task<ChatResponse> CallModelAsync(
        string name,
        IChatClient chatClient,
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        RetryBudget? budget = null,
        CancellationToken cancellationToken = default)
    {
        ValidateStepName(name);
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(messages);

        var modelBudget = budget ?? RetryBudget.ModelCall;
        RememberingAStop(() =>
        {
            RetryPipelines.Validate(modelBudget, $"The budget of model call '{name}'");
            EnsureNoFunctionInvocation(chatClient, name);
        });

        // Copied once, so every attempt sends the same messages, even when the caller changes its
        // list in the meantime.
        List<ChatMessage> requestMessages = [.. messages];

        return RunStepAsync(name, slot => slot.Recorded is { } recorded
            ? Task.FromResult(Replay<ChatResponse>(recorded, JournalFormat.ModelResponse))
            : ExecuteAsync(
                slot,
                async token =>
                {
                    var response = await chatClient.GetResponseAsync(requestMessages, options, token);
                    EnsureNoFunctionResults(response, slot.Name);

                    return response;
                },
                modelBudget,
                exception => exception is not AgentLedgerException && !IsPermanentHttpFailure(exception),
                JournalFormat.ModelResponse,
                StepKind.Model,
                cancellationToken));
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

    /// <summary>
    /// The unknown outcome this run met, if any. Once a step's outcome is unknown, the run ends
    /// with it, whatever the workflow does with the exception.
    /// </summary>
    public ToolOutcomeUnknownException? UnknownOutcome { get; private set; }

    /// <summary>
    /// Throws the unknown outcome this run met, so a workflow that caught it and returned still
    /// ends with it.
    /// </summary>
    public void ThrowIfAnOutcomeIsUnknown()
    {
        if (UnknownOutcome is { } unknownOutcome)
        {
            throw new ToolOutcomeUnknownException(unknownOutcome.StepName, unknownOutcome.Error, unknownOutcome);
        }
    }

    /// <summary>
    /// The approval this run waits for, if any. Once a step waits, the run waits, whatever the
    /// workflow does with the exception.
    /// </summary>
    public WorkflowSuspendedException? Suspension { get; private set; }

    /// <summary>
    /// Throws the suspension of this run, so a workflow that caught it and returned still waits.
    /// </summary>
    public void ThrowIfSuspended()
    {
        if (Suspension is { } suspension)
        {
            throw new WorkflowSuspendedException(suspension.StepName, suspension.WaitUntil);
        }
    }

    /// <summary>
    /// What cut this execution off, if anything: a host that stops, a lost lease, a journal that
    /// does not match the code, a store that fails, or a tool or chat client that breaks the rules.
    /// Once it happened the run stays running, whatever the workflow does with the exception.
    /// </summary>
    public Exception? Stop { get; private set; }

    /// <summary>
    /// Throws what cut this execution off, so a workflow that caught it and returned does not
    /// complete its run with the value it fell back to.
    /// </summary>
    public void ThrowIfStopped()
    {
        if (Stop is { } stop)
        {
            ExceptionDispatchInfo.Throw(stop);
        }
    }

    public Task<ApprovalDecision> WaitForApprovalAsync(string name, string request, TimeSpan expiresAfter, CancellationToken cancellationToken = default)
    {
        ValidateStepName(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(request);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(expiresAfter, TimeSpan.Zero);

        return RunStepAsync(name, slot => slot.Recorded switch
        {
            // No decision yet: the run waits on, until the decision or the deadline.
            { Status: StepStatus.Waiting, WaitUntil: { } waitUntil } => throw Suspend(slot.Name, waitUntil),
            { } recorded => Task.FromResult(Replay<ApprovalDecision>(recorded)),
            null => TrackStepAsync(slot, StepKind.Approval, () => StartWaitingAsync(slot, request, expiresAfter))
        });
    }

    // A client that invokes functions would run the tool calls of the model inside one step, outside
    // the tool safety rules, and run them again whenever the step runs again. The type is looked up
    // by name, because AgentLedger references only the abstractions of Microsoft.Extensions.AI.
    private static void EnsureNoFunctionInvocation(IChatClient chatClient, string name)
    {
        var functionInvokingChatClientType = s_functionInvokingChatClientType ??= Type.GetType(FunctionInvokingChatClientTypeName, throwOnError: false);
        if (functionInvokingChatClientType is not null && chatClient.GetService(functionInvokingChatClientType) is not null)
        {
            throw new AgentLedgerException(
                ErrorCodes.ChatClientInvokesFunctions,
                $"The chat client of model call '{name}' invokes functions itself; pass a client without function invocation and call each tool the model asks for with CallToolAsync.");
        }
    }

    // A response with function results shows that a client the name lookup could not recognise ran
    // the functions. The tools ran already, so the step fails instead of being asked again.
    private static void EnsureNoFunctionResults(ChatResponse response, string stepName)
    {
        if (response.Messages.SelectMany(message => message.Contents).Any(content => content is FunctionResultContent))
        {
            throw new AgentLedgerException(
                ErrorCodes.ChatClientInvokesFunctions,
                $"The response of model call '{stepName}' contains function results, so its chat client invoked functions itself.");
        }
    }

    // A 4xx answer of a provider is the same on the next attempt, so retrying it only costs time;
    // a request timeout (408) and a rate limit (429) pass, so they are retried.
    private static bool IsPermanentHttpFailure(Exception exception)
    {
        return exception is HttpRequestException { StatusCode: { } statusCode }
            && (int)statusCode is >= 400 and < 500 and not 408 and not 429;
    }

    private static void ValidateStepName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (name.Contains('#') || name.StartsWith(ReservedPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException($"A step name must not contain '#' or start with '{ReservedPrefix}'; '{name}' does.", nameof(name));
        }
    }

    // A policy that cannot be applied is a mistake in the code of the tool, so it fails before the
    // step takes a position, and the run stays running until the code is fixed.
    private static void ValidatePolicy<TInput, TOutput>(ITool<TInput, TOutput> tool)
    {
        var policy = tool.Policy
            ?? throw new AgentLedgerException(ErrorCodes.ToolPolicyInvalid, $"Tool '{tool.Name}' has no policy.");
        RetryPipelines.Validate(policy.Budget, $"The budget of tool '{tool.Name}'");

        if (policy.Safety is not ToolSafety.SafeToRetry && policy.Budget.MaxAttempts != 1)
        {
            throw new AgentLedgerException(
                ErrorCodes.ToolPolicyInvalid,
                $"Tool '{tool.Name}' is {policy.Safety}, so its budget allows exactly one attempt, not {policy.Budget.MaxAttempts}.");
        }

        if (policy.Safety is ToolSafety.Checkable)
        {
            if (tool is not ICheckableTool<TInput, TOutput>)
            {
                throw new AgentLedgerException(
                    ErrorCodes.ToolCheckMissing,
                    $"Tool '{tool.Name}' is checkable but does not implement ICheckableTool<TInput, TOutput>, so an unknown outcome could not be checked.");
            }

            RetryPipelines.Validate(policy.CheckBudget, $"The check budget of tool '{tool.Name}'");
        }
    }

    // Waits for a call only until its token is cancelled. Polly's timeout cancels the token, but a
    // call that ignores its token would keep the step waiting for ever; this wait ends anyway, and
    // Polly reports the timeout. The abandoned call may still finish: for a tool that is not safe
    // to retry its outcome is then unknown, which is exactly what the check is for.
    private static async Task<T> WaitForCallAsync<T>(Task<T> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (!call.IsCompleted)
        {
            // A late failure of the abandoned call is observed here, so it does not surface as an
            // unobserved task exception.
            _ = call.ContinueWith(
                static abandoned => _ = abandoned.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    private Task<TResult> RunPlainStepAsync<TResult>(string name, Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
    {
        return RunStepAsync(name, slot => slot.Recorded is { } recorded
            ? Task.FromResult(Replay<TResult>(recorded))
            : ExecuteAsync(slot, action, budget: null, shouldRetry: null, format: null, StepKind.Step, cancellationToken));
    }

    // Steps run one at a time: the position of a step is its place in the order of calls, and two
    // steps that overlap would get their positions in a different order on every attempt.
    private async Task<TResult> RunStepAsync<TResult>(string name, Func<StepSlot, Task<TResult>> run)
    {
        if (Interlocked.Exchange(ref _stepInProgress, 1) == 1)
        {
            throw new InvalidOperationException("Steps run one at a time; await each step before the next one starts.");
        }

        try
        {
            // A workflow that caught an unknown outcome must not go on with the next step, as if
            // the call had failed or succeeded; nobody knows which.
            ThrowIfAnOutcomeIsUnknown();
            ThrowIfSuspended();

            // Nor may it go on after it was cut off: the next step would take the place of one that
            // never ran.
            ThrowIfStopped();

            var stepName = NextStepName(name);
            var sequence = _nextSequence++;
            var recorded = sequence < recordedSteps.Count ? recordedSteps[sequence] : null;

            if (recorded is not null && !string.Equals(recorded.Name, stepName, StringComparison.Ordinal))
            {
                throw new AgentLedgerException(
                    ErrorCodes.JournalMismatch,
                    $"Step {sequence} of run {RunId} is '{stepName}' in the code but '{recorded.Name}' in the journal; the workflow code changed after the run started.");
            }

            if (recorded is { Status: StepStatus.Completed or StepStatus.Failed })
            {
                ReplayedSteps++;
            }

            return await run(new StepSlot(sequence, stepName, recorded));
        }
        catch (Exception exception) when (exception is AgentLedgerException || (exception is OperationCanceledException && IsCutOff()))
        {
            // A step that failed throws StepFailedException, which the workflow may handle; these
            // say nothing about the step, so the workflow cannot decide anything with them.
            Stop ??= exception;
            throw;
        }
        finally
        {
            Volatile.Write(ref _stepInProgress, 0);
        }
    }

    // Runs a step that is safe to run again: nothing is written before the action, and the outcome
    // is appended once the action and its retries end.
    private Task<TResult> ExecuteAsync<TResult>(
        StepSlot slot,
        Func<CancellationToken, Task<TResult>> action,
        RetryBudget? budget,
        Func<Exception, bool>? shouldRetry,
        JournalFormat? format,
        StepKind kind,
        CancellationToken cancellationToken)
    {
        // Checked here, because the action could ignore its token. Recorded steps are still
        // replayed, because a replay runs nothing.
        ThrowIfCutOff();

        // Only before a step that executes: a recorded result is replayed as its first attempt saw it.
        // A value with a format of its own follows the contract of its package.
        if (format is null)
        {
            JournalSerializer.EnsureEveryFieldIsWritten<TResult>($"Step '{slot.Name}' of run {RunId}");
        }

        return TrackStepAsync(slot, kind, () => ExecuteUntrackedAsync(slot, action, budget, shouldRetry, format, cancellationToken));
    }

    // Records a step that is executed as a span and in the metrics, with how it ended.
    private async Task<TResult> TrackStepAsync<TResult>(StepSlot slot, StepKind kind, Func<Task<TResult>> step)
    {
        using var activity = RunTelemetry.StartStep(slot.Name, slot.Sequence, kind.Name, kind.Tool);
        var startedAt = timeProvider.GetTimestamp();

        try
        {
            var result = await step();
            telemetry.EndStep(activity, workflowName, kind.Name, RunTelemetry.OutcomeCompleted, timeProvider.GetElapsedTime(startedAt));

            return result;
        }
        catch (Exception exception)
        {
            var outcome = exception switch
            {
                OperationCanceledException => RunTelemetry.OutcomeStopped,
                StepFailedException => RunTelemetry.OutcomeFailed,
                ToolOutcomeUnknownException => RunTelemetry.OutcomeUnknown,
                WorkflowSuspendedException => RunTelemetry.OutcomeWaiting,
                _ => RunTelemetry.OutcomeError
            };
            if (exception is ToolOutcomeUnknownException && kind.Tool is { } tool)
            {
                telemetry.CountUnknownOutcome(workflowName, tool.Name);
            }

            telemetry.EndStep(activity, workflowName, kind.Name, outcome, timeProvider.GetElapsedTime(startedAt), exception);
            throw;
        }
    }

    private async Task<TResult> ExecuteUntrackedAsync<TResult>(
        StepSlot slot,
        Func<CancellationToken, Task<TResult>> action,
        RetryBudget? budget,
        Func<Exception, bool>? shouldRetry,
        JournalFormat? format,
        CancellationToken cancellationToken)
    {
        // The action stops with the run as well as with the token of the step, so a workflow that
        // passes no token to a step can still be stopped.
        using var stepCancellation = CancellationTokenSource.CreateLinkedTokenSource(runCancellationToken, cancellationToken);
        var startedAt = timeProvider.GetUtcNow();
        string resultJson;

        try
        {
            TResult result;
            if (budget is null)
            {
                result = await action(stepCancellation.Token);
            }
            else
            {
                var pipeline = RetryPipelines.Create(budget, timeProvider, shouldRetry ?? (_ => true), logger, $"step '{slot.Name}' of run {RunId}");
                result = await pipeline.ExecuteAsync(async token => await WaitForCallAsync(action(token), token), stepCancellation.Token);
            }

            // Inside the try, because a result that cannot be stored fails the step the same way on
            // every attempt.
            resultJson = JournalSerializer.Serialize(result, format);
        }
        catch (Exception exception) when (IsCutOff())
        {
            // The host is stopping, and an error during a shutdown is often caused by the shutdown
            // itself: a closed socket, a disposed client. The same holds for a machine that was
            // suspended past the end of its lease. It says nothing about the step, so the step is
            // not recorded and runs again on resume.
            throw new OperationCanceledException(
                $"The host stopped, or its lease on the run ended, while step '{slot.Name}' of run {RunId} ran; the step runs again on resume.",
                exception,
                runCancellationToken);
        }
        catch (Exception exception)
        {
            // The failure goes into the journal, so a resumed run gets the same StepFailedException
            // instead of running the step again. CancellationToken.None, because the record must
            // be written even when the host is stopping.
            var error = RecordedError.From(exception);
            var failed = new StepRecord { RunId = RunId, Sequence = slot.Sequence, Name = slot.Name, Status = StepStatus.Failed, Error = error, StartedAt = startedAt, CompletedAt = timeProvider.GetUtcNow() };
            await JournalWriter.WriteAsync(() => journal.AppendStepAsync(failed, fencingToken, CancellationToken.None), $"the failure of step '{slot.Name}' of run {RunId}");
            throw new StepFailedException(slot.Name, error, exception);
        }

        // CancellationToken.None, because a step that finished must be recorded even when the host
        // is stopping; otherwise it would run again on resume.
        var completed = new StepRecord { RunId = RunId, Sequence = slot.Sequence, Name = slot.Name, Status = StepStatus.Completed, ResultJson = resultJson, StartedAt = startedAt, CompletedAt = timeProvider.GetUtcNow() };
        await JournalWriter.WriteAsync(() => journal.AppendStepAsync(completed, fencingToken, CancellationToken.None), $"step '{slot.Name}' of run {RunId}");

        // The step returns the result as the journal reads it back, so the workflow sees the same
        // values and types on the first attempt as on a replay. Read after the record, because the
        // work is done: a result that cannot be read back is a mistake in its type, so the run stays
        // running with the result in the journal and goes on once the type is fixed.
        return JournalSerializer.Deserialize<TResult>(resultJson, $"step '{slot.Name}' of run {RunId}", format);
    }

    // Calls a tool that is not safe to retry. The started record goes into the journal before the
    // call, so a resumed run can tell an interrupted call from one that never started, and a call
    // whose outcome is unknown is settled without being made again.
    private async Task<TOutput> CallUnsafeToolAsync<TInput, TOutput>(StepSlot slot, ITool<TInput, TOutput> tool, TInput input, CancellationToken cancellationToken)
    {
        var call = CreateCall(slot.Name, attempt: 1);

        switch (slot.Recorded)
        {
            case { Status: StepStatus.Started } started:
                // The host stopped in the middle of the call on an earlier attempt, or the store
                // failed to record its outcome; either way the call may have taken effect. The
                // settling is work of its own, so it gets a span.
                var interrupted = new RecordedError(typeof(OperationCanceledException).FullName!, "The call was interrupted before its outcome was recorded.");
                return await TrackStepAsync(slot, StepKind.ToolCall(tool), () => SettleUnknownOutcomeAsync(slot, tool, input, call, started.StartedAt, interrupted, callException: null));
            case { } recorded:
                return Replay<TOutput>(recorded);
        }

        ThrowIfCutOff();
        JournalSerializer.EnsureEveryFieldIsWritten<TOutput>($"Step '{slot.Name}' of run {RunId}");

        return await TrackStepAsync(slot, StepKind.ToolCall(tool), () => CallUnsafeToolOnceAsync(slot, tool, input, call, cancellationToken));
    }

    // The one call of a tool that is not safe to retry, after its started record.
    private async Task<TOutput> CallUnsafeToolOnceAsync<TInput, TOutput>(StepSlot slot, ITool<TInput, TOutput> tool, TInput input, ToolCall call, CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var startedRecord = new StepRecord { RunId = RunId, Sequence = slot.Sequence, Name = slot.Name, Status = StepStatus.Started, StartedAt = startedAt, OutputType = JournalSerializer.TypeName<TOutput>() };
        await JournalWriter.WriteAsync(() => journal.AppendStepAsync(startedRecord, fencingToken, CancellationToken.None), $"the start of step '{slot.Name}' of run {RunId}");

        // The record passes the fencing token also when the lease is over and nobody claimed the run
        // yet, so the clock is read once more after the write. Outside the try, because the call was
        // certainly not made here and its outcome is not unknown to this host; the next host finds
        // the started record and settles it as an interrupted call.
        keeper.ThrowIfEnded();

        using var stepCancellation = CancellationTokenSource.CreateLinkedTokenSource(runCancellationToken, cancellationToken);
        TOutput output;

        try
        {
            // One attempt, with the timeout of the budget; the policy allows no retry.
            var pipeline = RetryPipelines.Create(tool.Policy.Budget, timeProvider, _ => false, logger, $"step '{slot.Name}' of run {RunId}");
            output = await pipeline.ExecuteAsync(async token => await WaitForCallAsync(tool.InvokeAsync(input, call, token), token), stepCancellation.Token);
        }
        catch (ToolRejectedException exception)
        {
            // The target answered that the call did nothing, so the failure is certain, even while
            // the host stops.
            var error = RecordedError.From(exception);
            await CompleteAsync<TOutput>(slot, StepStatus.Failed, resultJson: null, error, startedAt);
            throw new StepFailedException(slot.Name, error, exception);
        }
        catch (Exception exception) when (IsCutOff())
        {
            // The host stopped, or its lease ended, in the middle of the call. The started record
            // stays, so the resume settles the outcome instead of calling the tool again.
            throw new OperationCanceledException(
                $"The host stopped, or its lease on the run ended, while step '{slot.Name}' of run {RunId} called its tool; the resume settles the outcome without calling the tool again.",
                exception,
                runCancellationToken);
        }
        catch (Exception exception)
        {
            // A timeout or any other error does not tell whether the call took effect.
            return await SettleUnknownOutcomeAsync(slot, tool, input, call, startedAt, RecordedError.From(exception), exception);
        }

        return await CompleteWithOutputAsync(slot, output, startedAt);
    }

    // Settles a call whose outcome is unknown without making it again: a checkable tool is checked,
    // and any other tool stops the run with an unknown outcome.
    private async Task<TOutput> SettleUnknownOutcomeAsync<TInput, TOutput>(
        StepSlot slot,
        ITool<TInput, TOutput> tool,
        TInput input,
        ToolCall call,
        DateTimeOffset startedAt,
        RecordedError callError,
        Exception? callException)
    {
        if (tool.Policy.Safety is not ToolSafety.Checkable || tool is not ICheckableTool<TInput, TOutput> checkableTool)
        {
            return await StopWithUnknownOutcomeAsync<TOutput>(slot, callError, startedAt, callException);
        }

        ThrowIfCutOff();

        ToolCheck<TOutput>? check;

        try
        {
            // A check is a read, so every failure of it is retried within the check budget. It runs
            // on the token of the run only: the token of the step may have ended the call, but a call
            // that may have taken effect must be settled while the host still runs.
            var pipeline = RetryPipelines.Create(tool.Policy.CheckBudget, timeProvider, _ => true, logger, $"the check of step '{slot.Name}' of run {RunId}");
            check = await pipeline.ExecuteAsync(async token => await WaitForCallAsync(checkableTool.CheckAsync(input, call, token), token), runCancellationToken);
        }
        catch (Exception exception) when (IsCutOff())
        {
            // The started record stays, so the resume checks again.
            throw new OperationCanceledException(
                $"The host stopped, or its lease on the run ended, while step '{slot.Name}' of run {RunId} was checked; the resume checks again.",
                exception,
                runCancellationToken);
        }
        catch (Exception exception)
        {
            var checkFailed = callError with { Message = $"{callError.Message} The check failed as well: {exception.Message}" };
            return await StopWithUnknownOutcomeAsync<TOutput>(slot, checkFailed, startedAt, exception);
        }

        switch (check)
        {
            case ToolCheck<TOutput>.Done done:
                logger.LogInformation("The check of step {StepName} of run {RunId} found that the call took effect.", slot.Name, RunId);
                return await CompleteWithOutputAsync(slot, done.Output, startedAt);
            case ToolCheck<TOutput>.NotDone:
                // The workflow decides whether to call again, under another step name, because the
                // first request could still be on its way to the target.
                var notDone = callError with { Message = $"{callError.Message} The check found that the call did not take effect." };
                await CompleteAsync<TOutput>(slot, StepStatus.Failed, resultJson: null, notDone, startedAt);
                throw new StepFailedException(slot.Name, notDone, callException);
            default:
                var cannotTell = callError with { Message = $"{callError.Message} The check could not tell whether the call took effect." };
                return await StopWithUnknownOutcomeAsync<TOutput>(slot, cannotTell, startedAt, callException);
        }
    }

    private async Task<TOutput> StopWithUnknownOutcomeAsync<TOutput>(StepSlot slot, RecordedError error, DateTimeOffset startedAt, Exception? exception)
    {
        await CompleteAsync<TOutput>(slot, StepStatus.OutcomeUnknown, resultJson: null, error, startedAt);
        throw RememberUnknownOutcome(new ToolOutcomeUnknownException(slot.Name, error, exception));
    }

    private async Task<TOutput> CompleteWithOutputAsync<TOutput>(StepSlot slot, TOutput output, DateTimeOffset startedAt)
    {
        string outputJson;
        try
        {
            outputJson = JournalSerializer.Serialize(output);
        }
        catch (Exception exception)
        {
            // The call took effect, but its output cannot be stored, so the journal cannot say what
            // the call did. A failed step would invite another call, so the run stops with an
            // unknown outcome instead, and a person settles it.
            var error = RecordedError.From(exception) with { Message = $"The call took effect, but its output cannot be stored: {exception.Message}" };
            return await StopWithUnknownOutcomeAsync<TOutput>(slot, error, startedAt, exception);
        }

        await CompleteAsync<TOutput>(slot, StepStatus.Completed, outputJson, error: null, startedAt);

        // The output as the journal reads it back, as for every step. One that cannot be read back is
        // no unknown outcome: the call took effect and the journal says what it did. The run stays
        // running, never calls the tool again, and goes on once the output type can read the record.
        return JournalSerializer.Deserialize<TOutput>(outputJson, $"the output of step '{slot.Name}' of run {RunId}");
    }

    // CancellationToken.None, because the outcome of a call must be recorded even when the host is
    // stopping. A store that fails here leaves the started record, so the resume settles the
    // outcome by the rules of the tool. The outcome keeps the output type of the started record, so
    // a settlement of an unknown outcome can be checked against it.
    private Task CompleteAsync<TOutput>(StepSlot slot, StepStatus status, string? resultJson, RecordedError? error, DateTimeOffset startedAt)
    {
        var step = new StepRecord
        {
            RunId = RunId,
            Sequence = slot.Sequence,
            Name = slot.Name,
            Status = status,
            ResultJson = resultJson,
            Error = error,
            StartedAt = startedAt,
            CompletedAt = timeProvider.GetUtcNow(),
            OutputType = JournalSerializer.TypeName<TOutput>()
        };

        return JournalWriter.WriteAsync(() => journal.CompleteStepAsync(step, fencingToken, CancellationToken.None), $"the outcome of step '{slot.Name}' of run {RunId}");
    }

    private TResult Replay<TResult>(StepRecord recorded, JournalFormat? format = null)
    {
        var error = recorded.Error ?? new RecordedError("Unknown", "The step has no recorded error.");

        return recorded.Status switch
        {
            StepStatus.Completed => JournalSerializer.Deserialize<TResult>(recorded.ResultJson, $"step '{recorded.Name}' of run {RunId}", format),
            StepStatus.Failed => throw new StepFailedException(recorded.Name, error),
            StepStatus.OutcomeUnknown => throw RememberUnknownOutcome(new ToolOutcomeUnknownException(recorded.Name, error)),
            _ => throw new AgentLedgerException(
                ErrorCodes.UnexpectedStepState,
                $"Step '{recorded.Name}' of run {RunId} is {recorded.Status} in the journal, but the code calls it as a step that writes no started record.")
        };
    }

    // The step goes into the journal with the request and the deadline, and the run stops until a
    // person decides; the deadline is recorded now, so it does not move on a resume.
    private async Task<ApprovalDecision> StartWaitingAsync(StepSlot slot, string request, TimeSpan expiresAfter)
    {
        ThrowIfCutOff();

        var now = timeProvider.GetUtcNow();
        var waiting = new StepRecord
        {
            RunId = RunId,
            Sequence = slot.Sequence,
            Name = slot.Name,
            Status = StepStatus.Waiting,
            Request = request,
            StartedAt = now,
            WaitUntil = now + expiresAfter
        };
        await JournalWriter.WriteAsync(() => journal.AppendStepAsync(waiting, fencingToken, CancellationToken.None), $"the approval '{slot.Name}' of run {RunId}");

        throw Suspend(slot.Name, now + expiresAfter);
    }

    // Whether this host may no longer work on the run: it is stopping, or its lease ended. The lease
    // is judged by the clock as well, because after a pause of the process an error can arrive before
    // the token is cancelled.
    private bool IsCutOff()
    {
        return runCancellationToken.IsCancellationRequested || keeper.HasEnded();
    }

    private void ThrowIfCutOff()
    {
        runCancellationToken.ThrowIfCancellationRequested();
        keeper.ThrowIfEnded();
    }

    // Runs a check that comes before the step takes a position. A mistake it finds in a tool or a
    // chat client needs new code, so the run stays running even when the workflow catches it.
    private void RememberingAStop(Action check)
    {
        try
        {
            check();
        }
        catch (AgentLedgerException exception)
        {
            Stop ??= exception;
            throw;
        }
    }

    private WorkflowSuspendedException Suspend(string stepName, DateTimeOffset waitUntil)
    {
        var suspension = new WorkflowSuspendedException(stepName, waitUntil);
        Suspension ??= suspension;

        return suspension;
    }

    private ToolOutcomeUnknownException RememberUnknownOutcome(ToolOutcomeUnknownException exception)
    {
        UnknownOutcome ??= exception;

        return exception;
    }

    private ToolCall CreateCall(string stepName, int attempt)
    {
        return new ToolCall(RunId, stepName, $"{RunId}:{stepName}", attempt);
    }

    private string NextStepName(string name)
    {
        var occurrence = _occurrences.GetValueOrDefault(name) + 1;
        _occurrences[name] = occurrence;

        return occurrence == 1 ? name : $"{name}#{occurrence}";
    }

    // The place of one step in the run: its position, its name with the number of a repeat, and the
    // record the journal holds for it already, if any.
    private readonly record struct StepSlot(int Sequence, string Name, StepRecord? Recorded);

    // What a step does, for its span and its metrics: a plain step, a model call, an approval, or a
    // tool call with the name and the safety of its tool.
    private readonly record struct StepKind(string Name, (string Name, ToolSafety Safety)? Tool = null)
    {
        public static StepKind Step { get; } = new(RunTelemetry.KindStep);

        public static StepKind Model { get; } = new(RunTelemetry.KindModel);

        public static StepKind Approval { get; } = new(RunTelemetry.KindApproval);

        public static StepKind ToolCall<TInput, TOutput>(ITool<TInput, TOutput> tool)
        {
            return new StepKind(RunTelemetry.KindTool, (tool.Name, tool.Policy.Safety));
        }
    }
}
