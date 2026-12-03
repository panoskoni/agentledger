using System.Collections.Concurrent;

namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// Counts how often the body of each step ran, across every attempt of a run.
/// </summary>
public sealed class StepCounter
{
    private readonly ConcurrentDictionary<int, int> _counts = new();

    public void Increment(int stepIndex)
    {
        _counts.AddOrUpdate(stepIndex, 1, (_, count) => count + 1);
    }

    public int CountOf(int stepIndex)
    {
        return _counts.GetValueOrDefault(stepIndex);
    }
}
