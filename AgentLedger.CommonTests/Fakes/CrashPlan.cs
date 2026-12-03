namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// Stops the host once, at the start of the body of one step, the way a deployment stops a run
/// that is still working.
/// </summary>
/// <remarks>
/// - Pass <see cref="HostStopping"/> to the runner; the plan cancels it and throws, so the step is
///   not recorded and the rest of its body does not run.
/// - The stop is cooperative. A process that dies between the body of a step and its record is
///   simulated with <see cref="FaultyJournalStore"/> instead, which loses the record.
/// </remarks>
public sealed class CrashPlan(int? crashBeforeStep) : IDisposable
{
    private readonly CancellationTokenSource _host = new();
    private int? _crashBeforeStep = crashBeforeStep;

    public static CrashPlan Never => new(crashBeforeStep: null);

    public CancellationToken HostStopping => _host.Token;

    public void CrashIfDue(int stepIndex, CancellationToken cancellationToken)
    {
        if (stepIndex != _crashBeforeStep)
        {
            return;
        }

        _crashBeforeStep = null;
        _host.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        _host.Dispose();
    }
}
