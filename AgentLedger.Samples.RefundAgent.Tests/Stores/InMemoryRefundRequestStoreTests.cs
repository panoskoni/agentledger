using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Stores;

namespace AgentLedger.Samples.RefundAgent.Tests.Stores;

public class InMemoryRefundRequestStoreTests
{
    private static readonly DateTimeOffset s_createdAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid s_firstRunId = new("0193a5f0-0000-7000-8000-000000000001");
    private static readonly Guid s_secondRunId = new("0193a5f0-0000-7000-8000-000000000002");
    private static readonly Guid s_thirdRunId = new("0193a5f0-0000-7000-8000-000000000003");
    private static readonly Guid s_lateRunId = new("0193a5f0-0000-7000-8000-000000000004");

    private readonly InMemoryRefundRequestStore _sut = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region AddAsync

    // A run has one owner; a second request for it would let another caller take it over.
    [Fact]
    public async Task AddAsync_GivenARunThatAlreadyHasARequest_ShouldThrow()
    {
        // Arrange
        await _sut.AddAsync(Request(s_firstRunId, "1", s_createdAt), TestToken);

        // Act & Assert
        await Should.ThrowAsync<InvalidOperationException>(() => _sut.AddAsync(Request(s_firstRunId, "2", s_createdAt), TestToken));
        (await _sut.FindAsync(s_firstRunId, TestToken)).ShouldNotBeNull().OwnerId.ShouldBe("1");
    }

    #endregion

    #region ListByOwnerAsync

    // The list of a caller shows their newest refund first and never one of somebody else.
    [Fact]
    public async Task ListByOwnerAsync_GivenRequestsOfTwoOwners_ShouldReturnTheOwnersNewestFirstUpToTheLimit()
    {
        // Arrange
        await _sut.AddAsync(Request(s_firstRunId, "1", s_createdAt), TestToken);
        await _sut.AddAsync(Request(s_secondRunId, "2", s_createdAt.AddMinutes(1)), TestToken);
        await _sut.AddAsync(Request(s_thirdRunId, "1", s_createdAt.AddMinutes(2)), TestToken);

        // Act
        var all = await _sut.ListByOwnerAsync("1", limit: 10, TestToken);
        var newest = await _sut.ListByOwnerAsync("1", limit: 1, TestToken);

        // Assert
        all.Select(request => request.RunId).ShouldBe([s_thirdRunId, s_firstRunId]);
        newest.Select(request => request.RunId).ShouldBe([s_thirdRunId]);
    }

    #endregion

    #region ListRecentAsync

    // Requests made in the same instant must still come in one fixed order, as in PostgreSQL.
    [Fact]
    public async Task ListRecentAsync_GivenRequestsMadeAtTheSameTime_ShouldOrderThemByRunIdDescending()
    {
        // Arrange
        await _sut.AddAsync(Request(s_secondRunId, "2", s_createdAt), TestToken);
        await _sut.AddAsync(Request(s_firstRunId, "1", s_createdAt), TestToken);

        // Act
        var recent = await _sut.ListRecentAsync(limit: 10, TestToken);

        // Assert
        recent.Select(request => request.RunId).ShouldBe([s_secondRunId, s_firstRunId]);
    }

    #endregion

    #region ListOlderAsync

    // A list that pages through the requests must see each of them once, also those of one instant and
    // although a new one arrives in between.
    [Fact]
    public async Task ListOlderAsync_GivenARequestThatArrivesBetweenThePages_ShouldReturnTheNextPageWithoutGapOrRepeat()
    {
        // Arrange
        await _sut.AddAsync(Request(s_firstRunId, "1", s_createdAt), TestToken);
        await _sut.AddAsync(Request(s_secondRunId, "2", s_createdAt), TestToken);
        await _sut.AddAsync(Request(s_thirdRunId, "1", s_createdAt.AddMinutes(1)), TestToken);
        var firstPage = await _sut.ListRecentAsync(limit: 2, TestToken);
        await _sut.AddAsync(Request(s_lateRunId, "1", s_createdAt.AddMinutes(2)), TestToken);

        // Act
        var secondPage = await _sut.ListOlderAsync(firstPage[^1], limit: 2, TestToken);
        var thirdPage = await _sut.ListOlderAsync(secondPage[^1], limit: 2, TestToken);

        // Assert
        firstPage.Select(request => request.RunId).ShouldBe([s_thirdRunId, s_secondRunId]);
        secondPage.Select(request => request.RunId).ShouldBe([s_firstRunId]);
        thirdPage.ShouldBeEmpty();
    }

    #endregion

    private static RefundRequestRecord Request(Guid runId, string ownerId, DateTimeOffset createdAt)
    {
        return new RefundRequestRecord(runId, ownerId, $"Owner {ownerId}", "Please refund 40 EUR for order-1001.", createdAt);
    }
}
