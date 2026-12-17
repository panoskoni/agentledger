using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using AgentLedger.Core.Services;
using AgentLedger.Hosting.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentLedger.Hosting.Services;

/// <summary>
/// Picks up the runs that need a host, on a timer: runs whose host crashed, runs that were
/// enqueued, decided or settled, and waiting runs whose deadline passed.
/// </summary>
/// <remarks>
/// The store claims every run under a lease of this host, and the PostgreSQL store skips rows that
/// another host is claiming at the same moment, so two hosts never execute the same run.
/// </remarks>
internal sealed class WorkflowResumer(
    WorkflowRunner runner,
    IJournalStore journal,
    TimeProvider timeProvider,
    ResumerOptions options,
    ILogger<WorkflowResumer>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? NullLogger<WorkflowResumer>.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var slots = new SemaphoreSlim(options.MaxConcurrentRuns);
        List<Task> resumes = [];

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var freeSlots = Math.Min(slots.CurrentCount, options.MaxRunsPerPoll);
                if (freeSlots > 0)
                {
                    // Neither the claim nor the slots take the stopping token: a claim cancelled
                    // after its update committed, or a loop left halfway, would hold leases that
                    // nothing releases until they expire. Every claimed lease reaches ResumeAsync,
                    // which gives it back at once when the host is stopping. A claim that the
                    // database holds past the shutdown timeout of the host leaves its leases to
                    // expire, as after a crash.
                    //
                    // The moment before the claim goes with each lease, because the lease counts
                    // from there: a claim that the database answers late leaves less of it.
                    var askedAt = HostMoment.Now(timeProvider);
                    var leases = await journal.ClaimRunsAsync(runner.LeaseRequest, timeProvider.GetUtcNow(), freeSlots, CancellationToken.None);
                    foreach (var lease in leases)
                    {
                        // Never waits: the claim took at most as many runs as there are free slots.
                        await slots.WaitAsync(CancellationToken.None);
                        resumes.Add(ResumeAsync(lease, askedAt, slots, stoppingToken));
                    }
                }

                resumes.RemoveAll(resume => resume.IsCompleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // A store that fails for a moment is asked again at the next look.
                _logger.LogWarning(exception, "The resumer of {Owner} could not claim runs; it looks again in {PollInterval}.", runner.Owner, options.PollInterval);
            }

            try
            {
                await Task.Delay(options.PollInterval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        // The runs got the stopping token, so they stop at their next step and stay running for
        // the next host.
        await Task.WhenAll(resumes);
    }

    private async Task ResumeAsync(RunLease lease, HostMoment askedAt, SemaphoreSlim slots, CancellationToken stoppingToken)
    {
        try
        {
            await runner.ResumeClaimedAsync(lease, askedAt, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping; the run stays running for the next host.
        }
        catch (Exception exception)
        {
            // The run stays as the failure left it, for example running after a store that failed,
            // and is claimed again once its lease is free.
            _logger.LogWarning(exception, "The resumer of {Owner} could not resume run {RunId}; it is claimed again once its lease is free.", runner.Owner, lease.RunId);
        }
        finally
        {
            slots.Release();
        }
    }
}
