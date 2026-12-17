using System.Collections.Concurrent;
using System.Diagnostics;
using AgentLedger.Common.Constants;

namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// Records the spans AgentLedger emits, so a test can check its traces.
/// </summary>
/// <remarks>
/// - A listener sees the spans of every test that runs at the same time, so a test starts its own
///   trace with <see cref="StartTrace"/> and reads back only the spans of that trace.
/// - Dispose the recorder at the end of the test, so its listener stops.
/// </remarks>
public sealed class SpanRecorder : IDisposable
{
    private const string TestSourceName = "AgentLedger.Tests";

    private static readonly ActivitySource s_testSource = new(TestSourceName);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;

    public SpanRecorder()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is AgentLedgerDiagnostics.ActivitySourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                // As an exporter does: a span that lost its recorded flag was taken back.
                if (activity.Recorded)
                {
                    _stopped.Enqueue(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>
    /// Starts a trace for the test; the spans AgentLedger starts while it is current belong to it.
    /// </summary>
    public Activity StartTrace()
    {
        return s_testSource.StartActivity("test")!;
    }

    /// <summary>
    /// The spans of AgentLedger that ended in the trace, in the order they ended.
    /// </summary>
    public IReadOnlyList<Activity> SpansOf(ActivityTraceId traceId)
    {
        return [.. _stopped.Where(activity => activity.TraceId == traceId && activity.Source.Name == AgentLedgerDiagnostics.ActivitySourceName)];
    }

    /// <summary>
    /// The spans of AgentLedger that ended for one run, in any trace; for a run that a resumer
    /// executes outside the trace of the test.
    /// </summary>
    public IReadOnlyList<Activity> SpansOfRun(Guid runId)
    {
        var tag = runId.ToString();

        return [.. _stopped.Where(activity => Equals(activity.GetTagItem("agentledger.run.id"), tag))];
    }

    public void Dispose()
    {
        _listener.Dispose();
    }
}
