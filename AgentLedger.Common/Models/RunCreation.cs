namespace AgentLedger.Common.Models;

/// <summary>
/// What became of the creation of a run.
/// </summary>
public abstract record RunCreation
{
    private RunCreation()
    {
    }

    /// <summary>
    /// The run was stored.
    /// </summary>
    /// <param name="Lease">The lease the caller asked for, with the fencing token 1; <c>null</c> when it asked for none.</param>
    public sealed record Created(RunLease? Lease) : RunCreation;

    /// <summary>
    /// The store holds a run with the same id already; that run and its lease are unchanged.
    /// </summary>
    public sealed record AlreadyExists : RunCreation;
}
