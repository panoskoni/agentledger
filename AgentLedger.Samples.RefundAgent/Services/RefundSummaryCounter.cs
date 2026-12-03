using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;
using AgentLedger.Samples.RefundAgent.Stores;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// Counts the newest refunds of every owner by status, and keeps the counts for a few seconds.
/// </summary>
/// <remarks>
/// - A count reads up to <see cref="SampleSize"/> runs one by one, a database round trip each with
///   PostgreSQL, and the portal shows it to visitors who did not sign in; a burst of page loads
///   reuses one count instead of reading the runs again.
/// - Two requests that find the count stale at the same moment may both count; that costs a second
///   count, never a wrong one.
/// </remarks>
internal sealed class RefundSummaryCounter(IRefundRequestStore requests, IWorkflowRunner runner, TimeProvider timeProvider)
{
    /// <summary>
    /// The most refunds counted: only the newest ones are read.
    /// </summary>
    public const int SampleSize = 200;

    /// <summary>
    /// How long a count is reused.
    /// </summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(5);

    private volatile CountedSummary? _last;

    /// <summary>
    /// Returns the counts, from the last count when it is younger than <see cref="KeepFor"/>.
    /// </summary>
    public async Task<RefundSummaryResponse> CountAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        if (_last is { } last && now - last.CountedAt < KeepFor)
        {
            return last.Summary;
        }

        var recent = await requests.ListRecentAsync(SampleSize, cancellationToken);

        Dictionary<RunStatus, int> counts = [];
        foreach (var request in recent)
        {
            if (await runner.GetRunAsync(request.RunId, cancellationToken) is { } run)
            {
                counts[run.Status] = counts.GetValueOrDefault(run.Status) + 1;
            }
        }

        var summary = new RefundSummaryResponse(
            Total: counts.Values.Sum(),
            Running: counts.GetValueOrDefault(RunStatus.Running),
            Waiting: counts.GetValueOrDefault(RunStatus.Waiting),
            Completed: counts.GetValueOrDefault(RunStatus.Completed),
            Failed: counts.GetValueOrDefault(RunStatus.Failed),
            OutcomeUnknown: counts.GetValueOrDefault(RunStatus.OutcomeUnknown),
            Expired: counts.GetValueOrDefault(RunStatus.Expired),
            SampleSize: SampleSize);
        _last = new CountedSummary(summary, now);

        return summary;
    }

    private sealed record CountedSummary(RefundSummaryResponse Summary, DateTimeOffset CountedAt);
}
