namespace AgentLedger.Hosting.Options;

/// <summary>
/// How often the background resumer looks for runs, and how many it executes at once.
/// </summary>
/// <remarks>
/// A host sets them with <c>services.Configure&lt;ResumerOptions&gt;(...)</c>, from a configuration
/// section or in code. The values are checked and read once, when the host starts.
/// </remarks>
public sealed class ResumerOptions
{
    /// <summary>
    /// The wait between two looks for unfinished runs. 10 seconds by default.
    /// </summary>
    // 10 seconds: a run whose host crashed waits for its lease to expire anyway, 30 seconds by
    // default, so a shorter interval would only add queries; a longer one would make an approved
    // or enqueued run wait noticeably.
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The most runs one look claims. 10 by default.
    /// </summary>
    // A small batch, so one host does not claim the whole backlog while other hosts are idle.
    public int MaxRunsPerPoll { get; set; } = 10;

    /// <summary>
    /// The most runs this host executes at once. 4 by default.
    /// </summary>
    // Runs spend most of their time waiting on models and tools, so a handful at once keeps a host
    // busy without starving the requests it serves.
    public int MaxConcurrentRuns { get; set; } = 4;
}
