namespace AgentLedger.Common.Abstractions;

/// <summary>
/// A workflow: an async method whose side effects run in journaled steps, so a run that stops
/// halfway resumes after its last recorded step.
/// </summary>
/// <typeparam name="TInput">The input of a run; stored as JSON in the journal.</typeparam>
/// <typeparam name="TOutput">The output of a run; stored as JSON in the journal.</typeparam>
public interface IWorkflow<TInput, TOutput>
{
    /// <summary>
    /// The name stored on every run of this workflow. A run is resumed by this name, so it must
    /// not change while runs are unfinished.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Runs the workflow.
    /// </summary>
    /// <remarks>
    /// - Every side effect runs inside a step of <paramref name="context"/>.
    /// - The code between steps must be deterministic: on resume the method runs again from the
    ///   start, and every finished step returns its recorded result. Use
    ///   <see cref="IWorkflowContext.GetUtcNowAsync"/> and <see cref="IWorkflowContext.NewIdAsync"/>
    ///   instead of the clock and new GUIDs.
    /// - Steps run one at a time: await each step before the next one starts.
    /// </remarks>
    Task<TOutput> RunAsync(IWorkflowContext context, TInput input, CancellationToken cancellationToken = default);
}
