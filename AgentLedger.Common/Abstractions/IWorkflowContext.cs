using AgentLedger.Common.Models;
using Microsoft.Extensions.AI;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// The journal of one run, as a workflow sees it.
/// </summary>
public interface IWorkflowContext
{
    /// <summary>
    /// The id of the run.
    /// </summary>
    Guid RunId { get; }

    /// <summary>
    /// Runs a step, or returns its recorded result when the run already finished it.
    /// </summary>
    /// <remarks>
    /// - The name identifies the step in the journal. A name used again in the same run is
    ///   recorded as <c>name#2</c>, <c>name#3</c> and so on, so loops need no extra work.
    /// - On resume, the steps must come in the same order with the same names; otherwise the resume
    ///   stops with <c>AGLC0201-01</c> and the run stays running, because the code changed after
    ///   the run started.
    /// - The result is stored as JSON, and the step returns it as the journal reads it back, on the
    ///   first attempt as well. A result that does not match its type fails with <c>AGLC0202-01</c>,
    ///   for example when a property was renamed or removed while the run was unfinished. The run stays
    ///   running with the result in its journal and goes on once the type can read it.
    /// - JSON leaves out public fields, so a step that returns a value tuple or another type with such
    ///   fields fails with <c>AGLC0202-01</c> before its action runs. Return a type with properties.
    /// - A step whose action throws is recorded as failed and throws
    ///   <see cref="Exceptions.StepFailedException"/>, on the first attempt and on every replay. A
    ///   workflow may catch it and go on; one that does not fails with the error of the step.
    /// - A step whose host stops in the middle may run again on resume. Calls that must not run
    ///   twice get their own rules with tool safety.
    /// </remarks>
    /// <param name="name">The step name; it must not contain <c>#</c> or start with <c>agentledger:</c>.</param>
    /// <param name="action">The work of the step.</param>
    /// <param name="cancellationToken">
    /// Stops the step, in addition to the token of the run, which the action always gets as well.
    /// Once the token of the run is cancelled the host is stopping: no new step starts, and a step
    /// that throws meanwhile is not recorded and runs again on resume. A step stopped only by this
    /// token fails like any other step.
    /// </param>
    /// <returns>The result of the step, from the action or from the journal.</returns>
    Task<TResult> StepAsync<TResult>(string name, Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a step without a result, or skips it when the run already finished it.
    /// </summary>
    /// <remarks>
    /// The same rules apply as for <see cref="StepAsync{TResult}"/>.
    /// </remarks>
    Task StepAsync(string name, Func<CancellationToken, Task> action, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the current time, recorded as a step, so a resumed run sees the same time as the
    /// first attempt.
    /// </summary>
    Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a new version 7 GUID, recorded as a step, so a resumed run sees the same id as the
    /// first attempt.
    /// </summary>
    Task<Guid> NewIdAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Calls a tool in a step named after the tool, or returns its recorded output when the run
    /// already finished the step.
    /// </summary>
    /// <remarks>
    /// The same rules apply as for <see cref="CallToolAsync{TInput, TOutput}(string, ITool{TInput, TOutput}, TInput, CancellationToken)"/>.
    /// </remarks>
    Task<TOutput> CallToolAsync<TInput, TOutput>(ITool<TInput, TOutput> tool, TInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calls a tool in a named step, by the safety of the tool, or returns its recorded output when
    /// the run already finished the step.
    /// </summary>
    /// <remarks>
    /// - <see cref="Models.ToolSafety.SafeToRetry"/>: a failed call is retried within the budget of
    ///   the tool, and the step fails with <see cref="Exceptions.StepFailedException"/> once the
    ///   budget is spent.
    /// - <see cref="Models.ToolSafety.NeverRetried"/> and <see cref="Models.ToolSafety.Checkable"/>:
    ///   a started record goes into the journal before the one call. A call that ends without an
    ///   answer, by a timeout, an error or a host that stops in the middle, is never made again: a
    ///   checkable tool is checked, and an outcome that stays unknown throws
    ///   <see cref="Exceptions.ToolOutcomeUnknownException"/>, which stops the run.
    /// - <see cref="Exceptions.ToolRejectedException"/> from the tool fails the step at once, without
    ///   a retry or a check.
    /// - An output that cannot be read back fails with <c>AGLC0202-01</c>, as the result of any step.
    ///   It is in the journal then, so the outcome is known and the tool is not called again. A tool
    ///   whose output type has public fields that JSON leaves out is not called at all.
    /// - The idempotency key of the call is <c>{runId}:{stepName}</c>, the same on every attempt.
    /// - A policy that cannot be applied fails with <c>AGLC0401-01</c> or <c>AGLC0401-02</c>
    ///   before the step starts.
    /// </remarks>
    /// <param name="name">The step name; it must not contain <c>#</c> or start with <c>agentledger:</c>.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="input">The input of the call; it is not stored.</param>
    /// <param name="cancellationToken">Stops the call, in addition to the token of the run.</param>
    /// <returns>The output of the tool, from the call, the check or the journal.</returns>
    Task<TOutput> CallToolAsync<TInput, TOutput>(string name, ITool<TInput, TOutput> tool, TInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends messages to a model in a named step, or returns the recorded response when the run
    /// already finished the step, so a resumed run never sends the prompt of a finished step again.
    /// </summary>
    /// <remarks>
    /// - A model call is safe to retry: a failed call is retried within the budget, by default
    ///   <see cref="Models.RetryBudget.ModelCall"/>, and the step fails with
    ///   <see cref="Exceptions.StepFailedException"/> once the budget is spent. An
    ///   <see cref="HttpRequestException"/> with a 4xx status is not retried, except 408 and 429,
    ///   because the provider answers it the same way every time.
    /// - Only the response is stored, with the JSON options of Microsoft.Extensions.AI; the messages
    ///   are not, because the code builds them the same way on every attempt. The response comes
    ///   back as the journal reads it, also on the first attempt, so the arguments of a tool request
    ///   are JSON elements every time. A response with a content type of its own, which those
    ///   options do not know, cannot be stored, and the step fails.
    /// - The chat client must not invoke functions itself. Run each tool call the model asks for with
    ///   <see cref="CallToolAsync{TInput, TOutput}(string, ITool{TInput, TOutput}, TInput, CancellationToken)"/>,
    ///   so it gets its own step and the rules of its safety. A client with
    ///   <c>FunctionInvokingChatClient</c> fails with <c>AGLC0402-01</c> before the call, and a
    ///   response with function results fails the step.
    /// </remarks>
    /// <param name="name">The step name; it must not contain <c>#</c> or start with <c>agentledger:</c>.</param>
    /// <param name="chatClient">The client of the model, without function invocation.</param>
    /// <param name="messages">The messages to send; copied once, so every attempt sends the same.</param>
    /// <param name="options">The options of the request.</param>
    /// <param name="budget">The retry budget; <c>null</c> for <see cref="Models.RetryBudget.ModelCall"/>.</param>
    /// <param name="cancellationToken">Stops the call, in addition to the token of the run.</param>
    /// <returns>The response of the model, from the call or from the journal.</returns>
    Task<ChatResponse> CallModelAsync(
        string name,
        IChatClient chatClient,
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        RetryBudget? budget = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits for a person to approve or reject a step, or returns the recorded decision when the
    /// run already has it.
    /// </summary>
    /// <remarks>
    /// - On the first attempt, the step is stored with the request and a deadline, and the run
    ///   stops with the status <c>Waiting</c> through <see cref="Exceptions.WorkflowSuspendedException"/>;
    ///   it holds no lease and no thread while it waits.
    /// - <c>IWorkflowRunner.DecideAsync</c> records the decision and sets the run running again;
    ///   the resumed workflow gets the decision from this step and goes on.
    /// - When the deadline passes without a decision, the run ends with the status <c>Expired</c>,
    ///   and the workflow does not go on. The deadline is recorded on the first attempt, so it does
    ///   not move on a resume.
    /// </remarks>
    /// <param name="name">The step name; it must not contain <c>#</c> or start with <c>agentledger:</c>.</param>
    /// <param name="request">What the person is asked to approve, as the person reads it; stored with the step.</param>
    /// <param name="expiresAfter">How long the person has; there is no default, because it depends on the decision.</param>
    /// <param name="cancellationToken">Stops the step, in addition to the token of the run.</param>
    /// <returns>The decision of the person.</returns>
    Task<ApprovalDecision> WaitForApprovalAsync(string name, string request, TimeSpan expiresAfter, CancellationToken cancellationToken = default);
}
