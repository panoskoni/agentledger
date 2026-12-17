using System.Diagnostics;
using System.Threading.Channels;
using OpenTelemetry;

namespace AgentLedger.Samples.FakePayments.Tests.Fixtures;

/// <summary>
/// Keeps the paths of the request spans of one trace, the way an exporter would get them. Spans of
/// other traces are left out, because the tests of the process that run at the same time share its
/// activity sources.
/// </summary>
internal sealed class RequestSpanRecorder : BaseProcessor<Activity>
{
    private readonly ActivityTraceId _traceId = ActivityTraceId.CreateRandom();
    private readonly Channel<string> _paths = Channel.CreateUnbounded<string>();

    /// <summary>
    /// The <c>traceparent</c> header that puts a request into the trace of this recorder.
    /// </summary>
    public string TraceParent => $"00-{_traceId}-{ActivitySpanId.CreateRandom()}-01";

    public override void OnEnd(Activity data)
    {
        if (data.TraceId == _traceId && data.Kind == ActivityKind.Server)
        {
            _paths.Writer.TryWrite((string?)data.GetTagItem("url.path") ?? string.Empty);
        }
    }

    /// <summary>
    /// Returns the path of the next request span; it waits, because a span ends just after its answer.
    /// </summary>
    public async Task<string> ReadPathAsync(CancellationToken cancellationToken)
    {
        return await _paths.Reader.ReadAsync(cancellationToken);
    }
}
