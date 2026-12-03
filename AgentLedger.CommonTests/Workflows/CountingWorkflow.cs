using AgentLedger.Common.Abstractions;
using AgentLedger.CommonTests.Fakes;

namespace AgentLedger.CommonTests.Workflows;

/// <summary>
/// Runs as many steps as its input says. Step n returns n + 1 and counts its body in the
/// <see cref="StepCounter"/>, so a test can check that every body ran exactly once.
/// </summary>
public sealed class CountingWorkflow(StepCounter counter, CrashPlan crashPlan) : IWorkflow<int, int>
{
    public const string WorkflowName = "counting";

    public string Name => WorkflowName;

    /// <summary>
    /// The id of the last run this instance executed, so a test can resume a run whose start was
    /// stopped before it returned the id.
    /// </summary>
    public Guid LastRunId { get; private set; }

    public async Task<int> RunAsync(IWorkflowContext context, int input, CancellationToken cancellationToken = default)
    {
        LastRunId = context.RunId;

        var total = 0;
        for (var index = 0; index < input; index++)
        {
            var stepIndex = index;
            total += await context.StepAsync(
                $"step-{stepIndex}",
                token =>
                {
                    crashPlan.CrashIfDue(stepIndex, token);
                    counter.Increment(stepIndex);
                    return Task.FromResult(stepIndex + 1);
                },
                cancellationToken);
        }

        return total;
    }
}
