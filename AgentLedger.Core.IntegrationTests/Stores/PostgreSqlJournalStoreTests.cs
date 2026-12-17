using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.IntegrationTests.Fixtures;
using AgentLedger.EntityFrameworkCore.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Core.IntegrationTests.Stores;

// The same rules as the in-memory store, against a real PostgreSQL database, where the atomic checks
// rest on row locks and on SKIP LOCKED instead of a lock in the process.
public sealed class PostgreSqlJournalStoreTests(PostgreSqlFixture fixture) : IAsyncDisposable
{
    private static readonly Guid s_runId = Guid.Parse("019c0a00-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_leaseDuration = TimeSpan.FromSeconds(30);

    private ServiceProvider? _provider;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region CreateRunAsync

    // Every field must come back as it went in, because the insert names its columns by hand. The
    // JSON must come back character for character, because a polymorphic value needs its type
    // marker first and jsonb would reorder it.
    [Fact]
    public async Task CreateRunAsync_GivenARun_ShouldReadItBackUnchanged()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        var run = CreateRun() with
        {
            InputJson = """{"$decision":"approved","DecidedBy":"alice@example.com","Comment":null}""",
            Status = RunStatus.Waiting,
            OutputJson = """{"b":1,"a":2}""",
            UpdatedAt = s_now.AddMinutes(1),
            Error = new RecordedError("System.TimeoutException", "The payment API did not answer in time."),
            WaitUntil = s_now.AddDays(1),
            TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"
        };

        // Act
        await sut.CreateRunAsync(run, cancellationToken: TestToken);

        // Assert
        (await sut.GetRunAsync(s_runId, TestToken)).ShouldBe(run);
    }

    // Npgsql writes only UTC times to a timestamp with time zone; a clock with another offset must
    // not fail the writes, and the times must come back as the same instants.
    [Fact]
    public async Task CreateRunAsync_GivenTimesWithAnOffset_ShouldStoreTheSameInstants()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        var paris = TimeSpan.FromHours(1);
        var run = CreateRun() with
        {
            Status = RunStatus.Waiting,
            CreatedAt = s_now.ToOffset(paris),
            UpdatedAt = s_now.ToOffset(paris),
            WaitUntil = s_now.AddHours(1).ToOffset(paris)
        };

        // Act
        await sut.CreateRunAsync(run, cancellationToken: TestToken);
        var lease = await sut.TryClaimRunAsync(s_runId, "host-a", s_now.ToOffset(paris), s_leaseDuration, TestToken);
        var stored = await sut.GetRunAsync(s_runId, TestToken);

        // Assert
        stored.ShouldBe(run);
        lease.ShouldNotBeNull().ExpiresAt.ShouldBe(s_now + s_leaseDuration);
    }

    // A caller that creates a run a second time must learn that it exists, and the first run must
    // stay as it is.
    [Fact]
    public async Task CreateRunAsync_GivenAnIdThatExists_ShouldSayItExistsAndChangeNothing()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        var first = await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);

        // Act
        var second = await sut.CreateRunAsync(CreateRun() with { InputJson = "5" }, cancellationToken: TestToken);

        // Assert
        first.ShouldBeOfType<RunCreation.Created>();
        second.ShouldBeOfType<RunCreation.AlreadyExists>();
        (await sut.GetRunAsync(s_runId, TestToken)).ShouldBe(CreateRun());
    }

    // Two hosts that create the same run at the same moment must not both believe it is theirs;
    // the database has to choose exactly one.
    [Fact]
    public async Task CreateRunAsync_GivenConcurrentCallersWithOneId_ShouldCreateTheRunOnce()
    {
        // Arrange
        var sut = await CreateStoreAsync();

        // Act
        var creations = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            Task.Run(() => sut.CreateRunAsync(CreateRun() with { InputJson = $"{index}" }, cancellationToken: TestToken), TestToken)));

        // Assert
        creations.Count(creation => creation is RunCreation.Created).ShouldBe(1);
        creations.Count(creation => creation is RunCreation.AlreadyExists).ShouldBe(7);
    }

    #endregion

    #region AppendStepAsync

    // Steps come back in their order, with every field as it went in.
    [Fact]
    public async Task AppendStepAsync_GivenStepsInOrder_ShouldReadThemBackInSequence()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var first = CreateStep(0, "look-up-order") with { OutputType = typeof(int).FullName };
        var second = CreateStep(1, "approve-refund") with { Status = StepStatus.Waiting, ResultJson = null, CompletedAt = null, WaitUntil = s_now.AddDays(1), Request = "Refund 25 EUR." };

        // Act
        await sut.AppendStepAsync(first, fencingToken: 0, TestToken);
        await sut.AppendStepAsync(second, fencingToken: 0, TestToken);

        // Assert
        (await sut.GetStepsAsync(s_runId, TestToken)).ShouldBe([first, second]);
    }

    // Two writers that believe they own the run must not both record a step at one position; the
    // database must let exactly one of them through, even when they write at the same moment.
    [Fact]
    public async Task AppendStepAsync_GivenConcurrentWritersAtOnePosition_ShouldLetExactlyOneWin()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() => TryAppendAsync(sut, $"writer-{index}"), TestToken)));

        // Assert
        results.Count(won => won).ShouldBe(1);
        (await sut.GetStepsAsync(s_runId, TestToken)).ShouldHaveSingleItem();
    }

    // A gap in the journal would make every later replay read the wrong step for a position.
    [Fact]
    public async Task AppendStepAsync_GivenAPositionAfterAGap_ShouldThrowStepOutOfOrder()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.AppendStepAsync(CreateStep(1, "second"), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepOutOfOrder);
    }

    // A step of a run that does not exist points to a bug in the caller.
    [Fact]
    public async Task AppendStepAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Arrange
        var sut = await CreateStoreAsync();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.AppendStepAsync(CreateStep(0, "first"), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    // A host whose lease was taken over, for example after a long pause, must not write to the run
    // any more, even if it does not know yet that it lost the lease.
    [Fact]
    public async Task AppendStepAsync_GivenAnOldFencingToken_ShouldThrowLeaseLost()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var oldLease = (await sut.TryClaimRunAsync(s_runId, "host-a", s_now, s_leaseDuration, TestToken)).ShouldNotBeNull();
        await sut.TryClaimRunAsync(s_runId, "host-b", s_now.AddSeconds(31), s_leaseDuration, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.AppendStepAsync(CreateStep(0, "first"), oldLease.FencingToken, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
    }

    #endregion

    #region UpdateRunAsync

    // The outcome of a run written under an old token would overwrite what the new host decided.
    [Fact]
    public async Task UpdateRunAsync_GivenAnOldFencingToken_ShouldThrowLeaseLostAndKeepTheRun()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await sut.TryClaimRunAsync(s_runId, "host-b", s_now, s_leaseDuration, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.UpdateRunAsync(CreateRun() with { Status = RunStatus.Failed }, fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        (await sut.GetRunAsync(s_runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    #endregion

    #region CompleteStepAsync

    // The outcome of a started call replaces its record at the same position, once.
    [Fact]
    public async Task CompleteStepAsync_GivenAStartedStep_ShouldReplaceItOnce()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await sut.AppendStepAsync(CreateStep(0, "charge-card") with { Status = StepStatus.Started, ResultJson = null, CompletedAt = null }, fencingToken: 0, TestToken);
        var completed = CreateStep(0, "charge-card");

        // Act
        await sut.CompleteStepAsync(completed, fencingToken: 0, TestToken);

        // Assert
        (await sut.GetStepsAsync(s_runId, TestToken)).ShouldHaveSingleItem().ShouldBe(completed);
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.CompleteStepAsync(completed, fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepNotStarted);
    }

    #endregion

    #region TryClaimRunAsync

    // A live lease keeps every other host away; once it expired, another host takes the run over
    // with a higher token.
    [Fact]
    public async Task TryClaimRunAsync_GivenALeaseThatExpires_ShouldRefuseThenClaimWithAHigherToken()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await sut.TryClaimRunAsync(s_runId, "host-a", s_now, s_leaseDuration, TestToken);

        // Act
        var whileLive = await sut.TryClaimRunAsync(s_runId, "host-b", s_now.AddSeconds(29), s_leaseDuration, TestToken);
        var afterExpiry = await sut.TryClaimRunAsync(s_runId, "host-b", s_now.AddSeconds(31), s_leaseDuration, TestToken);

        // Assert
        whileLive.ShouldBeNull();
        afterExpiry.ShouldNotBeNull().FencingToken.ShouldBe(2);
        afterExpiry.Owner.ShouldBe("host-b");
    }

    #endregion

    #region ClaimRunsAsync

    // The heart of issue #4: resumers on several hosts that claim at the same moment must never get
    // the same run, and together they must get all of them.
    [Fact]
    public async Task ClaimRunsAsync_GivenResumersClaimingAtTheSameMoment_ShouldNeverHandOutARunTwice()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        var runIds = Enumerable.Range(1, 20).Select(index => Guid.CreateVersion7(s_now.AddSeconds(index))).ToArray();
        foreach (var runId in runIds)
        {
            await sut.CreateRunAsync(CreateRun() with { RunId = runId }, cancellationToken: TestToken);
        }

        // Act
        var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
            Task.Run(() => sut.ClaimRunsAsync($"host-{index}", s_now, s_leaseDuration, maxCount: 10, TestToken), TestToken)));

        // Assert
        var claimedRunIds = claims.SelectMany(leases => leases).Select(lease => lease.RunId).ToArray();
        claimedRunIds.ShouldBeUnique();
        claimedRunIds.ShouldBe(runIds, ignoreOrder: true);
    }

    // A waiting run needs a host only once its deadline passed, to end it as expired.
    [Fact]
    public async Task ClaimRunsAsync_GivenAWaitingRun_ShouldClaimItOnlyAfterItsDeadline()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun() with { Status = RunStatus.Waiting, WaitUntil = s_now.AddHours(1) }, cancellationToken: TestToken);

        // Act
        var beforeTheDeadline = await sut.ClaimRunsAsync("host-a", s_now.AddMinutes(59), s_leaseDuration, maxCount: 10, TestToken);
        var afterTheDeadline = await sut.ClaimRunsAsync("host-a", s_now.AddHours(1), s_leaseDuration, maxCount: 10, TestToken);

        // Assert
        beforeTheDeadline.ShouldBeEmpty();
        afterTheDeadline.ShouldHaveSingleItem().RunId.ShouldBe(s_runId);
    }

    // A run that was claimed and given back, for example because it failed, must go behind the
    // runs that were not claimed since, or a run that fails on every resume would take every claim.
    [Fact]
    public async Task ClaimRunsAsync_GivenARunClaimedBefore_ShouldClaimItAfterTheOthers()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        var secondRunId = Guid.CreateVersion7(s_now.AddSeconds(1));
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await sut.CreateRunAsync(CreateRun() with { RunId = secondRunId, UpdatedAt = s_now.AddSeconds(1) }, cancellationToken: TestToken);
        var firstClaim = (await sut.ClaimRunsAsync("host-a", s_now.AddSeconds(10), s_leaseDuration, maxCount: 1, TestToken)).ShouldHaveSingleItem();
        await sut.ReleaseLeaseAsync(firstClaim, TestToken);

        // Act
        var secondClaim = await sut.ClaimRunsAsync("host-a", s_now.AddSeconds(11), s_leaseDuration, maxCount: 1, TestToken);

        // Assert
        firstClaim.RunId.ShouldBe(s_runId);
        secondClaim.ShouldHaveSingleItem().RunId.ShouldBe(secondRunId);
        (await sut.GetRunAsync(s_runId, TestToken)).ShouldNotBeNull().UpdatedAt.ShouldBe(s_now.AddSeconds(10));
    }

    #endregion

    #region RenewLeaseAsync

    // A host whose lease was taken over learns it at its next heartbeat; a host that still holds it
    // gets a later expiry.
    [Fact]
    public async Task RenewLeaseAsync_ShouldExtendACurrentLeaseAndRefuseATakenOne()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var lease = (await sut.TryClaimRunAsync(s_runId, "host-a", s_now, s_leaseDuration, TestToken)).ShouldNotBeNull();

        // Act
        var renewed = await sut.RenewLeaseAsync(lease, s_now.AddSeconds(10), s_leaseDuration, TestToken);
        await sut.TryClaimRunAsync(s_runId, "host-b", s_now.AddMinutes(5), s_leaseDuration, TestToken);
        var afterTakeover = await sut.RenewLeaseAsync(lease, s_now.AddMinutes(5), s_leaseDuration, TestToken);

        // Assert
        renewed.ShouldNotBeNull().ExpiresAt.ShouldBe(s_now.AddSeconds(10) + s_leaseDuration);
        afterTakeover.ShouldBeNull();
    }

    #endregion

    #region ReleaseLeaseAsync

    // A host that finished with a run gives it up at once, so nobody waits for the lease to expire.
    [Fact]
    public async Task ReleaseLeaseAsync_GivenTheCurrentLease_ShouldLetAnotherHostClaimAtOnce()
    {
        // Arrange
        var sut = await CreateStoreAsync();
        await sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var lease = (await sut.TryClaimRunAsync(s_runId, "host-a", s_now, s_leaseDuration, TestToken)).ShouldNotBeNull();

        // Act
        await sut.ReleaseLeaseAsync(lease, TestToken);

        // Assert
        (await sut.TryClaimRunAsync(s_runId, "host-b", s_now.AddSeconds(1), s_leaseDuration, TestToken)).ShouldNotBeNull();
    }

    #endregion

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private static WorkflowRun CreateRun()
    {
        return new WorkflowRun { RunId = s_runId, WorkflowName = "logging", InputJson = "3", Status = RunStatus.Running, CreatedAt = s_now, UpdatedAt = s_now };
    }

    private static StepRecord CreateStep(int sequence, string name)
    {
        return new StepRecord { RunId = s_runId, Sequence = sequence, Name = name, Status = StepStatus.Completed, ResultJson = "1", StartedAt = s_now, CompletedAt = s_now };
    }

    // Appends a step at position 0 and returns whether this writer recorded it.
    private static async Task<bool> TryAppendAsync(IJournalStore store, string name)
    {
        try
        {
            await store.AppendStepAsync(CreateStep(0, name), fencingToken: 0, TestToken);
            return true;
        }
        catch (AgentLedgerException exception) when (exception.ErrorCode == ErrorCodes.StepPositionTaken)
        {
            return false;
        }
    }

    private async Task<IJournalStore> CreateStoreAsync()
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        _provider = new ServiceCollection().AddAgentLedgerPostgreSql(connectionString).BuildServiceProvider();
        await _provider.MigrateAgentLedgerDatabaseAsync(TestToken);

        return _provider.GetRequiredService<IJournalStore>();
    }
}
