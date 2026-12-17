using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;

namespace AgentLedger.Core.Helpers;

/// <summary>
/// Finds the <see cref="IWorkflow{TInput, TOutput}"/> interface of a workflow class.
/// </summary>
/// <remarks>
/// AgentLedger.Hosting compiles this file as well, so it may use nothing but AgentLedger.Common.
/// </remarks>
internal static class WorkflowTypes
{
    /// <summary>
    /// Returns the one <see cref="IWorkflow{TInput, TOutput}"/> interface the class implements.
    /// </summary>
    /// <remarks>
    /// A run stores one input and one output, so a class that implements the interface twice could
    /// be resumed through the wrong one; it is rejected like a class that implements none.
    /// </remarks>
    /// <exception cref="AgentLedgerException"><c>AGLC0101-02</c> when the class does not implement the interface exactly once.</exception>
    public static Type GetWorkflowInterface(Type workflowType)
    {
        var workflowInterfaces = workflowType
            .GetInterfaces()
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IWorkflow<,>))
            .ToArray();

        return workflowInterfaces.Length switch
        {
            1 => workflowInterfaces[0],
            0 => throw new AgentLedgerException(
                ErrorCodes.WorkflowTypeInvalid,
                $"{workflowType.Name} is used as a workflow but does not implement IWorkflow<TInput, TOutput>."),
            _ => throw new AgentLedgerException(
                ErrorCodes.WorkflowTypeInvalid,
                $"{workflowType.Name} implements IWorkflow<TInput, TOutput> {workflowInterfaces.Length} times; a workflow implements it exactly once, so a resumed run knows its input and output types.")
        };
    }
}
