using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;
using AgentLedger.Samples.RefundAgent.Services;
using AgentLedger.Samples.RefundAgent.Tests.Fixtures;
using AgentLedger.Samples.RefundAgent.Workflows;

namespace AgentLedger.Samples.RefundAgent.Tests.Handlers;

public sealed class RefundsHandlerTests : IAsyncDisposable
{
    // Below the approval threshold, so the run is paid at once.
    private const string SmallRefundText = "Please refund 40 EUR for order-1001, the parcel arrived damaged.";

    // Above the approval threshold, so the run waits for an approver.
    private const string LargeRefundText = "Please refund 450 EUR for order-1003, the jacket does not fit.";

    private static readonly Guid s_unknownRunId = new("0193a5f0-0000-7000-8000-000000000001");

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
        refund.Status.ShouldBe(nameof(RunStatus.Completed));
        refund.RequestedBy.ShouldBe("client:refund-importer");
        refund.Result.ShouldNotBeNull().Outcome.ShouldBe("Refunded");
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
        newest.Status.ShouldBe(nameof(RunStatus.Waiting));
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
        refund.Status.ShouldBe(nameof(RunStatus.Waiting));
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
        var refund = JsonSerializer.Deserialize<RefundRunResponse>(body, JsonSerializerOptions.Web).ShouldNotBeNull();
        refund.Status.ShouldBe(nameof(RunStatus.Failed));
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
        refund.Status.ShouldBe(nameof(RunStatus.Completed));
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

    private static async Task<T> GetAsync<T>(HttpClient client, string path)
        where T : class
    {
        var response = await client.GetAsync(path, TestToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<T>(TestToken)).ShouldNotBeNull();
    }
}
