using System.Security.Claims;
using System.Text.Json;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Constants;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;
using AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Services;
using AgentLedger.Samples.RefundAgent.Stores;
using AgentLedger.Samples.RefundAgent.Tools;
using AgentLedger.Samples.RefundAgent.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.RefundAgent.Handlers;

/// <summary>
/// Starts refunds, shows their runs, and takes the decisions and settlements of approvers.
/// </summary>
/// <remarks>
/// - Every endpoint needs an access token with the scope <c>api</c>, issued to a client of
///   <c>Authentication:AllowedClients</c>: without a valid token the answer is 401, without the
///   scope or from another client 403.
/// - The caller is the <c>sub</c> of a user, or <c>client:</c> and the <c>client_id</c> of a machine
///   caller. A caller sees only their own refunds; the approvers of <c>Refunds:Approvers</c> see
///   every refund, and only they decide and settle.
/// </remarks>
internal class RefundsHandler : BaseHandler
{
    public const int DefaultListLimit = 20;
    public const int DefaultApprovalLimit = 50;
    public const int DefaultSettlementLimit = 50;
    public const int MaxLimit = 50;

    // The approvals read only the newest requests, the same window as the summary, so their cost
    // stays the same however many refunds the host has seen.
    public const int RecentSampleSize = RefundSummaryCounter.SampleSize;

    // How many requests the settlements read at once, until the limit is filled or none is left.
    public const int SettlementPageSize = 200;

    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RouteNames.Refunds).RequireAuthorization(PolicyNames.RefundsApi);

        group.MapPost(string.Empty, CreateRefundAsync)
            .WithName(nameof(CreateRefundAsync))
            .Produces<RefundAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapGet(string.Empty, ListRefundsAsync)
            .WithName(nameof(ListRefundsAsync))
            .Produces<RefundListResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapGet("approvals", ListApprovalsAsync)
            .WithName(nameof(ListApprovalsAsync))
            .RequireAuthorization(PolicyNames.Approver)
            .Produces<ApprovalListResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("settlements", ListSettlementsAsync)
            .WithName(nameof(ListSettlementsAsync))
            .RequireAuthorization(PolicyNames.Approver)
            .Produces<SettlementListResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("summary", GetSummaryAsync)
            .WithName(nameof(GetSummaryAsync))
            .Produces<RefundSummaryResponse>(StatusCodes.Status200OK);

        group.MapGet("me", GetCallerAsync)
            .WithName(nameof(GetCallerAsync))
            .Produces<CallerResponse>(StatusCodes.Status200OK);

        group.MapGet("{runId:guid}", GetRefundAsync)
            .WithName(nameof(GetRefundAsync))
            .Produces<RefundRunResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("{runId:guid}/approval", DecideRefundAsync)
            .WithName(nameof(DecideRefundAsync))
            .RequireAuthorization(PolicyNames.Approver)
            .Produces<RefundAcceptedResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        group.MapPost("{runId:guid}/settlement", SettlePaymentAsync)
            .WithName(nameof(SettlePaymentAsync))
            .RequireAuthorization(PolicyNames.Approver)
            .Produces<RefundAcceptedResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
    }

    #endregion

    #region Endpoints

    /// <summary>
    /// Accepts a refund request of the caller and stores its run; the background resumer executes it.
    /// </summary>
    /// <remarks>
    /// - The request returns at once with the id of the run; <c>GET /refunds/{runId}</c> shows how
    ///   far it got.
    /// - Users and machine callers may both ask for refunds; the caller becomes the owner.
    /// </remarks>
    /// <response code="202">The run was stored.</response>
    /// <response code="400">The request has no text, or a text longer than 2000 characters.</response>
    private static async Task<IResult> CreateRefundAsync(
        ClaimsPrincipal user,
        [FromBody] CreateRefundRequest request,
        [FromServices] IWorkflowRunner runner,
        [FromServices] RefundWorkflow workflow,
        [FromServices] IRefundRequestStore requests,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Text)] = ["The refund request needs a text."] });
        }

        if (ValidateLength(nameof(request.Text), request.Text, FieldLengths.RefundText) is { } tooLong)
        {
            return tooLong;
        }

        var caller = GetCaller(user);
        var now = timeProvider.GetUtcNow();
        var runId = Guid.CreateVersion7(now);

        // Before the run, so a refund that can be paid always has an owner, who sees it and may not
        // approve it. When the second write fails, the record stays without a run: nothing is paid,
        // and the lists skip it. It is not removed then, because a journal that did not answer may
        // have stored the run all the same.
        await requests.AddAsync(new RefundRequestRecord(runId, caller.Id, caller.Name, request.Text, now), cancellationToken);
        await runner.EnqueueAsync(workflow, new RefundRequest(request.Text), runId, cancellationToken);

        return Results.Accepted($"{RouteNames.Refunds}/{runId}", new RefundAcceptedResponse(runId));
    }

    /// <summary>
    /// Lists the refunds of the caller, newest first.
    /// </summary>
    /// <response code="200">The refunds.</response>
    /// <response code="400">The limit is not between 1 and 50.</response>
    private static async Task<IResult> ListRefundsAsync(
        ClaimsPrincipal user,
        [FromServices] IRefundRequestStore requests,
        [FromServices] IWorkflowRunner runner,
        [FromQuery] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (ValidateLimit(limit) is { } problem)
        {
            return problem;
        }

        var caller = GetCaller(user);
        var owned = await requests.ListByOwnerAsync(caller.Id, limit ?? DefaultListLimit, cancellationToken);

        List<RefundListItemResponse> items = [];
        foreach (var request in owned)
        {
            if (await runner.GetRunAsync(request.RunId, cancellationToken) is { } run)
            {
                items.Add(new RefundListItemResponse(request.RunId, request.Text, run.Status, request.OwnerName, request.CreatedAt, run.UpdatedAt));
            }
        }

        return Results.Ok(new RefundListResponse(items));
    }

    /// <summary>
    /// Lists the refunds of other owners that wait for an approval, newest first.
    /// </summary>
    /// <remarks>
    /// - Only the newest 200 requests are read, so a refund that waits behind them is not listed.
    /// - The refunds of the caller are left out, because an approver may not decide their own.
    /// </remarks>
    /// <response code="200">The refunds that wait.</response>
    /// <response code="400">The limit is not between 1 and 50.</response>
    /// <response code="403">The caller is not an approver.</response>
    private static async Task<IResult> ListApprovalsAsync(
        ClaimsPrincipal user,
        [FromServices] IRefundRequestStore requests,
        [FromServices] IWorkflowRunner runner,
        [FromServices] IJournalStore journal,
        [FromQuery] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (ValidateLimit(limit) is { } problem)
        {
            return problem;
        }

        var caller = GetCaller(user);
        var maxCount = limit ?? DefaultApprovalLimit;
        var recent = await requests.ListRecentAsync(RecentSampleSize, cancellationToken);

        List<ApprovalItemResponse> items = [];
        foreach (var request in recent)
        {
            if (items.Count == maxCount)
            {
                break;
            }

            if (request.OwnerId == caller.Id)
            {
                continue;
            }

            if (await runner.GetRunAsync(request.RunId, cancellationToken) is not { Status: RunStatus.Waiting })
            {
                continue;
            }

            var steps = await journal.GetStepsAsync(request.RunId, cancellationToken);
            if (steps.LastOrDefault(step => step is { Status: StepStatus.Waiting, Name: RefundWorkflow.ApprovalStepName }) is { } approval)
            {
                items.Add(new ApprovalItemResponse(request.RunId, request.Text, request.OwnerName, request.CreatedAt, approval.Request, approval.WaitUntil));
            }
        }

        return Results.Ok(new ApprovalListResponse(items));
    }

    /// <summary>
    /// Lists the refunds of other owners whose payment has an unknown outcome, newest first.
    /// </summary>
    /// <remarks>
    /// - The requests of every age are read until the limit is filled, because an unknown payment has
    ///   no deadline: behind a window like that of the approvals it would never be settled. One call
    ///   can therefore read every run of the host.
    /// - The refunds of the caller are left out, because an approver may not settle their own.
    /// - A run without a refund request is not listed, and cannot be settled here either.
    /// </remarks>
    /// <response code="200">The refunds with an unknown payment.</response>
    /// <response code="400">The limit is not between 1 and 50.</response>
    /// <response code="403">The caller is not an approver.</response>
    private static async Task<IResult> ListSettlementsAsync(
        ClaimsPrincipal user,
        [FromServices] IRefundRequestStore requests,
        [FromServices] IWorkflowRunner runner,
        [FromServices] IJournalStore journal,
        [FromQuery] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (ValidateLimit(limit) is { } problem)
        {
            return problem;
        }

        var caller = GetCaller(user);
        var maxCount = limit ?? DefaultSettlementLimit;

        List<SettlementItemResponse> items = [];
        var page = await requests.ListRecentAsync(SettlementPageSize, cancellationToken);
        while (page.Count > 0 && items.Count < maxCount)
        {
            foreach (var request in page.Where(request => request.OwnerId != caller.Id))
            {
                if (await FindUnknownPaymentAsync(request, runner, journal, cancellationToken) is not { } item)
                {
                    continue;
                }

                items.Add(item);
                if (items.Count == maxCount)
                {
                    break;
                }
            }

            page = page.Count < SettlementPageSize ? [] : await requests.ListOlderAsync(page[^1], SettlementPageSize, cancellationToken);
        }

        return Results.Ok(new SettlementListResponse(items));
    }

    /// <summary>
    /// Counts the newest refunds of every owner by status.
    /// </summary>
    /// <remarks>
    /// - It holds no personal data, so any token with the scope <c>api</c> may read it, also the
    ///   token of a machine caller such as the portal before anybody signed in.
    /// - The counts are reused for 5 seconds, so they can lag behind the runs by that much.
    /// </remarks>
    /// <response code="200">The counts.</response>
    private static async Task<IResult> GetSummaryAsync(
        [FromServices] RefundSummaryCounter counter,
        CancellationToken cancellationToken = default)
    {
        return Results.Ok(await counter.CountAsync(cancellationToken));
    }

    /// <summary>
    /// Says who the caller is and whether they may approve refunds.
    /// </summary>
    /// <response code="200">The caller.</response>
    private static Task<IResult> GetCallerAsync(
        ClaimsPrincipal user,
        [FromServices] RefundApprovers approvers,
        CancellationToken cancellationToken = default)
    {
        var caller = GetCaller(user);

        return Task.FromResult(Results.Ok(new CallerResponse(caller.Id, caller.Name, approvers.Includes(caller))));
    }

    /// <summary>
    /// Returns a refund run with its steps, to its owner or to an approver.
    /// </summary>
    /// <remarks>
    /// - The refund of another owner is answered like a refund that does not exist, so a caller
    ///   cannot find out which run ids exist.
    /// - The error of a run is given as its type only; its message can hold details of the payment
    ///   API.
    /// </remarks>
    /// <response code="200">The run.</response>
    /// <response code="404">No run has the id, or the caller may not see it.</response>
    private static async Task<IResult> GetRefundAsync(
        [FromRoute] Guid runId,
        ClaimsPrincipal user,
        [FromServices] IRefundRequestStore requests,
        [FromServices] RefundApprovers approvers,
        [FromServices] IWorkflowRunner runner,
        [FromServices] IJournalStore journal,
        CancellationToken cancellationToken = default)
    {
        var caller = GetCaller(user);
        if (await requests.FindAsync(runId, cancellationToken) is not { } request
            || (request.OwnerId != caller.Id && !approvers.Includes(caller))
            || await runner.GetRunAsync(runId, cancellationToken) is not { } run)
        {
            return Results.NotFound();
        }

        var steps = await journal.GetStepsAsync(runId, cancellationToken);
        var result = run.OutputJson is null ? null : JsonSerializer.Deserialize<RefundResult>(run.OutputJson);
        var response = new RefundRunResponse(
            run.RunId,
            run.Status,
            request.Text,
            request.OwnerName,
            request.CreatedAt,
            run.UpdatedAt,
            result is null ? null : RefundResultResponse.FromResult(result),
            run.Error?.Type,
            run.WaitUntil,
            [.. steps.Select(step => new RefundStepResponse(step.Sequence, step.Name, step.Status, step.Request, step.WaitUntil, step.StartedAt, step.CompletedAt))]);

        return Results.Ok(response);
    }

    /// <summary>
    /// Records the decision of an approver on a refund that waits for an approval.
    /// </summary>
    /// <remarks>
    /// - The decision is recorded under the name of the caller.
    /// - An approver may not decide their own refund, so nobody approves a payment to themselves.
    /// - A run without a refund request has no known owner, so it cannot be decided.
    /// - The run goes on with the next look of the resumer, within about 10 seconds.
    /// </remarks>
    /// <response code="200">The decision was recorded.</response>
    /// <response code="400">The body does not say whether the refund is approved, or the comment is longer than 500 characters.</response>
    /// <response code="403">The caller is not an approver, or the refund is their own.</response>
    /// <response code="404">No refund request has the id.</response>
    /// <response code="409">The run does not wait for an approval, or another host holds it.</response>
    /// <response code="410">The approval expired; the run ended as expired.</response>
    private static async Task<IResult> DecideRefundAsync(
        [FromRoute] Guid runId,
        ClaimsPrincipal user,
        [FromBody] DecideRefundRequest request,
        [FromServices] IWorkflowRunner runner,
        [FromServices] IRefundRequestStore requests,
        CancellationToken cancellationToken = default)
    {
        if (ValidateLength(nameof(request.Comment), request.Comment, FieldLengths.ApproverNote) is { } tooLong)
        {
            return tooLong;
        }

        var caller = GetCaller(user);
        if (await CheckMayDecideAsync(runId, caller, requests, cancellationToken) is { } refused)
        {
            return refused;
        }

        var decidedBy = caller.Name;
        ApprovalDecision decision = request.Approved
            ? new ApprovalDecision.Approved { DecidedBy = decidedBy, Comment = request.Comment }
            : new ApprovalDecision.Rejected { DecidedBy = decidedBy, Comment = request.Comment };

        try
        {
            await runner.DecideAsync(runId, RefundWorkflow.ApprovalStepName, decision, cancellationToken);
        }
        catch (AgentLedgerException exception)
        {
            return ToProblem(exception);
        }

        return Results.Ok(new RefundAcceptedResponse(runId));
    }

    /// <summary>
    /// Records what an approver found out about a payment whose outcome stayed unknown.
    /// </summary>
    /// <remarks>
    /// - The journal keeps the name of the caller only for a payment that was not made, in the error of
    ///   the step. For one that was made, the name is in the log of the library and nowhere else.
    /// - An approver may not settle their own refund, for the same reason as a decision, and a run
    ///   without a refund request cannot be settled at all.
    /// - With <c>tookEffect</c>, the charge id the approver found is looked up at the payment API,
    ///   and the run goes on with that charge; the refund is not paid again.
    /// - Without it, the payment step fails with the reason, and the run ends as failed. That cannot be
    ///   corrected later, so the payment API is asked for the charges of the refund first, and the
    ///   answer is accepted only when it lists none.
    /// </remarks>
    /// <response code="200">The settlement was recorded.</response>
    /// <response code="400">The body does not say whether the payment was made, names a charge this refund did not make, gives no reason why there is none, or its charge id or reason is longer than 500 characters.</response>
    /// <response code="403">The caller is not an approver, or the refund is their own.</response>
    /// <response code="404">No refund request has the id.</response>
    /// <response code="409">The payment of the run is not unknown, another host holds the run, or the payment API lists a charge for a payment that is said not to be made; <c>chargeId</c> then names it.</response>
    /// <response code="502">The payment API did not answer the lookup of the charge, so nothing was recorded.</response>
    private static async Task<IResult> SettlePaymentAsync(
        [FromRoute] Guid runId,
        ClaimsPrincipal user,
        [FromBody] SettlePaymentRequest request,
        [FromServices] IWorkflowRunner runner,
        [FromServices] PaymentsClient payments,
        [FromServices] IRefundRequestStore requests,
        [FromServices] ILogger<RefundsHandler> logger,
        CancellationToken cancellationToken = default)
    {
        if ((ValidateLength(nameof(request.ChargeId), request.ChargeId, FieldLengths.ApproverNote)
            ?? ValidateLength(nameof(request.Reason), request.Reason, FieldLengths.ApproverNote)) is { } tooLong)
        {
            return tooLong;
        }

        if (!request.TookEffect && string.IsNullOrWhiteSpace(request.Reason))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Reason)] = ["Say how you know that no charge was made."] });
        }

        // Before the lookup of the charge, so a caller who may not settle the run cannot make the
        // host call the payment API.
        var caller = GetCaller(user);
        if (await CheckMayDecideAsync(runId, caller, requests, cancellationToken) is { } refused)
        {
            return refused;
        }

        // Also before the lookup: the charge of a refund that is simply paid says nothing about an
        // unknown payment. The runner checks it again under its lease.
        if (await runner.GetRunAsync(runId, cancellationToken) is { Status: not RunStatus.OutcomeUnknown } run)
        {
            return Results.Problem(
                detail: $"Run {runId} is {run.Status}, so it has no unknown payment to settle.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorCodes.OutcomeNotUnknown });
        }

        var settledBy = caller.Name;

        OutcomeSettlement<PaymentReceipt> settlement;
        if (request.TookEffect)
        {
            // The charge must be one this refund made, so a mistyped id cannot settle the refund with
            // the charge of another one.
            PaymentReceipt? receipt;
            try
            {
                receipt = string.IsNullOrWhiteSpace(request.ChargeId) ? null : await payments.FindChargeAsync(request.ChargeId, cancellationToken);
            }
            catch (Exception exception) when (IsPaymentApiFailure(exception, cancellationToken))
            {
                logger.LogWarning(exception, "The payment API did not answer the lookup of charge {ChargeId} for run {RunId}.", request.ChargeId, runId);

                return PaymentApiDidNotAnswer();
            }

            if (receipt is null || receipt.IdempotencyKey != PayRefundTool.GetIdempotencyKey(runId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.ChargeId)] = ["The payment API knows no charge with this id for this refund."] });
            }

            settlement = new OutcomeSettlement<PaymentReceipt>.TookEffect { SettledBy = settledBy, Output = receipt };
        }
        else
        {
            // A wrong no would end the run as failed although money moved, and the customer would ask
            // for the same refund again. A silent API is no proof either way, so it accepts nothing:
            // the outcome stays unknown, and the approver sends the settlement again.
            IReadOnlyList<PaymentReceipt> charges;
            try
            {
                charges = await payments.FindChargesAsync(PayRefundTool.GetIdempotencyKey(runId), cancellationToken);
            }
            catch (Exception exception) when (IsPaymentApiFailure(exception, cancellationToken))
            {
                logger.LogWarning(exception, "The payment API did not answer the lookup of the charges of run {RunId}.", runId);

                return PaymentApiDidNotAnswer();
            }

            if (charges.Count > 0)
            {
                return Results.Problem(
                    detail: $"The payment API lists the charge {charges[0].ChargeId} for this refund, so the payment was made. Settle it with that charge.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["chargeId"] = charges[0].ChargeId });
            }

            settlement = new OutcomeSettlement<PaymentReceipt>.DidNotTakeEffect { SettledBy = settledBy, Reason = request.Reason! };
        }

        try
        {
            await runner.SettleOutcomeAsync(runId, PayRefundTool.ToolName, settlement, cancellationToken);
        }
        catch (AgentLedgerException exception)
        {
            return ToProblem(exception);
        }

        return Results.Ok(new RefundAcceptedResponse(runId));
    }

    #endregion

    // The policy of the group lets only a token that names a user or a client through.
    private static Caller GetCaller(ClaimsPrincipal user)
    {
        return Caller.FromUser(user) ?? throw new InvalidOperationException("The access token names neither a user nor a client.");
    }

    // The payment of the request when its outcome is unknown, otherwise null.
    private static async Task<SettlementItemResponse?> FindUnknownPaymentAsync(RefundRequestRecord request, IWorkflowRunner runner, IJournalStore journal, CancellationToken cancellationToken)
    {
        if (await runner.GetRunAsync(request.RunId, cancellationToken) is not { Status: RunStatus.OutcomeUnknown } run)
        {
            return null;
        }

        var steps = await journal.GetStepsAsync(request.RunId, cancellationToken);
        if (steps.LastOrDefault(step => step is { Status: StepStatus.OutcomeUnknown, Name: PayRefundTool.ToolName }) is not { } payment)
        {
            return null;
        }

        return new SettlementItemResponse(
            request.RunId,
            request.Text,
            request.OwnerName,
            request.CreatedAt,
            steps.LastOrDefault(step => step.Name == RefundWorkflow.ApprovalStepName)?.Request,
            PayRefundTool.GetIdempotencyKey(request.RunId),
            payment.CompletedAt ?? run.UpdatedAt);
    }

    // Fails closed: a run without a refund request has no known owner, so nobody can tell whether
    // the caller would decide their own refund; it is answered like a run that does not exist.
    private static async Task<IResult?> CheckMayDecideAsync(Guid runId, Caller caller, IRefundRequestStore requests, CancellationToken cancellationToken)
    {
        if (await requests.FindAsync(runId, cancellationToken) is not { } request)
        {
            return Results.Problem(
                detail: $"No refund request has the id {runId}.",
                statusCode: StatusCodes.Status404NotFound,
                extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorCodes.RunNotFound });
        }

        return request.OwnerId == caller.Id
            ? Results.Problem(detail: "An approver may not decide or settle their own refund.", statusCode: StatusCodes.Status403Forbidden)
            : null;
    }

    // A failure or a timeout of the payment API; a caller who gave up is neither.
    private static bool IsPaymentApiFailure(Exception exception, CancellationToken cancellationToken)
    {
        return exception is HttpRequestException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);
    }

    // No mistake of the caller: the approver can send the settlement again once the API answers.
    private static IResult PaymentApiDidNotAnswer()
    {
        return Results.Problem(detail: "The payment API did not answer.", statusCode: StatusCodes.Status502BadGateway);
    }

    private static IResult? ValidateLength(string field, string? value, int maxLength)
    {
        return value is null || value.Length <= maxLength
            ? null
            : Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [$"The {field} must be at most {maxLength} characters long."] });
    }

    private static IResult? ValidateLimit(int? limit)
    {
        return limit is null or (>= 1 and <= MaxLimit)
            ? null
            : Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [$"The limit must be between 1 and {MaxLimit}."] });
    }

    // A caller mistake gets the status that names it and the error code of AgentLedger, so the
    // caller can tell the cases apart without reading the message.
    private static IResult ToProblem(AgentLedgerException exception)
    {
        var status = exception.ErrorCode switch
        {
            ErrorCodes.RunNotFound => StatusCodes.Status404NotFound,
            ErrorCodes.ApprovalExpired => StatusCodes.Status410Gone,
            ErrorCodes.SettlementOutputMismatch => StatusCodes.Status400BadRequest,
            ErrorCodes.RunNotWaiting or ErrorCodes.ApprovalNotWaiting or ErrorCodes.OutcomeNotUnknown or ErrorCodes.RunAlreadyActive => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };

        return Results.Problem(detail: exception.Message, statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = exception.ErrorCode });
    }
}
