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
using AgentLedger.Samples.RefundAgent.Tools;
using AgentLedger.Samples.RefundAgent.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.RefundAgent.Handlers;

/// <summary>
/// Starts refunds, shows their runs, and takes the decisions and settlements of people.
/// </summary>
/// <remarks>
/// The sample has no authentication: anybody who reaches the host can approve a refund. A real
/// host checks who may decide before it calls <see cref="IWorkflowRunner.DecideAsync"/>.
/// </remarks>
internal class RefundsHandler : BaseHandler
{
    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RouteNames.Refunds);

        group.MapPost(string.Empty, CreateRefundAsync)
            .WithName(nameof(CreateRefundAsync))
            .Produces<RefundAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapGet("{runId:guid}", GetRefundAsync)
            .WithName(nameof(GetRefundAsync))
            .Produces<RefundRunResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("{runId:guid}/approval", DecideRefundAsync)
            .WithName(nameof(DecideRefundAsync))
            .Produces<RefundAcceptedResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        group.MapPost("{runId:guid}/settlement", SettlePaymentAsync)
            .WithName(nameof(SettlePaymentAsync))
            .Produces<RefundAcceptedResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    #endregion

    #region Endpoints

    /// <summary>
    /// Accepts a refund request and stores its run; the background resumer executes it.
    /// </summary>
    /// <remarks>
    /// - The request returns at once with the id of the run; <c>GET /refunds/{runId}</c> shows how
    ///   far it got.
    /// </remarks>
    /// <response code="202">The run was stored.</response>
    /// <response code="400">The request has no text.</response>
    private static async Task<IResult> CreateRefundAsync(
        [FromBody] CreateRefundRequest request,
        [FromServices] IWorkflowRunner runner,
        [FromServices] RefundWorkflow workflow,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Text)] = ["The refund request needs a text."] });
        }

        var runId = await runner.EnqueueAsync(workflow, new RefundRequest(request.Text), cancellationToken);

        return Results.Accepted($"{RouteNames.Refunds}/{runId}", new RefundAcceptedResponse(runId));
    }

    /// <summary>
    /// Returns a refund run with its steps.
    /// </summary>
    /// <response code="200">The run.</response>
    /// <response code="404">No run has the id.</response>
    private static async Task<IResult> GetRefundAsync(
        [FromRoute] Guid runId,
        [FromServices] IWorkflowRunner runner,
        [FromServices] IJournalStore journal,
        CancellationToken cancellationToken = default)
    {
        if (await runner.GetRunAsync(runId, cancellationToken) is not { } run)
        {
            return Results.NotFound();
        }

        var steps = await journal.GetStepsAsync(runId, cancellationToken);
        var result = run.OutputJson is null ? null : JsonSerializer.Deserialize<RefundResult>(run.OutputJson);
        var response = new RefundRunResponse(
            run.RunId,
            run.Status.ToString(),
            result,
            run.Error?.Message,
            run.WaitUntil,
            [.. steps.Select(step => new RefundStepResponse(step.Sequence, step.Name, step.Status.ToString(), step.Request, step.WaitUntil))]);

        return Results.Ok(response);
    }

    /// <summary>
    /// Records the decision of a person on a refund that waits for an approval.
    /// </summary>
    /// <remarks>
    /// - The run goes on with the next look of the resumer, within about 10 seconds.
    /// </remarks>
    /// <response code="200">The decision was recorded.</response>
    /// <response code="400">The decision does not say who decided.</response>
    /// <response code="404">No run has the id.</response>
    /// <response code="409">The run does not wait for an approval, or another host holds it.</response>
    /// <response code="410">The approval expired; the run ended as expired.</response>
    private static async Task<IResult> DecideRefundAsync(
        [FromRoute] Guid runId,
        [FromBody] DecideRefundRequest request,
        [FromServices] IWorkflowRunner runner,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.DecidedBy))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.DecidedBy)] = ["A decision says who decided."] });
        }

        ApprovalDecision decision = request.Approved
            ? new ApprovalDecision.Approved { DecidedBy = request.DecidedBy, Comment = request.Comment }
            : new ApprovalDecision.Rejected { DecidedBy = request.DecidedBy, Comment = request.Comment };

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
    /// Records what a person found out about a payment whose outcome stayed unknown.
    /// </summary>
    /// <remarks>
    /// - With <c>tookEffect</c>, the charge id the person found is looked up at the payment API, and
    ///   the run goes on with that charge; the refund is not paid again.
    /// - Without it, the payment step fails with the reason, and the run ends as failed.
    /// </remarks>
    /// <response code="200">The settlement was recorded.</response>
    /// <response code="400">The settlement misses who settled it, or names a charge this refund did not make.</response>
    /// <response code="404">No run has the id.</response>
    /// <response code="409">The payment of the run is not unknown, or another host holds the run.</response>
    private static async Task<IResult> SettlePaymentAsync(
        [FromRoute] Guid runId,
        [FromBody] SettlePaymentRequest request,
        [FromServices] IWorkflowRunner runner,
        [FromServices] PaymentsClient payments,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.SettledBy))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.SettledBy)] = ["A settlement says who settled it."] });
        }

        OutcomeSettlement<PaymentReceipt> settlement;
        if (request.TookEffect)
        {
            // The charge must be one this refund made, so a mistyped id cannot settle the refund with
            // the charge of another one.
            var receipt = string.IsNullOrWhiteSpace(request.ChargeId) ? null : await payments.FindChargeAsync(request.ChargeId, cancellationToken);
            if (receipt is null || receipt.IdempotencyKey != $"{runId}:{PayRefundTool.ToolName}")
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.ChargeId)] = ["The payment API knows no charge with this id for this refund."] });
            }

            settlement = new OutcomeSettlement<PaymentReceipt>.TookEffect { SettledBy = request.SettledBy, Output = receipt };
        }
        else
        {
            settlement = new OutcomeSettlement<PaymentReceipt>.DidNotTakeEffect { SettledBy = request.SettledBy, Reason = request.Reason ?? "No charge was found." };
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
