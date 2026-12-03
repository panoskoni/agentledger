namespace AgentLedger.Common.Abstractions;

/// <summary>
/// Finds the workflow that a stored run belongs to, so the run can be resumed.
/// </summary>
public interface IWorkflowCatalog
{
    /// <summary>
    /// Returns an instance of the workflow registered under <paramref name="name"/>, or <c>null</c>
    /// when no workflow has the name.
    /// </summary>
    /// <returns>An object that implements <see cref="IWorkflow{TInput, TOutput}"/>.</returns>
    object? FindWorkflow(string name);
}
