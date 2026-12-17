using AgentLedger.Samples.FakePayments.Constants;
using AgentLedger.Samples.FakePayments.Dtos.Health.Responses;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.FakePayments.Handlers;

/// <summary>
/// Reports whether the fake payment API is running.
/// </summary>
internal class HealthHandler : BaseHandler
{
    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RouteNames.Health);

        group.MapGet(string.Empty, GetHealthAsync)
            .WithName(nameof(GetHealthAsync))
            .Produces<HealthResponse>(StatusCodes.Status200OK);
    }

    #endregion

    #region Endpoints

    /// <summary>
    /// Returns the status of the API and the time the check ran.
    /// </summary>
    /// <remarks>
    /// - The crash demo waits for this endpoint before it starts a refund.
    /// - The time comes from <see cref="TimeProvider"/>, so tests can pin it.
    /// </remarks>
    /// <response code="200">The API is running.</response>
    private static Task<IResult> GetHealthAsync(
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        var response = new HealthResponse(Status: "Healthy", CheckedAt: timeProvider.GetUtcNow());

        return Task.FromResult(Results.Ok(response));
    }

    #endregion
}
