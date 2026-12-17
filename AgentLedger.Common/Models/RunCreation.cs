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
    public sealed record Created : RunCreation;

    /// <summary>
    /// The store holds a run with the same id already; that run and its lease are unchanged.
    /// </summary>
    public sealed record AlreadyExists : RunCreation;
}
