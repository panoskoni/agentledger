namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// Stops the host once, right before the body of one step runs, the way a deployment or a crash
/// stops a run between two steps.
/// </summary>
/// <remarks>
/// Pass <see cref="HostStopping"/> to the runner; the plan cancels it and throws, so the step is
/// not recorded and its body does not run.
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
