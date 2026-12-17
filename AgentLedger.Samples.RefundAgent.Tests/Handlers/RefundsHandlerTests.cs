using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Constants;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;
using AgentLedger.Samples.RefundAgent.Handlers;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Options;
using AgentLedger.Samples.RefundAgent.Services;
using AgentLedger.Samples.RefundAgent.Stores;
using AgentLedger.Samples.RefundAgent.Tests.Fixtures;
using AgentLedger.Samples.RefundAgent.Tools;
using AgentLedger.Samples.RefundAgent.Workflows;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Samples.RefundAgent.Tests.Handlers;

public sealed class RefundsHandlerTests : IAsyncDisposable
{
    // Below the approval threshold, so the run is paid at once.
    private const string SmallRefundText = "Please refund 40 EUR for order-1001, the parcel arrived damaged.";

    // Above the approval threshold, so the run waits for an approver.
    private const string LargeRefundText = "Please refund 450 EUR for order-1003, the jacket does not fit.";

    private static readonly Guid s_unknownRunId = new("0193a5f0-0000-7000-8000-000000000001");

    // Refuses the number of an enum, so every test that reads a status also proves it is a name.
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private readonly RefundAgentFactory _factory = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region CreateRefundAsync

    // A machine caller has no subject; it must still own the refunds it files and read them back.
    [Fact]
    public async Task CreateRefundAsync_GivenAMachineCaller_ShouldFileARefundItCanRead()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Machine);

        // Act
        var response = await client.PostAsJsonAsync("/refunds", new CreateRefundRequest(SmallRefundText), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var accepted = (await response.Content.ReadFromJsonAsync<RefundAcceptedResponse>(TestToken)).ShouldNotBeNull();
        response.Headers.Location.ShouldBe(new Uri($"/refunds/{accepted.RunId}", UriKind.Relative));

        await _factory.ResumeAsync(accepted.RunId);
        var refund = await GetAsync<RefundRunResponse>(client, $"/refunds/{accepted.RunId}");
        refund.Status.ShouldBe(RunStatus.Completed);
        refund.RequestedBy.ShouldBe("client:refund-importer");
        refund.Result.ShouldNotBeNull().Outcome.ShouldBe(RefundOutcome.Refunded);
    }

    // A refund without a text cannot be read by the model, so it is refused before a run starts.
    [Fact]
    public async Task CreateRefundAsync_GivenNoText_ShouldReturnBadRequest()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await client.PostAsJsonAsync("/refunds", new CreateRefundRequest(" "), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // The text is stored and sent to the model, so its size is capped; a text at the cap must still
    // pass, so a long but honest request is not refused.
    [Theory]
    [InlineData(FieldLengths.RefundText, HttpStatusCode.Accepted)]
    [InlineData(FieldLengths.RefundText + 1, HttpStatusCode.BadRequest)]
    public async Task CreateRefundAsync_GivenATextOfALength_ShouldAcceptItOnlyUpToTheCap(int length, HttpStatusCode expected)
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await client.PostAsJsonAsync("/refunds", new CreateRefundRequest(new string('a', length)), TestToken);

        // Assert
        response.StatusCode.ShouldBe(expected);
        (await GetAsync<RefundListResponse>(client, "/refunds")).Items.Count.ShouldBe(expected == HttpStatusCode.Accepted ? 1 : 0);
    }

    // The run must never exist without its owner: a refund that executes before somebody owns it is
    // paid, and no list shows it and nobody may decide it.
    [Fact]
    public async Task CreateRefundAsync_ShouldStoreTheOwnerBeforeTheRun()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice);
        var requests = _factory.Services.GetRequiredService<IRefundRequestStore>();
        Task<IReadOnlyList<RefundRequestRecord>>? beforeTheRun = null;
        _factory.Journal.BeforeNextCreation(() => beforeTheRun = requests.ListRecentAsync(limit: 10, TestToken));

        // Act
        var runId = await CreateRefundAsync(client, SmallRefundText);

        // Assert
        var record = (await beforeTheRun.ShouldNotBeNull()).ShouldHaveSingleItem();
        record.RunId.ShouldBe(runId);
        record.OwnerId.ShouldBe(TestTokens.Alice.Id);
    }

    // A journal that fails leaves a record without a run. The caller gets an error, so nothing may be
    // paid for it, and no list may show a refund that does not exist.
    [Fact]
    public async Task CreateRefundAsync_WhenTheRunCannotBeStored_ShouldShowNoRefund()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var bob = _factory.CreateClient(TestTokens.Bob);
        _factory.Journal.BeforeNextCreation(() => throw new TimeoutException("The database did not answer."));

        // Act
        var response = await alice.PostAsJsonAsync("/refunds", new CreateRefundRequest(LargeRefundText), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        var record = (await _factory.Services.GetRequiredService<IRefundRequestStore>().ListRecentAsync(limit: 10, TestToken)).ShouldHaveSingleItem();
        (await _factory.Services.GetRequiredService<IWorkflowRunner>().GetRunAsync(record.RunId, TestToken)).ShouldBeNull();
        (await GetAsync<RefundListResponse>(alice, "/refunds")).Items.ShouldBeEmpty();
        (await GetAsync<ApprovalListResponse>(bob, "/refunds/approvals")).Items.ShouldBeEmpty();
        (await GetAsync<SettlementListResponse>(bob, "/refunds/settlements")).Items.ShouldBeEmpty();
        (await alice.GetAsync($"/refunds/{record.RunId}", TestToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // The journal can store the run and lose the answer. The caller gets an error and the refund is
    // paid all the same, so its owner must be able to see it.
    [Fact]
    public async Task CreateRefundAsync_WhenTheAnswerOfTheJournalIsLost_ShouldShowTheRefundToItsOwner()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        _factory.Journal.AfterNextCreation(() => throw new TimeoutException("The database did not answer."));

        // Act
        var response = await alice.PostAsJsonAsync("/refunds", new CreateRefundRequest(SmallRefundText), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        var refund = (await GetAsync<RefundListResponse>(alice, "/refunds")).Items.ShouldHaveSingleItem();
        refund.Text.ShouldBe(SmallRefundText);
        (await _factory.ResumeAsync(refund.RunId)).Status.ShouldBe(RunStatus.Completed);
    }

    #endregion

    #region ListRefundsAsync

    // A refund endpoint must not answer anybody who did not sign in.
    [Fact]
    public async Task ListRefundsAsync_GivenNoToken_ShouldReturnUnauthorized()
    {
        // Arrange
        var client = _factory.CreateClient(caller: null);

        // Act
        var response = await client.GetAsync("/refunds", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // A token the user granted for another purpose, without the scope of the API, must not open it.
    [Fact]
    public async Task ListRefundsAsync_GivenATokenWithoutTheApiScope_ShouldReturnForbidden()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice, scopes: ["openid", "profile"]);

        // Act
        var response = await client.GetAsync("/refunds", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // An identity token is signed with the same key as an access token; it proves a sign-in to the
    // client, not a grant to call the API.
    [Fact]
    public async Task ListRefundsAsync_GivenATokenThatIsNotAnAccessToken_ShouldReturnUnauthorized()
    {
        // Arrange
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(TestTokens.Alice, tokenType: "JWT"));

        // Act
        var response = await client.GetAsync("/refunds", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // A token issued for another API must not be replayed against this one.
    [Fact]
    public async Task ListRefundsAsync_GivenATokenForAnotherAudience_ShouldReturnUnauthorized()
    {
        // Arrange
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(TestTokens.Alice, audience: "other-api"));

        // Act
        var response = await client.GetAsync("/refunds", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // Anybody can get a token for this audience and scope from the public demo server, through another
    // of its clients. The token is genuine, so the answer is 403; it must not open the API, whoever
    // it names.
    [Fact]
    public async Task ListRefundsAsync_GivenATokenOfAnUnknownClient_ShouldReturnForbidden()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice with { ClientId = "some-other-client" });
        var machine = _factory.CreateClient(TestCaller.Client("some-other-client"));

        // Act
        var ofAUser = await alice.GetAsync("/refunds", TestToken);
        var ofAMachine = await machine.GetAsync("/refunds", TestToken);

        // Assert
        ofAUser.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ofAMachine.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // A token that does not say which client asked for it cannot be one of the known ones.
    [Fact]
    public async Task ListRefundsAsync_GivenATokenWithoutAClient_ShouldReturnForbidden()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice with { ClientId = null });

        // Act
        var response = await client.GetAsync("/refunds", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // The list is the page of one customer; the refunds of another customer must never appear in it.
    [Fact]
    public async Task ListRefundsAsync_GivenRefundsOfTwoUsers_ShouldListOnlyTheCallersOwnNewestFirst()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var bob = _factory.CreateClient(TestTokens.Bob);
        var firstRunId = await CreateRefundAsync(alice, SmallRefundText);
        _factory.TimeProvider.Advance(TimeSpan.FromMinutes(1));
        await CreateRefundAsync(bob, SmallRefundText);
        _factory.TimeProvider.Advance(TimeSpan.FromMinutes(1));
        var secondRunId = await CreateRefundAsync(alice, LargeRefundText);
        await _factory.ResumeAsync(secondRunId);

        // Act
        var list = await GetAsync<RefundListResponse>(alice, "/refunds");

        // Assert
        list.Items.Select(item => item.RunId).ShouldBe([secondRunId, firstRunId]);
        var newest = list.Items[0];
        newest.Text.ShouldBe(LargeRefundText);
        newest.Status.ShouldBe(RunStatus.Waiting);
        newest.RequestedBy.ShouldBe(TestTokens.Alice.Name);
        newest.CreatedAt.ShouldBe(_factory.TimeProvider.GetUtcNow());
    }

    // The limit keeps a page small; a page larger than the API allows is refused, not cut silently.
    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task ListRefundsAsync_GivenALimitOutOfRange_ShouldReturnBadRequest(int limit)
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await client.GetAsync($"/refunds?limit={limit}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // A caller asks for a short page, for example for a preview, and must get no more than that.
    [Fact]
    public async Task ListRefundsAsync_GivenALimit_ShouldReturnAtMostThatManyRefunds()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice);
        await CreateRefundAsync(client, SmallRefundText);
        _factory.TimeProvider.Advance(TimeSpan.FromMinutes(1));
        var newestRunId = await CreateRefundAsync(client, SmallRefundText);

        // Act
        var list = await GetAsync<RefundListResponse>(client, "/refunds?limit=1");

        // Assert
        list.Items.Select(item => item.RunId).ShouldBe([newestRunId]);
    }

    #endregion

    #region GetRefundAsync

    // A customer must not read the refund of another customer, nor learn that its run id exists.
    [Fact]
    public async Task GetRefundAsync_GivenTheRefundOfAnotherUser_ShouldReturnNotFound()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Carol), SmallRefundText);
        var alice = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await alice.GetAsync($"/refunds/{runId}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // A machine caller files refunds for many customers; no user may read them through it.
    [Fact]
    public async Task GetRefundAsync_GivenTheRefundOfAMachineCaller_ShouldReturnNotFound()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Machine), SmallRefundText);
        var alice = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await alice.GetAsync($"/refunds/{runId}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // The answer for a run that does not exist must be the same as for a foreign one.
    [Fact]
    public async Task GetRefundAsync_GivenAnUnknownRunId_ShouldReturnNotFound()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await alice.GetAsync($"/refunds/{s_unknownRunId}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // An approver decides on the refunds of others, so they must be able to read them.
    [Fact]
    public async Task GetRefundAsync_GivenAnApprover_ShouldReturnTheRefundOfAnyUser()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var refund = await GetAsync<RefundRunResponse>(bob, $"/refunds/{runId}");

        // Assert
        refund.RunId.ShouldBe(runId);
        refund.Status.ShouldBe(RunStatus.Waiting);
        refund.RequestedBy.ShouldBe(TestTokens.Alice.Name);
        refund.WaitUntil.ShouldBe(_factory.TimeProvider.GetUtcNow().AddDays(1));
    }

    // The portal draws a timeline from the steps; the names of the fields are the contract with it.
    [Fact]
    public async Task GetRefundAsync_GivenAWaitingRefund_ShouldDescribeTheRunAndItsStepsInCamelCase()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, LargeRefundText);
        await _factory.ResumeAsync(runId);

        // Act
        var response = await alice.GetAsync($"/refunds/{runId}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestToken));
        var root = document.RootElement;
        root.EnumerateObject().Select(property => property.Name).ShouldBe(
            ["runId", "status", "text", "requestedBy", "createdAt", "updatedAt", "result", "error", "waitUntil", "steps"]);
        root.GetProperty("text").GetString().ShouldBe(LargeRefundText);

        var approval = root.GetProperty("steps").EnumerateArray().Last();
        approval.EnumerateObject().Select(property => property.Name).ShouldBe(
            ["sequence", "name", "status", "request", "waitUntil", "startedAt", "completedAt"]);
        approval.GetProperty("name").GetString().ShouldBe(RefundWorkflow.ApprovalStepName);
        approval.GetProperty("status").GetString().ShouldBe(nameof(StepStatus.Waiting));
        approval.GetProperty("request").GetString().ShouldNotBeNull().ShouldContain("order-1003");
    }

    // The answer has a type of its own, so the API can change without the output in the journal, which
    // a run of an earlier version left behind. Both hold the outcome as the same text.
    [Fact]
    public async Task GetRefundAsync_GivenAPaidRefund_ShouldNameTheOutcomeAsTheJournalDoes()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, SmallRefundText);
        var run = await _factory.ResumeAsync(runId);

        // Act
        var body = await alice.GetStringAsync($"/refunds/{runId}", TestToken);

        // Assert
        using var answer = JsonDocument.Parse(body);
        answer.RootElement.GetProperty("status").GetString().ShouldBe("Completed");
        var result = answer.RootElement.GetProperty("result");
        result.EnumerateObject().Select(property => property.Name).ShouldBe(["outcome", "orderId", "amount", "chargeId", "explanation"]);
        result.GetProperty("outcome").GetString().ShouldBe("Refunded");

        using var output = JsonDocument.Parse(run.OutputJson.ShouldNotBeNull());
        output.RootElement.GetProperty("Outcome").GetString().ShouldBe("Refunded");
    }

    // The message of an error can hold details of the payment API, so the run shows only its type.
    [Fact]
    public async Task GetRefundAsync_GivenAFailedRun_ShouldReturnTheErrorTypeWithoutTheMessage()
    {
        // Arrange
        _factory.Payments.RefusedOrderId = "order-1001";
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, SmallRefundText);
        await _factory.ResumeAsync(runId);

        // Act
        var response = await alice.GetAsync($"/refunds/{runId}", TestToken);

        // Assert
        var body = await response.Content.ReadAsStringAsync(TestToken);
        var refund = JsonSerializer.Deserialize<RefundRunResponse>(body, s_jsonOptions).ShouldNotBeNull();
        refund.Status.ShouldBe(RunStatus.Failed);
        refund.Error.ShouldBe(typeof(ToolRejectedException).FullName);
        body.ShouldNotContain("refused the charge");
    }

    #endregion

    #region ListApprovalsAsync

    // Only approvers may see the refunds of everybody that wait for a decision.
    [Fact]
    public async Task ListApprovalsAsync_GivenACallerWhoIsNotAnApprover_ShouldReturnForbidden()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await alice.GetAsync("/refunds/approvals", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // The approver's inbox lists what waits for them, not the refunds that were already paid.
    [Fact]
    public async Task ListApprovalsAsync_GivenAnApprover_ShouldListOnlyTheRefundsThatWait()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var paidRunId = await CreateRefundAsync(alice, SmallRefundText);
        var waitingRunId = await CreateRefundAsync(alice, LargeRefundText);
        await _factory.ResumeAsync(paidRunId);
        await _factory.ResumeAsync(waitingRunId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var approvals = await GetAsync<ApprovalListResponse>(bob, "/refunds/approvals");

        // Assert
        var approval = approvals.Items.ShouldHaveSingleItem();
        approval.RunId.ShouldBe(waitingRunId);
        approval.Text.ShouldBe(LargeRefundText);
        approval.RequestedBy.ShouldBe(TestTokens.Alice.Name);
        approval.Request.ShouldNotBeNull().ShouldContain("450");
        approval.WaitUntil.ShouldBe(_factory.TimeProvider.GetUtcNow().AddDays(1));
    }

    // An approver may not decide their own refund, so their inbox does not offer it.
    [Fact]
    public async Task ListApprovalsAsync_GivenARefundOfTheApprover_ShouldLeaveItOut()
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);
        var ownRunId = await CreateRefundAsync(bob, LargeRefundText);
        var aliceRunId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), LargeRefundText);
        await _factory.ResumeAsync(ownRunId);
        await _factory.ResumeAsync(aliceRunId);

        // Act
        var approvals = await GetAsync<ApprovalListResponse>(bob, "/refunds/approvals");

        // Assert
        approvals.Items.ShouldHaveSingleItem().RunId.ShouldBe(aliceRunId);
    }

    // The inbox pages like the list; a page outside the range is refused, not cut silently.
    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task ListApprovalsAsync_GivenALimitOutOfRange_ShouldReturnBadRequest(int limit)
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.GetAsync($"/refunds/approvals?limit={limit}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // A machine caller files refunds; it must never see the refunds of everybody that wait.
    [Fact]
    public async Task ListApprovalsAsync_GivenAMachineCaller_ShouldReturnForbidden()
    {
        // Arrange
        var machine = _factory.CreateClient(TestTokens.Machine);

        // Act
        var response = await machine.GetAsync("/refunds/approvals", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    #endregion

    #region ListSettlementsAsync

    // The list is how an approver learns that a payment needs them: it must name the refund, the key
    // that finds the charge at the provider, and since when nobody knows. A refund that is paid or
    // waits needs no settlement.
    [Fact]
    public async Task ListSettlementsAsync_GivenAnApprover_ShouldListOnlyTheUnknownPayments()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        await _factory.ResumeAsync(await CreateRefundAsync(alice, SmallRefundText));
        await _factory.ResumeAsync(await CreateRefundAsync(alice, LargeRefundText));
        var createdAt = _factory.TimeProvider.GetUtcNow();
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var list = await GetAsync<SettlementListResponse>(bob, "/refunds/settlements");

        // Assert
        var item = list.Items.ShouldHaveSingleItem();
        item.ShouldBe(new SettlementItemResponse(
            runId,
            SmallRefundText,
            TestTokens.Alice.Name,
            createdAt,
            ApprovedRequest: null,
            IdempotencyKey: $"{runId}:pay-refund",
            item.UnknownSince));
        item.UnknownSince.ShouldBeGreaterThan(createdAt);
        _factory.Payments.Charges.Count(charge => charge.IdempotencyKey == item.IdempotencyKey).ShouldBe(1);
    }

    // The request is free text; what an approver approved holds the amount that was paid.
    [Fact]
    public async Task ListSettlementsAsync_GivenARefundThatWasApproved_ShouldShowWhatWasApproved()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);
        (await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true), TestToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        _factory.Payments.Unavailable = true;
        await _factory.ResumeWhileTheClockRunsAsync(runId);

        // Act
        var list = await GetAsync<SettlementListResponse>(bob, "/refunds/settlements");

        // Assert
        list.Items.ShouldHaveSingleItem().ApprovedRequest.ShouldNotBeNull().ShouldStartWith("Refund 450 EUR of order order-1003");
    }

    // An approver may not settle their own refund, so listing it would only lead to a refusal.
    [Fact]
    public async Task ListSettlementsAsync_GivenARefundOfTheApprover_ShouldLeaveItOut()
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);
        await CreateRefundWithAnUnknownPaymentAsync(bob);
        var runId = await CreateRefundWithAnUnknownPaymentAsync();

        // Act
        var list = await GetAsync<SettlementListResponse>(bob, "/refunds/settlements");

        // Assert
        list.Items.ShouldHaveSingleItem().RunId.ShouldBe(runId);
    }

    // An unknown payment has no deadline, so newer refunds must never push it out of the list; the
    // approvals and the summary read only the newest 200 requests.
    [Fact]
    public async Task ListSettlementsAsync_GivenAnUnknownPaymentBehindManyNewerRefunds_ShouldStillListIt()
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var alice = _factory.CreateClient(TestTokens.Alice);
        for (var i = 0; i < RefundsHandler.SettlementPageSize; i++)
        {
            await CreateRefundAsync(alice, SmallRefundText);
        }

        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var list = await GetAsync<SettlementListResponse>(bob, "/refunds/settlements");

        // Assert
        list.Items.ShouldHaveSingleItem().RunId.ShouldBe(runId);
    }

    // The limit ends the read of the requests, so it must give the newest unknown payments.
    [Fact]
    public async Task ListSettlementsAsync_GivenALimit_ShouldReturnTheNewestUpToIt()
    {
        // Arrange
        await CreateRefundWithAnUnknownPaymentAsync();
        var newest = await CreateRefundWithAnUnknownPaymentAsync();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var list = await GetAsync<SettlementListResponse>(bob, "/refunds/settlements?limit=1");

        // Assert
        list.Items.ShouldHaveSingleItem().RunId.ShouldBe(newest);
    }

    // A settled payment needs nobody any more; left in the list, it would be settled a second time.
    [Fact]
    public async Task ListSettlementsAsync_GivenAPaymentThatWasSettled_ShouldLeaveItOut()
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var charge = _factory.Payments.Charges.ShouldHaveSingleItem();
        var bob = _factory.CreateClient(TestTokens.Bob);
        (await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: true, charge.ChargeId), TestToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        var list = await GetAsync<SettlementListResponse>(bob, "/refunds/settlements");

        // Assert
        list.Items.ShouldBeEmpty();
    }

    // The list shows the refunds of everybody, so neither a customer nor a machine may read it.
    [Fact]
    public async Task ListSettlementsAsync_GivenACallerWhoIsNotAnApprover_ShouldReturnForbidden()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var machine = _factory.CreateClient(TestTokens.Machine);

        // Act
        var toAlice = await alice.GetAsync("/refunds/settlements", TestToken);
        var toMachine = await machine.GetAsync("/refunds/settlements", TestToken);

        // Assert
        toAlice.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        toMachine.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // A limit out of range is a mistake of the caller, not an empty list.
    [Theory]
    [InlineData(0)]
    [InlineData(RefundsHandler.MaxLimit + 1)]
    public async Task ListSettlementsAsync_GivenALimitOutOfRange_ShouldReturnBadRequest(int limit)
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.GetAsync($"/refunds/settlements?limit={limit}", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    #endregion

    #region DecideRefundAsync

    // A customer must not approve their own refund.
    [Fact]
    public async Task DecideRefundAsync_GivenACallerWhoIsNotAnApprover_ShouldReturnForbidden()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, LargeRefundText);
        await _factory.ResumeAsync(runId);

        // Act
        var response = await alice.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true, Comment: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Waiting);
    }

    // The decision is recorded under the name from the token, so nobody can decide in the name of
    // somebody else.
    [Fact]
    public async Task DecideRefundAsync_GivenAnApprover_ShouldRecordTheCallerAsTheDecider()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true, Comment: "Fine."), TestToken);
        await _factory.ResumeAsync(runId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var refund = await GetAsync<RefundRunResponse>(alice, $"/refunds/{runId}");
        refund.Status.ShouldBe(RunStatus.Completed);
        refund.Result.ShouldNotBeNull().Explanation.ShouldBe($"Approved by {TestTokens.Bob.Name}.");
        _factory.Payments.Charges.ShouldHaveSingleItem().Amount.ShouldBe(450m);
    }

    // Nobody approves a payment to themselves, approvers included.
    [Fact]
    public async Task DecideRefundAsync_GivenTheApproversOwnRefund_ShouldReturnForbidden()
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);
        var runId = await CreateRefundAsync(bob, LargeRefundText);
        await _factory.ResumeAsync(runId);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true, Comment: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Waiting);
    }

    // The error mapping of the library stays: a decision on a run that does not exist is a 404.
    [Fact]
    public async Task DecideRefundAsync_GivenAnUnknownRun_ShouldReturnNotFound()
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{s_unknownRunId}/approval", new DecideRefundRequest(Approved: false, Comment: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // Without a refund request nobody can tell who owns the run, so the check of its owner must
    // fail closed instead of letting any approver decide it.
    [Fact]
    public async Task DecideRefundAsync_GivenARunWithoutARefundRequest_ShouldReturnNotFoundAndLeaveTheRunWaiting()
    {
        // Arrange
        var runId = await EnqueueWithoutARefundRequestAsync(LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true, Comment: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Waiting);
        _factory.Payments.Charges.ShouldBeEmpty();
    }

    // A machine caller is never an approver, so it must not move a payment on.
    [Fact]
    public async Task DecideRefundAsync_GivenAMachineCaller_ShouldReturnForbidden()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), LargeRefundText);
        await _factory.ResumeAsync(runId);
        var machine = _factory.CreateClient(TestTokens.Machine);

        // Act
        var response = await machine.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true, Comment: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Waiting);
    }

    // Where the provider gives a machine its client id as the subject, the entry looks like that of a
    // user. The start of the host refuses it, so the test puts it in afterwards: the token has to be
    // enough to refuse the machine.
    [Fact]
    public async Task DecideRefundAsync_GivenAMachineNamedAsApproverByItsSubject_ShouldReturnForbidden()
    {
        // Arrange
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new RefundOptions { Approvers = [TestTokens.Bob.Id, "refund-importer"] })));
        var machine = factory.CreateClient();
        machine.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(new TestCaller("refund-importer", "Refund importer", "refund-importer")));

        // Act
        var response = await machine.PostAsJsonAsync($"/refunds/{s_unknownRunId}/approval", new DecideRefundRequest(Approved: true, Comment: null), TestToken);
        var caller = await GetAsync<CallerResponse>(machine, "/refunds/me");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        caller.ShouldBe(new CallerResponse("client:refund-importer", "Refund importer", CanApprove: false));
    }

    // The comment goes into the journal, so its size is capped like the text of a refund.
    [Fact]
    public async Task DecideRefundAsync_GivenACommentLongerThanTheCap_ShouldReturnBadRequestAndLeaveTheRunWaiting()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: true, Comment: new string('a', FieldLengths.ApproverNote + 1)), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Waiting);
    }

    // A body that leaves the decision out is not finished. Read as a no, it would end the refund for
    // good, under the name of an approver who said no such thing.
    [Fact]
    public async Task DecideRefundAsync_GivenABodyWithoutTheDecision_ShouldReturnBadRequestAndLeaveTheRunWaiting()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new { Comment = "Fine." }, TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Waiting);
    }

    // A rejection must end the refund without paying it, and say who rejected it.
    [Fact]
    public async Task DecideRefundAsync_GivenARejection_ShouldEndTheRunWithoutARefund()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, LargeRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/approval", new DecideRefundRequest(Approved: false, Comment: "Worn."), TestToken);
        await _factory.ResumeAsync(runId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var refund = await GetAsync<RefundRunResponse>(alice, $"/refunds/{runId}");
        refund.Status.ShouldBe(RunStatus.Completed);
        var result = refund.Result.ShouldNotBeNull();
        result.Outcome.ShouldBe(RefundOutcome.NotRefunded);
        result.Explanation.ShouldBe($"Rejected by {TestTokens.Bob.Name}.");
        _factory.Payments.Charges.ShouldBeEmpty();
    }

    #endregion

    #region SettlePaymentAsync

    // Settling a payment tells the run whether money moved; a customer must not be able to say so.
    [Fact]
    public async Task SettlePaymentAsync_GivenACallerWhoIsNotAnApprover_ShouldReturnForbidden()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var runId = await CreateRefundAsync(alice, SmallRefundText);

        // Act
        var response = await alice.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: "No charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // An approver passes the policy, and the checks of the settlement still apply: a payment whose
    // outcome is known cannot be settled.
    [Fact]
    public async Task SettlePaymentAsync_GivenAnApproverAndAPaymentWhoseOutcomeIsKnown_ShouldReturnConflict()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), SmallRefundText);
        await _factory.ResumeAsync(runId);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: "No charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);
        problem.GetProperty("errorCode").GetString().ShouldBe(ErrorCodes.OutcomeNotUnknown);
    }

    // Settling says whether money moved, so an approver may not say it about their own refund.
    [Fact]
    public async Task SettlePaymentAsync_GivenTheApproversOwnRefund_ShouldReturnForbidden()
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);
        var runId = await CreateRefundAsync(bob, SmallRefundText);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: "No charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // A machine caller is never an approver, so it must not say whether money moved.
    [Fact]
    public async Task SettlePaymentAsync_GivenAMachineCaller_ShouldReturnForbidden()
    {
        // Arrange
        var runId = await CreateRefundAsync(_factory.CreateClient(TestTokens.Alice), SmallRefundText);
        var machine = _factory.CreateClient(TestTokens.Machine);

        // Act
        var response = await machine.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: "No charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // Without a refund request nobody can tell who owns the run, so the check of its owner must
    // fail closed before the settlement reaches the library.
    [Fact]
    public async Task SettlePaymentAsync_GivenARunWithoutARefundRequest_ShouldReturnNotFound()
    {
        // Arrange
        var runId = await EnqueueWithoutARefundRequestAsync(SmallRefundText);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: "No charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // The charge id and the reason go to the payment API and into the journal, so their size is
    // capped like the text of a refund.
    [Theory]
    [InlineData(nameof(SettlePaymentRequest.ChargeId))]
    [InlineData(nameof(SettlePaymentRequest.Reason))]
    public async Task SettlePaymentAsync_GivenAFieldLongerThanTheCap_ShouldReturnBadRequest(string field)
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var tooLong = new string('a', FieldLengths.ApproverNote + 1);
        var request = field == nameof(SettlePaymentRequest.ChargeId)
            ? new SettlePaymentRequest(TookEffect: true, ChargeId: tooLong, Reason: null)
            : new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: tooLong);
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", request, TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // A mistyped id that names the charge of another refund must not settle this one, or one
    // payment would count for two refunds.
    [Fact]
    public async Task SettlePaymentAsync_GivenTheChargeOfAnotherRefund_ShouldReturnBadRequest()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var paidRunId = await CreateRefundAsync(alice, SmallRefundText);
        await _factory.ResumeAsync(paidRunId);
        var otherCharge = _factory.Payments.Charges.ShouldHaveSingleItem();
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: true, ChargeId: otherCharge.ChargeId, Reason: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // The approver found the charge of the lost answer; the run must go on with it and not pay the
    // refund a second time.
    [Fact]
    public async Task SettlePaymentAsync_GivenTheChargeOfTheRefund_ShouldCompleteTheRunWithThatCharge()
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var charge = _factory.Payments.Charges.ShouldHaveSingleItem();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: true, ChargeId: charge.ChargeId, Reason: null), TestToken);
        await _factory.ResumeAsync(runId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var refund = await GetAsync<RefundRunResponse>(_factory.CreateClient(TestTokens.Alice), $"/refunds/{runId}");
        refund.Status.ShouldBe(RunStatus.Completed);
        var result = refund.Result.ShouldNotBeNull();
        result.Outcome.ShouldBe(RefundOutcome.Refunded);
        result.ChargeId.ShouldBe(charge.ChargeId);
        _factory.Payments.Charges.ShouldHaveSingleItem();
    }

    // The approver found no charge and neither does the host; the run must end as failed instead of
    // paying on its own.
    [Fact]
    public async Task SettlePaymentAsync_GivenThatThePaymentDidNotTakeEffect_ShouldFailTheRun()
    {
        // Arrange
        _factory.Payments.LosesCharges = true;
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, ChargeId: null, Reason: "The provider lists no charge."), TestToken);
        await _factory.ResumeAsync(runId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var refund = await GetAsync<RefundRunResponse>(_factory.CreateClient(TestTokens.Alice), $"/refunds/{runId}");
        refund.Status.ShouldBe(RunStatus.Failed);
        refund.Steps.Single(step => step.Name == PayRefundTool.ToolName).Status.ShouldBe(StepStatus.Failed);
        _factory.Payments.Charges.ShouldBeEmpty();
        var journal = _factory.Services.GetRequiredService<IJournalStore>();
        (await journal.GetStepsAsync(runId, TestToken)).Single(step => step.Name == PayRefundTool.ToolName)
            .Error.ShouldNotBeNull().Message.ShouldBe("Bob Smith settled that the call did not take effect: The provider lists no charge.");
    }

    // An approver who looked in the wrong place must not end a refund as failed when the money moved:
    // that cannot be corrected, and the customer would ask for the same refund again.
    [Fact]
    public async Task SettlePaymentAsync_GivenNoChargeAlthoughThePaymentApiListsOne_ShouldReturnConflictWithTheCharge()
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var charge = _factory.Payments.Charges.ShouldHaveSingleItem();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, Reason: "The provider lists no charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);
        problem.GetProperty("chargeId").GetString().ShouldBe(charge.ChargeId);
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain(charge.ChargeId);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // A silent payment API proves nothing. The refund must stay unknown, so it can still be settled
    // with its charge once the API answers.
    [Fact]
    public async Task SettlePaymentAsync_GivenNoChargeWhileThePaymentApiIsSilent_ShouldReturnBadGatewayAndStaySettleable()
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var charge = _factory.Payments.Charges.ShouldHaveSingleItem();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        _factory.Payments.Unavailable = true;
        var whileSilent = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, Reason: "The provider lists no charge."), TestToken);
        _factory.Payments.Unavailable = false;
        var afterwards = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: true, charge.ChargeId), TestToken);

        // Assert
        whileSilent.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        afterwards.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.Completed);
    }

    // The owner of a refund is stored before its run, so a request can be left without one. There is no
    // payment to settle then, and the host must say so instead of failing.
    [Fact]
    public async Task SettlePaymentAsync_GivenARefundWhoseRunWasNeverStored_ShouldReturnNotFound()
    {
        // Arrange
        _factory.Journal.BeforeNextCreation(() => throw new TimeoutException("The database did not answer."));
        await _factory.CreateClient(TestTokens.Alice).PostAsJsonAsync("/refunds", new CreateRefundRequest(SmallRefundText), TestToken);
        var record = (await _factory.Services.GetRequiredService<IRefundRequestStore>().ListRecentAsync(limit: 10, TestToken)).ShouldHaveSingleItem();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{record.RunId}/settlement", new SettlePaymentRequest(TookEffect: false, Reason: "The provider lists no charge."), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);
        problem.GetProperty("errorCode").GetString().ShouldBe(ErrorCodes.RunNotFound);
    }

    // The reason is all that later explains why a refund was not paid, so the host must not make one up.
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task SettlePaymentAsync_GivenNoChargeWithoutAReason_ShouldReturnBadRequest(string? reason)
    {
        // Arrange
        _factory.Payments.LosesCharges = true;
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: false, Reason: reason), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // A body that leaves the answer out is not finished. Read as "no charge was made", it would end the
    // refund as failed, which cannot be taken back, and the payment API has no charge to object with.
    [Fact]
    public async Task SettlePaymentAsync_GivenABodyWithoutTheAnswer_ShouldReturnBadRequestAndStaySettleable()
    {
        // Arrange
        _factory.Payments.LosesCharges = true;
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new { Reason = "Still looking." }, TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _factory.ResumeAsync(runId)).Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // A payment API that fails is not a mistake of the approver; it must be named as such, not
    // surface as an error of the host.
    [Fact]
    public async Task SettlePaymentAsync_GivenAPaymentApiThatDoesNotAnswer_ShouldReturnBadGateway()
    {
        // Arrange
        var runId = await CreateRefundWithAnUnknownPaymentAsync();
        var charge = _factory.Payments.Charges.ShouldHaveSingleItem();
        _factory.Payments.Unavailable = true;
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var response = await bob.PostAsJsonAsync($"/refunds/{runId}/settlement", new SettlePaymentRequest(TookEffect: true, ChargeId: charge.ChargeId, Reason: null), TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);
        problem.GetProperty("detail").GetString().ShouldBe("The payment API did not answer.");
    }

    #endregion

    #region GetSummaryAsync

    // The landing page shows the counts before anybody signed in, with a token of the portal itself.
    [Fact]
    public async Task GetSummaryAsync_GivenAClientToken_ShouldCountTheRefundsByStatus()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var paidRunId = await CreateRefundAsync(alice, SmallRefundText);
        var waitingRunId = await CreateRefundAsync(alice, LargeRefundText);
        await CreateRefundAsync(alice, SmallRefundText);
        await _factory.ResumeAsync(paidRunId);
        await _factory.ResumeAsync(waitingRunId);
        var machine = _factory.CreateClient(TestTokens.Machine);

        // Act
        var summary = await GetAsync<RefundSummaryResponse>(machine, "/refunds/summary");

        // Assert
        summary.ShouldBe(new RefundSummaryResponse(Total: 3, Running: 1, Waiting: 1, Completed: 1, Failed: 0, OutcomeUnknown: 0, Expired: 0, SampleSize: 200));
    }

    // Visitors who did not sign in can ask for the summary as often as they like; a burst of them
    // must reuse one count instead of reading every run again.
    [Fact]
    public async Task GetSummaryAsync_GivenARefundFiledAfterTheLastCount_ShouldCountItOnlyOnceTheCountIsStale()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);
        var machine = _factory.CreateClient(TestTokens.Machine);
        await CreateRefundAsync(alice, SmallRefundText);
        await GetAsync<RefundSummaryResponse>(machine, "/refunds/summary");
        await CreateRefundAsync(alice, SmallRefundText);

        // Act
        var reused = await GetAsync<RefundSummaryResponse>(machine, "/refunds/summary");
        _factory.TimeProvider.Advance(RefundSummaryCounter.KeepFor);
        var recounted = await GetAsync<RefundSummaryResponse>(machine, "/refunds/summary");

        // Assert
        reused.Total.ShouldBe(1);
        recounted.Total.ShouldBe(2);
    }

    #endregion

    #region GetCallerAsync

    // The portal shows the approvals page only to approvers, from this answer.
    [Fact]
    public async Task GetCallerAsync_GivenAnApprover_ShouldReportThatTheyCanApprove()
    {
        // Arrange
        var bob = _factory.CreateClient(TestTokens.Bob);

        // Act
        var caller = await GetAsync<CallerResponse>(bob, "/refunds/me");

        // Assert
        caller.ShouldBe(new CallerResponse(TestTokens.Bob.Id, TestTokens.Bob.Name, CanApprove: true));
    }

    // A user token also carries the client id of the portal; the subject must win, or every user
    // of the portal would be one caller.
    [Fact]
    public async Task GetCallerAsync_GivenAUserWhoIsNotAnApprover_ShouldReportTheirSubject()
    {
        // Arrange
        var alice = _factory.CreateClient(TestTokens.Alice);

        // Act
        var caller = await GetAsync<CallerResponse>(alice, "/refunds/me");

        // Assert
        caller.ShouldBe(new CallerResponse(TestTokens.Alice.Id, TestTokens.Alice.Name, CanApprove: false));
    }

    // A machine caller has neither a subject nor a name; its client id names it.
    [Fact]
    public async Task GetCallerAsync_GivenAMachineCaller_ShouldNameItByItsClientId()
    {
        // Arrange
        var machine = _factory.CreateClient(TestTokens.Machine);

        // Act
        var caller = await GetAsync<CallerResponse>(machine, "/refunds/me");

        // Assert
        caller.ShouldBe(new CallerResponse("client:refund-importer", "client:refund-importer", CanApprove: false));
    }

    #endregion

    private async Task<Guid> CreateRefundAsync(HttpClient client, string text)
    {
        var response = await client.PostAsJsonAsync("/refunds", new CreateRefundRequest(text), TestToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        return (await response.Content.ReadFromJsonAsync<RefundAcceptedResponse>(TestToken)).ShouldNotBeNull().RunId;
    }

    // Past the endpoint, straight to the runner, the way a run looks whose refund request failed to
    // be stored after the run was enqueued.
    private async Task<Guid> EnqueueWithoutARefundRequestAsync(string text)
    {
        using var scope = _factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<RefundWorkflow>();

        return await scope.ServiceProvider.GetRequiredService<IWorkflowRunner>().EnqueueAsync(workflow, new RefundRequest(text), TestToken);
    }

    // The payment API charges and then fails, and fails the checks as well, so the payment of a
    // refund stays unknown, a refund of Alice by default; the API answers again afterwards.
    private async Task<Guid> CreateRefundWithAnUnknownPaymentAsync(HttpClient? client = null)
    {
        var runId = await CreateRefundAsync(client ?? _factory.CreateClient(TestTokens.Alice), SmallRefundText);
        _factory.Payments.Unavailable = true;
        (await _factory.ResumeWhileTheClockRunsAsync(runId)).Status.ShouldBe(RunStatus.OutcomeUnknown);
        _factory.Payments.Unavailable = false;

        return runId;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string path)
        where T : class
    {
        var response = await client.GetAsync(path, TestToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<T>(s_jsonOptions, TestToken)).ShouldNotBeNull();
    }
}
