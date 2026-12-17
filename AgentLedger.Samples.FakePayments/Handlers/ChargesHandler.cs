using AgentLedger.Samples.FakePayments.Constants;
using AgentLedger.Samples.FakePayments.Dtos.Charges.Requests;
using AgentLedger.Samples.FakePayments.Dtos.Charges.Responses;
using AgentLedger.Samples.FakePayments.Options;
using AgentLedger.Samples.FakePayments.Services;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.FakePayments.Handlers;

/// <summary>
/// Charges orders and looks charges up, the way a payment provider's API does.
/// </summary>
internal class ChargesHandler : BaseHandler
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RouteNames.Charges);

        group.MapPost(string.Empty, CreateChargeAsync)
            .WithName(nameof(CreateChargeAsync))
            .Produces<ChargeResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapGet(string.Empty, GetChargesAsync)
            .WithName(nameof(GetChargesAsync))
            .Produces<IReadOnlyList<ChargeResponse>>(StatusCodes.Status200OK);

        group.MapGet("{chargeId}", GetChargeAsync)
            .WithName(nameof(GetChargeAsync))
            .Produces<ChargeResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
    }

    #endregion

    #region Endpoints

    /// <summary>
    /// Charges an order, and sometimes answers only after the caller gave up.
    /// </summary>
    /// <remarks>
    /// - The charge is recorded before the answer, so a late answer is a charge that took effect
    ///   while the caller saw a timeout: the case a checkable tool settles with its check.
    /// - Every call is a new charge; the idempotency key is stored so a caller can look its charges
    ///   up, but it does not stop a second charge.
    /// - The orders named in <c>FakePayments:OnTimeOrders</c> are always answered on time.
    /// </remarks>
    /// <response code="201">The charge was recorded.</response>
    /// <response code="400">The idempotency key or the order is missing, or the amount is not above 0.</response>
    private static async Task<IResult> CreateChargeAsync(
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        [FromBody] CreateChargeRequest request,
        [FromServices] ChargeLedger ledger,
        [FromServices] FakePaymentsOptions options,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [IdempotencyKeyHeader] = ["The charge needs an idempotency key."] });
        }

        if (string.IsNullOrWhiteSpace(request.OrderId))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.OrderId)] = ["The charge needs an order."] });
        }

        if (request.Amount <= 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Amount)] = ["The amount must be above 0."] });
        }

        var charge = ledger.Charge(request.OrderId, request.Amount, idempotencyKey);
        var answersOnTime = options.OnTimeOrders.Contains(request.OrderId, StringComparer.OrdinalIgnoreCase);
        if (!answersOnTime && Random.Shared.NextDouble() < options.LateAnswerProbability)
        {
            await Task.Delay(options.LateAnswerDelay, timeProvider, cancellationToken);
        }

        return Results.Created($"{RouteNames.Charges}/{charge.ChargeId}", charge);
    }

    /// <summary>
    /// Lists the charges, or only those made with one idempotency key.
    /// </summary>
    /// <remarks>
    /// - The refund agent checks an unknown outcome with this endpoint.
    /// - The crash demo counts the charges of one refund with it.
    /// </remarks>
    /// <response code="200">The charges, oldest first.</response>
    private static Task<IResult> GetChargesAsync(
        [FromQuery] string? idempotencyKey,
        [FromServices] ChargeLedger ledger,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Results.Ok(ledger.Find(idempotencyKey)));
    }

    /// <summary>
    /// Returns one charge.
    /// </summary>
    /// <response code="200">The charge.</response>
    /// <response code="404">No charge has the id.</response>
    private static Task<IResult> GetChargeAsync(
        [FromRoute] string chargeId,
        [FromServices] ChargeLedger ledger,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ledger.FindById(chargeId) is { } charge ? Results.Ok(charge) : Results.NotFound());
    }

    #endregion
}
