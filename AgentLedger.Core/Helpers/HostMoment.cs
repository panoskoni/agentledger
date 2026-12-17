namespace AgentLedger.Core.Helpers;

/// <summary>
/// A moment on both clocks of this host, to measure how long ago it was.
/// </summary>
/// <remarks>
/// Neither clock is enough alone. The time of day can be set back, which would make a lease look
/// younger than it is, and the timestamp does not count the time a machine was suspended on every
/// operating system, so a host that wakes up would still believe in a lease that ended long ago.
/// </remarks>
/// <param name="Timestamp">The timestamp of the clock, which only moves forward.</param>
/// <param name="TimeOfDay">The time of day.</param>
internal sealed record HostMoment(long Timestamp, DateTimeOffset TimeOfDay)
{
    public static HostMoment Now(TimeProvider timeProvider)
    {
        return new HostMoment(timeProvider.GetTimestamp(), timeProvider.GetUtcNow());
    }

    /// <summary>
    /// The time since this moment, by the clock that says more.
    /// </summary>
    public TimeSpan Elapsed(TimeProvider timeProvider)
    {
        var byTimestamp = timeProvider.GetElapsedTime(Timestamp);
        var byTimeOfDay = timeProvider.GetUtcNow() - TimeOfDay;

        return byTimestamp > byTimeOfDay ? byTimestamp : byTimeOfDay;
    }
}
