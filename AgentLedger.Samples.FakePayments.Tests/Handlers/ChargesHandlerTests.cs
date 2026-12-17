using System.Net;
using AgentLedger.Samples.FakePayments.Dtos.Charges.Requests;
using AgentLedger.Samples.FakePayments.Dtos.Charges.Responses;
using AgentLedger.Samples.FakePayments.Handlers;
using AgentLedger.Samples.FakePayments.Tests.Fixtures;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.FakePayments.Tests.Handlers;

public sealed class ChargesHandlerTests : IAsyncDisposable
{
    private const string OrderId = "order-1001";
    private const string IdempotencyKey = "run-1:pay-refund";

    // What the late answer of appsettings.json waits; longer than the 5 seconds the refund agent does.
    private static readonly TimeSpan s_lateAnswerDelay = TimeSpan.FromSeconds(15);

    // How long the charge of an unanswered order cannot be looked up, by default.
    private static readonly TimeSpan s_lookupOutage = TimeSpan.FromSeconds(60);

    private readonly FakePaymentsFactory _onTime = new(lateAnswerProbability: 0);
    private readonly FakePaymentsFactory _late = new(lateAnswerProbability: 1);

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _onTime.DisposeAsync();
        await _late.DisposeAsync();
    }

    #region CreateChargeAsync

    // The plain path: the answer holds the charge, and its address finds it again.
    [Fact]
    public async Task CreateChargeAsync_GivenAnAnswerOnTime_ShouldReturnTheRecordedCharge()
    {
        // Arrange
        var client = _onTime.CreateClient();

        // Act
        var response = await ChargeAsync(client, OrderId, cancellationToken: TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var charge = (await response.Content.ReadFromJsonAsync<ChargeResponse>(TestToken)).ShouldNotBeNull();
        charge.ShouldBe(new ChargeResponse(charge.ChargeId, OrderId, 40m, IdempotencyKey, _onTime.TimeProvider.GetUtcNow()));
        response.Headers.Location.ShouldBe(new Uri($"/charges/{charge.ChargeId}", UriKind.Relative));
        (await client.GetFromJsonAsync<ChargeResponse>(response.Headers.Location, TestToken)).ShouldBe(charge);
    }

    // The case the API exists for: the money moved, and the caller does not know it yet. A charge
    // recorded only with the answer would make a check of the refund agent find nothing.
    [Fact]
    public async Task CreateChargeAsync_GivenALateAnswer_ShouldRecordTheChargeBeforeItAnswers()
    {
        // Arrange
        var client = _late.CreateClient();

        // Act
        var pending = ChargeAsync(client, OrderId, cancellationToken: TestToken);
        var delay = await _late.TimeProvider.FirstWait.WaitAsync(TestToken);
        var recordedWhileWaiting = await GetChargesAsync(client);
        _late.TimeProvider.Advance(s_lateAnswerDelay - TimeSpan.FromMilliseconds(1));
        var answeredEarly = pending.IsCompleted;
        _late.TimeProvider.Advance(TimeSpan.FromMilliseconds(1));
        var response = await pending;

        // Assert
        delay.ShouldBe(s_lateAnswerDelay);
        answeredEarly.ShouldBeFalse();
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var charge = (await response.Content.ReadFromJsonAsync<ChargeResponse>(TestToken)).ShouldNotBeNull();
        recordedWhileWaiting.ShouldBe([charge]);
    }

    // The refund agent gives up after 5 seconds; its charge must survive that, or an unknown outcome
    // would be harmless and the check of the agent would prove nothing.
    [Fact]
    public async Task CreateChargeAsync_GivenACallerWhoGivesUp_ShouldKeepTheCharge()
    {
        // Arrange
        var client = _late.CreateClient();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // Act
        var pending = ChargeAsync(client, OrderId, cancellationToken: caller.Token);
        await _late.TimeProvider.FirstWait.WaitAsync(TestToken);
        await caller.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(pending);
        (await GetChargesAsync(client)).ShouldHaveSingleItem().OrderId.ShouldBe(OrderId);
    }

    // The crash demo needs the answer of its order every time; a late one would turn the crash after
    // the payment into an ordinary check. The clock stands still, so a late answer would never come.
    [Fact]
    public async Task CreateChargeAsync_GivenAnOnTimeOrder_ShouldAnswerAtOnceWhateverTheProbability()
    {
        // Arrange
        var client = _late.CreateClient();

        // Act
        var response = await ChargeAsync(client, FakePaymentsFactory.OnTimeOrderId, cancellationToken: TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        _late.TimeProvider.FirstWait.IsCompleted.ShouldBeFalse();
    }

    // The demo of an unknown payment needs the lost answer every time, not in 30% of the charges.
    [Fact]
    public async Task CreateChargeAsync_GivenAnUnansweredOrder_ShouldAnswerLateWhateverTheProbability()
    {
        // Arrange
        var client = _onTime.CreateClient();

        // Act
        var pending = ChargeAsync(client, FakePaymentsFactory.UnansweredOrderId, cancellationToken: TestToken);
        var delay = await _onTime.TimeProvider.FirstWait.WaitAsync(TestToken);
        var answeredEarly = pending.IsCompleted;
        _onTime.TimeProvider.Advance(delay);

        // Assert
        delay.ShouldBe(s_lateAnswerDelay);
        answeredEarly.ShouldBeFalse();
        (await pending).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // The API must not deduplicate, or a refund paid twice would look like one paid once and the
    // crash demo would pass without proving anything.
    [Fact]
    public async Task CreateChargeAsync_GivenTheSameIdempotencyKeyTwice_ShouldChargeTwice()
    {
        // Arrange
        var client = _onTime.CreateClient();

        // Act
        await ChargeAsync(client, OrderId, cancellationToken: TestToken);
        await ChargeAsync(client, OrderId, cancellationToken: TestToken);

        // Assert
        var charges = await GetChargesAsync(client);
        charges.Count.ShouldBe(2);
        charges[0].ChargeId.ShouldNotBe(charges[1].ChargeId);
    }

    // A mistake of the caller is named by its own field, and charges nothing.
    [Theory]
    [InlineData(null, OrderId, 40, ChargesHandler.IdempotencyKeyHeader)]
    [InlineData(IdempotencyKey, " ", 40, nameof(CreateChargeRequest.OrderId))]
    [InlineData(IdempotencyKey, OrderId, 0, nameof(CreateChargeRequest.Amount))]
    [InlineData(IdempotencyKey, OrderId, -1, nameof(CreateChargeRequest.Amount))]
    public async Task CreateChargeAsync_GivenAMissingValue_ShouldNameTheFieldAndChargeNothing(string? idempotencyKey, string orderId, int amount, string field)
    {
        // Arrange
        var client = _onTime.CreateClient();

        // Act
        var response = await ChargeAsync(client, orderId, amount, idempotencyKey, TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestToken)).ShouldNotBeNull();
        problem.Errors.Keys.ShouldBe([field]);
        (await client.GetFromJsonAsync<List<ChargeResponse>>("/charges", TestToken)).ShouldBeEmpty();
    }

    #endregion

    #region GetChargesAsync

    // The check of the refund agent asks for one key; the charge of another refund in the answer
    // would settle the wrong payment.
    [Fact]
    public async Task GetChargesAsync_GivenAnIdempotencyKey_ShouldReturnOnlyItsCharges()
    {
        // Arrange
        var client = _onTime.CreateClient();
        await ChargeAsync(client, OrderId, cancellationToken: TestToken);
        await ChargeAsync(client, "order-1003", idempotencyKey: "run-2:pay-refund", cancellationToken: TestToken);

        // Act
        var ofTheKey = await GetChargesAsync(client);
        var all = await client.GetFromJsonAsync<List<ChargeResponse>>("/charges", TestToken);

        // Assert
        ofTheKey.ShouldHaveSingleItem().OrderId.ShouldBe(OrderId);
        all.ShouldNotBeNull().Select(charge => charge.OrderId).ShouldBe([OrderId, "order-1003"]);
    }

    // An empty list during the outage would tell the refund agent that nothing was charged, and it
    // would end the refund as failed although the money moved. Once the outage is over, an approver
    // must find the charge, by its key and by its id.
    [Fact]
    public async Task GetChargesAsync_GivenAnUnansweredOrder_ShouldFailUntilTheOutageIsOver()
    {
        // Arrange
        var client = _onTime.CreateClient();
        var pending = ChargeAsync(client, FakePaymentsFactory.UnansweredOrderId, cancellationToken: TestToken);
        _onTime.TimeProvider.Advance(await _onTime.TimeProvider.FirstWait.WaitAsync(TestToken));
        var charge = (await (await pending).Content.ReadFromJsonAsync<ChargeResponse>(TestToken)).ShouldNotBeNull();
        var ofTheKey = $"/charges?idempotencyKey={Uri.EscapeDataString(IdempotencyKey)}";

        // Act
        _onTime.TimeProvider.Advance(s_lookupOutage - s_lateAnswerDelay - TimeSpan.FromMilliseconds(1));
        var byKeyDuring = await client.GetAsync(ofTheKey, TestToken);
        var byIdDuring = await client.GetAsync($"/charges/{charge.ChargeId}", TestToken);
        _onTime.TimeProvider.Advance(TimeSpan.FromMilliseconds(1));
        var byKeyAfter = await GetChargesAsync(client);
        var byIdAfter = await client.GetFromJsonAsync<ChargeResponse>($"/charges/{charge.ChargeId}", TestToken);

        // Assert
        byKeyDuring.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        byIdDuring.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        byKeyAfter.ShouldBe([charge]);
        byIdAfter.ShouldBe(charge);
    }

    // The outage belongs to one charge; the checks of the other refunds, the crash demo's among them,
    // must go on meanwhile.
    [Fact]
    public async Task GetChargesAsync_GivenTheOutageOfAnotherCharge_ShouldStillAnswer()
    {
        // Arrange
        var client = _onTime.CreateClient();
        var pending = ChargeAsync(client, FakePaymentsFactory.UnansweredOrderId, idempotencyKey: "run-2:pay-refund", cancellationToken: TestToken);
        _onTime.TimeProvider.Advance(await _onTime.TimeProvider.FirstWait.WaitAsync(TestToken));
        await pending;
        await ChargeAsync(client, OrderId, cancellationToken: TestToken);

        // Act
        var charges = await GetChargesAsync(client);

        // Assert
        charges.ShouldHaveSingleItem().OrderId.ShouldBe(OrderId);
    }

    #endregion

    #region GetChargeAsync

    // An approver who mistypes a charge id must get a clear no, not an empty answer.
    [Fact]
    public async Task GetChargeAsync_GivenAnUnknownCharge_ShouldReturnNotFound()
    {
        // Arrange
        var client = _onTime.CreateClient();

        // Act
        var response = await client.GetAsync("/charges/ch_unknown", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    #endregion

    private static async Task<HttpResponseMessage> ChargeAsync(
        HttpClient client,
        string orderId,
        decimal amount = 40m,
        string? idempotencyKey = IdempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/charges") { Content = JsonContent.Create(new CreateChargeRequest(orderId, amount)) };
        if (idempotencyKey is not null)
        {
            request.Headers.Add(ChargesHandler.IdempotencyKeyHeader, idempotencyKey);
        }

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<List<ChargeResponse>> GetChargesAsync(HttpClient client)
    {
        return (await client.GetFromJsonAsync<List<ChargeResponse>>($"/charges?idempotencyKey={Uri.EscapeDataString(IdempotencyKey)}", TestToken)).ShouldNotBeNull();
    }
}
