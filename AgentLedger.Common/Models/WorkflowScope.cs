namespace AgentLedger.Common.Models;

/// <summary>
/// A workflow created for one execution of a run, together with whatever must be disposed once the
/// execution ends.
/// </summary>
/// <remarks>
/// In a host, that is the service scope the workflow and its dependencies were created in, so a
/// workflow can depend on scoped services such as a <c>DbContext</c>, and its disposable
/// dependencies are disposed after every execution instead of piling up in the root container.
/// </remarks>
/// <param name="workflow">An object that implements <see cref="Abstractions.IWorkflow{TInput, TOutput}"/>.</param>
/// <param name="lifetime">Disposed together with this scope; <c>null</c> when nothing needs to be disposed.</param>
public sealed class WorkflowScope(object workflow, IAsyncDisposable? lifetime = null) : IAsyncDisposable
{
    /// <summary>
    /// The workflow; an object that implements <see cref="Abstractions.IWorkflow{TInput, TOutput}"/>.
    /// </summary>
    public object Workflow { get; } = workflow ?? throw new ArgumentNullException(nameof(workflow));

    public ValueTask DisposeAsync()
    {
        return lifetime?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
