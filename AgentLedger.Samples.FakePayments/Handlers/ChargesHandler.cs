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
            .Produces<IReadOnlyList<ChargeResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("{chargeId}", GetChargeAsync)
            .WithName(nameof(GetChargeAsync))
            .Produces<ChargeResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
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
    /// - The orders named in <c>FakePayments:OnTimeOrders</c> are always answered on time, and those in
    ///   <c>FakePayments:UnansweredOrders</c> always late.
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
        if (IsAnsweredLate(request.OrderId, options))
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
    /// - A fresh charge of an order in <c>FakePayments:UnansweredOrders</c> makes it fail instead of
    ///   leaving the charge out: an empty list would say that nothing was charged.
    /// </remarks>
    /// <response code="200">The charges, oldest first.</response>
    /// <response code="503">One of the charges cannot be looked up yet.</response>
    private static Task<IResult> GetChargesAsync(
        [FromQuery] string? idempotencyKey,
        [FromServices] ChargeLedger ledger,
        [FromServices] FakePaymentsOptions options,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        var charges = ledger.Find(idempotencyKey);

        return Task.FromResult(charges.Any(charge => CannotBeLookedUp(charge, options, timeProvider)) ? LookupUnavailable() : Results.Ok(charges));
    }

    /// <summary>
    /// Returns one charge.
    /// </summary>
    /// <response code="200">The charge.</response>
    /// <response code="404">No charge has the id.</response>
    /// <response code="503">The charge cannot be looked up yet.</response>
    private static Task<IResult> GetChargeAsync(
        [FromRoute] string chargeId,
        [FromServices] ChargeLedger ledger,
        [FromServices] FakePaymentsOptions options,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        if (ledger.FindById(chargeId) is not { } charge)
        {
            return Task.FromResult(Results.NotFound());
        }

        return Task.FromResult(CannotBeLookedUp(charge, options, timeProvider) ? LookupUnavailable() : Results.Ok(charge));
    }

    #endregion

    private static bool IsAnsweredLate(string orderId, FakePaymentsOptions options)
    {
        if (options.UnansweredOrders.Contains(orderId, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return !options.OnTimeOrders.Contains(orderId, StringComparer.OrdinalIgnoreCase) && Random.Shared.NextDouble() < options.LateAnswerProbability;
    }

    private static bool CannotBeLookedUp(ChargeResponse charge, FakePaymentsOptions options, TimeProvider timeProvider)
    {
        return options.UnansweredOrders.Contains(charge.OrderId, StringComparer.OrdinalIgnoreCase)
            && timeProvider.GetUtcNow() - charge.ChargedAt < options.LookupOutage;
    }

    private static IResult LookupUnavailable()
    {
        return Results.Problem(detail: "The charges cannot be looked up at the moment.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
