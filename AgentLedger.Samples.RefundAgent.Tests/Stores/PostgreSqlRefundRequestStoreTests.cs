using AgentLedger.Samples.RefundAgent.Extensions;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Stores;
using AgentLedger.Samples.RefundAgent.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Samples.RefundAgent.Tests.Stores;

public sealed class PostgreSqlRefundRequestStoreTests(PostgreSqlFixture postgreSql) : IAsyncDisposable
{
    // With 100 nanoseconds, which PostgreSQL does not keep: a page that starts after a request read
    // back must not depend on them.
    private static readonly DateTimeOffset s_createdAt = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero).AddTicks(1);
    private static readonly Guid s_firstRunId = new("0193a5f0-0000-7000-8000-000000000001");
    private static readonly Guid s_secondRunId = new("0193a5f0-0000-7000-8000-000000000002");
    private static readonly Guid s_thirdRunId = new("0193a5f0-0000-7000-8000-000000000003");
    private static readonly Guid s_lateRunId = new("0193a5f0-0000-7000-8000-000000000004");

    private ServiceProvider? _services;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }
    }

    #region ListOlderAsync

    // The comparison of the run ids runs in the database, whose order must be the one the store sorts
    // by, or a page would skip a refund or repeat one for ever.
    [Fact]
    public async Task ListOlderAsync_GivenARequestThatArrivesBetweenThePages_ShouldReturnTheNextPageWithoutGapOrRepeat()
    {
        // Arrange
        var sut = await CreateSutAsync();
        await sut.AddAsync(Request(s_firstRunId, "1", s_createdAt), TestToken);
        await sut.AddAsync(Request(s_secondRunId, "2", s_createdAt), TestToken);
        await sut.AddAsync(Request(s_thirdRunId, "1", s_createdAt.AddMinutes(1)), TestToken);
        var firstPage = await sut.ListRecentAsync(limit: 2, TestToken);
        await sut.AddAsync(Request(s_lateRunId, "1", s_createdAt.AddMinutes(2)), TestToken);

        // Act
        var secondPage = await sut.ListOlderAsync(firstPage[^1], limit: 2, TestToken);
        var thirdPage = await sut.ListOlderAsync(secondPage[^1], limit: 2, TestToken);

        // Assert
        firstPage.Select(request => request.RunId).ShouldBe([s_thirdRunId, s_secondRunId]);
        secondPage.Select(request => request.RunId).ShouldBe([s_firstRunId]);
        thirdPage.ShouldBeEmpty();
    }

    #endregion

    // Registered and migrated the way the host does it.
    private async Task<IRefundRequestStore> CreateSutAsync()
    {
        _services = new ServiceCollection().AddRefundRequestStore(await postgreSql.CreateDatabaseAsync()).BuildServiceProvider();
        await _services.MigrateRefundsDatabaseAsync(TestToken);

        return _services.GetRequiredService<IRefundRequestStore>();
    }

    private static RefundRequestRecord Request(Guid runId, string ownerId, DateTimeOffset createdAt)
    {
        return new RefundRequestRecord(runId, ownerId, $"Owner {ownerId}", "Please refund 40 EUR for order-1001.", createdAt);
    }
}
