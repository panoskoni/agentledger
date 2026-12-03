using System.Collections.Concurrent;
using AgentLedger.Common.Abstractions;

namespace AgentLedger.Core.IntegrationTests.Workflows;

/// <summary>
/// Runs as many steps as its input says, each a little slow, and logs every execution of a step
/// body per run and per step, so a test with many runs on many hosts can prove that every body ran
/// exactly once.
/// </summary>
public sealed class LoggingWorkflow(LoggingWorkflow.ExecutionLog log) : IWorkflow<int, int>
{
    public const string WorkflowName = "logging";

    public string Name => WorkflowName;

    public async Task<int> RunAsync(IWorkflowContext context, int input, CancellationToken cancellationToken = default)
    {
        var total = 0;
        for (var index = 0; index < input; index++)
        {
            var stepIndex = index;
            total += await context.StepAsync($"step-{stepIndex}", async token =>
            {
                log.Record(context.RunId, stepIndex);

                // Slow enough that hosts overlap, so a run executed twice at once would show.
                await Task.Delay(TimeSpan.FromMilliseconds(20), token);
                return stepIndex + 1;
            }, cancellationToken);
        }

        return total;
    }

    /// <summary>
    /// The executions of every step body, shared by all hosts of a test.
    /// </summary>
    public sealed class ExecutionLog
    {
        private readonly ConcurrentDictionary<(Guid RunId, int Step), int> _executions = new();

        public void Record(Guid runId, int step)
        {
            _executions.AddOrUpdate((runId, step), 1, (_, count) => count + 1);
        }

        public int CountOf(Guid runId, int step)
        {
            return _executions.GetValueOrDefault((runId, step));
        }
    }
}
